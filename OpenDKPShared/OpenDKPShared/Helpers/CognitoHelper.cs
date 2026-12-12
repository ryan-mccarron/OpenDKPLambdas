using Amazon.Lambda.APIGatewayEvents;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenDKPShared.ClientModels;
using OpenDKPShared.DBModels;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenDKPShared.Helpers
{
    public static class CognitoHelper
    {
        public const string ADMIN_GROUP = "DKP_ADMIN";

        /// <summary>
        /// Resolves the signing keys for a Cognito issuer. Production reads the user pool's published
        /// OpenID configuration (cached per Lambda container); tests replace this with local keys.
        /// </summary>
        internal static Func<string, IEnumerable<SecurityKey>> SigningKeyResolver = FetchSigningKeys;

        private static readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> fConfigurationManagers =
            new ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>>();

        /// <summary>
        /// True when the request carries a valid Cognito ID token for this client whose user is in the DKP_ADMIN group
        /// </summary>
        public static bool IsDkpAdmin(opendkpContext pDatabase, APIGatewayProxyRequest pRequest)
        {
            return IsDkpAdmin(GetCognitoUser(pDatabase, pRequest));
        }

        /// <summary>
        /// Quickly check to see if the CognitoUser is in the appropriate Group
        /// </summary>
        public static bool IsDkpAdmin(CognitoUser pCognitoUser)
        {
            return pCognitoUser?.Groups != null && pCognitoUser.Groups.Contains(ADMIN_GROUP);
        }

        /// <summary>
        /// Reads the Cognito ID token from the CognitoInfo header and validates it (signature, issuer,
        /// audience, expiry) against the user pool of the client named in the ClientId header.
        /// Returns null when the token is missing or invalid.
        /// </summary>
        public static CognitoUser GetCognitoUser(opendkpContext pDatabase, APIGatewayProxyRequest pRequest)
        {
            try
            {
                if (pRequest?.Headers == null) return null;
                if (!pRequest.Headers.TryGetValue("cognitoinfo", out string vToken) || string.IsNullOrWhiteSpace(vToken)) return null;
                if (!pRequest.Headers.TryGetValue("clientid", out string vClientId) || string.IsNullOrWhiteSpace(vClientId)) return null;

                Clients vClient = pDatabase.Clients.FirstOrDefault(x => x.ClientId == vClientId);
                if (vClient == null) return null;

                return ValidateIdToken(vToken, vClient.UserPool, vClient.WebClientId);
            }
            catch (Exception vException)
            {
                Console.WriteLine("GetCognitoUser failed: " + vException.Message);
                return null;
            }
        }

        /// <summary>
        /// The token issuer for a user pool, e.g. https://cognito-idp.us-east-2.amazonaws.com/us-east-2_AbC123
        /// </summary>
        public static string GetIssuer(string pUserPoolId)
        {
            string vRegion = pUserPoolId.Split('_')[0];
            return $"https://cognito-idp.{vRegion}.amazonaws.com/{pUserPoolId}";
        }

        /// <summary>
        /// Validates a Cognito ID token and maps it to a CognitoUser, or returns null if it is not valid
        /// </summary>
        /// <param name="pToken">The raw JWT</param>
        /// <param name="pUserPoolId">The client's Cognito user pool id</param>
        /// <param name="pAudience">The client's Cognito app client id (ID tokens carry it as aud)</param>
        internal static CognitoUser ValidateIdToken(string pToken, string pUserPoolId, string pAudience)
        {
            try
            {
                string vIssuer = GetIssuer(pUserPoolId);
                var vParameters = new TokenValidationParameters
                {
                    ValidIssuer = vIssuer,
                    ValidAudience = pAudience,
                    IssuerSigningKeys = SigningKeyResolver(vIssuer),
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                    ClockSkew = TimeSpan.FromMinutes(2)
                };

                TokenValidationResult vResult = new JsonWebTokenHandler()
                    .ValidateTokenAsync(pToken, vParameters).GetAwaiter().GetResult();
                if (!vResult.IsValid)
                {
                    Console.WriteLine("Cognito token rejected: " + vResult.Exception?.Message);
                    return null;
                }

                var vJwt = (JsonWebToken)vResult.SecurityToken;
                if (ClaimValue(vJwt, "token_use") != "id")
                {
                    Console.WriteLine("Cognito token rejected: not an ID token");
                    return null;
                }

                return new CognitoUser
                {
                    Username = ClaimValue(vJwt, "cognito:username"),
                    Email = ClaimValue(vJwt, "email"),
                    Nickname = ClaimValue(vJwt, "nickname"),
                    // A JSON array claim is surfaced as one claim per element
                    Groups = vJwt.Claims.Where(c => c.Type == "cognito:groups").Select(c => c.Value).ToList()
                };
            }
            catch (Exception vException)
            {
                Console.WriteLine("Cognito token validation failed: " + vException.Message);
                return null;
            }
        }

        /// <summary>
        /// This function is designed to Compare the IAM Role associated with the  UserGroup to the ClientID passed in
        /// If the Roles don't match, we don't allow the request to come through
        /// </summary>
        /// <param name="vDatabase">dbcontext</param>
        /// <param name="pRequest">The request; its IAM identity says who the user is and its header names the client</param>
        /// <returns></returns>
        public static bool IsAuthorizedAdmin(opendkpContext vDatabase, APIGatewayProxyRequest pRequest)
        {
            //The Context Contains the Identity & Request contains the header with the client id
            try
            {
                string[] vArnItems = pRequest.RequestContext.Identity.UserArn.Split('/');
                string vAssumedRole = string.Empty;
                string vClientId = pRequest.Headers["clientid"];
                if (vArnItems.Length > 1)
                    vAssumedRole = vArnItems[1];

                if (!string.IsNullOrWhiteSpace(vAssumedRole))
                {
                    var vClientModel = vDatabase.Clients.FirstOrDefault(x => x.ClientId == vClientId);
                    if (vClientModel != null && vClientModel.AssumedRole != null)
                    {
                        if (vClientModel.AssumedRole.Equals(vAssumedRole, StringComparison.InvariantCultureIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                Console.WriteLine("IsAuthorizedAdmin exception encountered");
            }

            return false;
        }

        private static string ClaimValue(JsonWebToken pJwt, string pType)
        {
            return pJwt.Claims.FirstOrDefault(c => c.Type == pType)?.Value;
        }

        private static IEnumerable<SecurityKey> FetchSigningKeys(string pIssuer)
        {
            var vManager = fConfigurationManagers.GetOrAdd(pIssuer, vIssuer =>
                new ConfigurationManager<OpenIdConnectConfiguration>(
                    vIssuer + "/.well-known/openid-configuration",
                    new OpenIdConnectConfigurationRetriever(),
                    new HttpDocumentRetriever { RequireHttps = true }));
            return vManager.GetConfigurationAsync(CancellationToken.None).GetAwaiter().GetResult().SigningKeys;
        }
    }
}

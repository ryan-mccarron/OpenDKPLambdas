using System;
using System.Collections.Generic;
using System.IO;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;

namespace OpenDKPShared.Helpers
{
    /// <summary>
    /// The Lambda serializer every OpenDKP function uses. It is the default System.Text.Json serializer,
    /// except that API Gateway request headers come out case-insensitive.
    /// </summary>
    /// <remarks>
    /// HTTP header names are case-insensitive, but an HTTP API (payload format 1.0) passes them through with
    /// the case the browser sent ("ClientId", "CognitoInfo"), while the handlers look them up in lower case.
    /// Normalising here, once, covers every handler and every lookup style (indexer, TryGetValue, ContainsKey).
    /// </remarks>
    public class OpenDkpLambdaSerializer : ILambdaSerializer
    {
        private readonly DefaultLambdaJsonSerializer fInner = new DefaultLambdaJsonSerializer();

        public T Deserialize<T>(Stream pRequestStream)
        {
            T vResult = fInner.Deserialize<T>(pRequestStream);
            if (vResult is APIGatewayProxyRequest vRequest) MakeHeadersCaseInsensitive(vRequest);
            return vResult;
        }

        public void Serialize<T>(T pResponse, Stream pResponseStream) => fInner.Serialize(pResponse, pResponseStream);

        /// <summary>Replaces the request's header dictionaries with case-insensitive copies.</summary>
        public static void MakeHeadersCaseInsensitive(APIGatewayProxyRequest pRequest)
        {
            if (pRequest.Headers != null)
                pRequest.Headers = new Dictionary<string, string>(pRequest.Headers, StringComparer.OrdinalIgnoreCase);
            if (pRequest.MultiValueHeaders != null)
                pRequest.MultiValueHeaders = new Dictionary<string, IList<string>>(pRequest.MultiValueHeaders, StringComparer.OrdinalIgnoreCase);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Amazon.Lambda.APIGatewayEvents;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// Issues Cognito-shaped ID tokens signed with a local key, and points CognitoHelper at that key.
    /// </summary>
    public static class TestTokens
    {
        public static readonly RsaSecurityKey Key = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" };
        public static readonly RsaSecurityKey OtherKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" };

        public static string Issuer => CognitoHelper.GetIssuer(TestDatabase.UserPool);

        public static void UseTestKeys() => CognitoHelper.SigningKeyResolver = _ => new SecurityKey[] { Key };

        public static string Create(string pUsername, string[] pGroups = null, string pAudience = TestDatabase.WebClientId,
            DateTime? pExpires = null, string pTokenUse = "id", SecurityKey pSigningKey = null, string pIssuer = null)
        {
            DateTime vExpires = pExpires ?? DateTime.UtcNow.AddHours(1);
            var vClaims = new Dictionary<string, object>
            {
                ["cognito:username"] = pUsername,
                ["token_use"] = pTokenUse,
                ["email"] = pUsername + "@example.com",
                ["nickname"] = pUsername
            };
            if (pGroups != null) vClaims["cognito:groups"] = pGroups;

            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = pIssuer ?? Issuer,
                Audience = pAudience,
                Claims = vClaims,
                IssuedAt = vExpires.AddHours(-2),
                NotBefore = vExpires.AddHours(-2),
                Expires = vExpires,
                SigningCredentials = new SigningCredentials(pSigningKey ?? Key, SecurityAlgorithms.RsaSha256)
            });
        }

        public static string Admin() => Create("admin-user", new[] { CognitoHelper.ADMIN_GROUP });
    }

    /// <summary>
    /// Builds API Gateway proxy requests the way the deployed API sends them.
    /// </summary>
    public static class Requests
    {
        public static APIGatewayProxyRequest Build(string pMethod, string pBody = null, string pToken = null,
            Dictionary<string, string> pPath = null, Dictionary<string, string> pQuery = null,
            string pClientId = TestDatabase.ClientId)
        {
            // The casing the browser sends; the API passes it through unchanged.
            var vHeaders = new Dictionary<string, string> { ["ClientId"] = pClientId };
            if (pToken != null) vHeaders["CognitoInfo"] = pToken;
            return ThroughLambdaSerializer(new APIGatewayProxyRequest
            {
                HttpMethod = pMethod,
                Resource = "/test",
                Path = "/test",
                Body = pBody,
                Headers = vHeaders,
                PathParameters = pPath,
                QueryStringParameters = pQuery
            });
        }

        /// <summary>Round-trips a request through the functions' Lambda serializer, as the Lambda runtime does.</summary>
        public static APIGatewayProxyRequest ThroughLambdaSerializer(APIGatewayProxyRequest pRequest)
        {
            var vSerializer = new OpenDkpLambdaSerializer();
            using (var vStream = new MemoryStream())
            {
                vSerializer.Serialize(pRequest, vStream);
                vStream.Position = 0;
                return vSerializer.Deserialize<APIGatewayProxyRequest>(vStream);
            }
        }

        public static Dictionary<string, string> Path(string pName, string pValue) =>
            new Dictionary<string, string> { [pName] = pValue };
    }

    /// <summary>
    /// A small guild history whose DKP and attendance figures are easy to work out by hand.
    ///
    /// guild-1 raids (days ago): R1 -5 (ticks 2 + 3), R2 -45 (tick 5), R3 -80 (tick 1), R4 -200 (tick 10)
    ///   Alice: every tick, bought a Sword for 4             => DKP 21 - 4 = 17
    ///   Bob:   R1 first tick and R4, adjustment +1.5          => DKP 2 + 10 + 1.5 = 13.5
    ///   Carl:  inactive, never attended
    /// guild-2: its own "Alice" and one raid -5 days with a 100 point tick
    /// </summary>
    public class SeededGuild
    {
        public int AliceId, BobId, CarlId, OtherAliceId;
        public int R1, R2, R3, R4, OtherRaid;
        public int R1Tick1, R1Tick2;

        public static SeededGuild Create(TestDatabase pDb)
        {
            var vSeed = new SeededGuild();
            using (var vContext = pDb.NewContext())
            {
                Characters Character(string pClient, string pName, sbyte pActive) => new Characters
                {
                    ClientId = pClient, Name = pName, Active = pActive, Class = "Cleric", Rank = "Member",
                    Race = "Human", Gender = "Female", Guild = "Test", Level = 60, IdAssociated = -1
                };
                var vAlice = Character(TestDatabase.ClientId, "Alice", 1);
                var vBob = Character(TestDatabase.ClientId, "Bob", 1);
                var vCarl = Character(TestDatabase.ClientId, "Carl", 0);
                var vOtherAlice = Character(TestDatabase.OtherClientId, "Alice", 1);
                vContext.Characters.AddRange(vAlice, vBob, vCarl, vOtherAlice);
                vContext.SaveChanges();

                Raids Raid(string pClient, string pName, int pDaysAgo) => new Raids
                {
                    ClientId = pClient, Name = pName, IdPool = 1, UpdatedBy = "seed",
                    Timestamp = DateTime.Now.Date.AddDays(-pDaysAgo).AddHours(20)
                };
                var vR1 = Raid(TestDatabase.ClientId, "R1", 5);
                var vR2 = Raid(TestDatabase.ClientId, "R2", 45);
                var vR3 = Raid(TestDatabase.ClientId, "R3", 80);
                var vR4 = Raid(TestDatabase.ClientId, "R4", 200);
                var vOther = Raid(TestDatabase.OtherClientId, "Other guild raid", 5);
                vContext.Raids.AddRange(vR1, vR2, vR3, vR4, vOther);
                vContext.SaveChanges();

                Ticks Tick(Raids pRaid, string pDescription, double pValue, params Characters[] pAttendees)
                {
                    var vTick = new Ticks { ClientId = pRaid.ClientId, RaidId = pRaid.IdRaid, Description = pDescription, Value = pValue };
                    foreach (var vAttendee in pAttendees)
                        vTick.TicksXCharacters.Add(new TicksXCharacters { ClientId = pRaid.ClientId, IdCharacterNavigation = vAttendee });
                    vContext.Ticks.Add(vTick);
                    return vTick;
                }
                var vR1T1 = Tick(vR1, "R1 first", 2, vAlice, vBob);
                var vR1T2 = Tick(vR1, "R1 second", 3, vAlice);
                Tick(vR2, "R2", 5, vAlice);
                Tick(vR3, "R3", 1, vAlice);
                Tick(vR4, "R4", 10, vAlice, vBob);
                Tick(vOther, "Other", 100, vOtherAlice);

                var vSword = new Items { Name = "Sword" };
                vContext.Items.Add(vSword);
                vContext.SaveChanges();
                vContext.ItemsXCharacters.Add(new ItemsXCharacters
                {
                    ClientId = TestDatabase.ClientId, CharacterId = vAlice.IdCharacter, ItemId = vSword.IdItem, RaidId = vR1.IdRaid, Dkp = 4
                });
                vContext.Adjustments.Add(new Adjustments
                {
                    ClientId = TestDatabase.ClientId, IdCharacter = vBob.IdCharacter, Name = "Bonus", Description = "Helping out",
                    Value = 1.5, Timestamp = DateTime.Now.AddDays(-3)
                });
                vContext.UserXCharacter.Add(new UserXCharacter
                {
                    ClientId = TestDatabase.ClientId, User = "alice-user", IdCharacter = vAlice.IdCharacter, ApprovedBy = "admin-user"
                });
                vContext.SaveChanges();

                vSeed.AliceId = vAlice.IdCharacter; vSeed.BobId = vBob.IdCharacter; vSeed.CarlId = vCarl.IdCharacter;
                vSeed.OtherAliceId = vOtherAlice.IdCharacter;
                vSeed.R1 = vR1.IdRaid; vSeed.R2 = vR2.IdRaid; vSeed.R3 = vR3.IdRaid; vSeed.R4 = vR4.IdRaid; vSeed.OtherRaid = vOther.IdRaid;
                vSeed.R1Tick1 = vR1T1.TickId; vSeed.R1Tick2 = vR1T2.TickId;
            }
            return vSeed;
        }
    }
}

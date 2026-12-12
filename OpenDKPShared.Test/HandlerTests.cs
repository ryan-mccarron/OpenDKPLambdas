using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Amazon.Lambda.APIGatewayEvents;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// Calls each Lambda's FunctionHandler the way API Gateway does, against the seeded database.
    /// </summary>
    public class HandlerTests : IDisposable
    {
        private readonly TestDatabase fDb = new TestDatabase();
        private readonly SeededGuild fSeed;

        public HandlerTests()
        {
            fSeed = SeededGuild.Create(fDb);
            TestTokens.UseTestKeys();
        }

        public void Dispose() => fDb.Dispose();

        private static JToken Ok(APIGatewayProxyResponse pResponse)
        {
            Assert.True(pResponse.StatusCode == 200, $"Expected 200, got {pResponse.StatusCode}: {pResponse.Body}");
            return JToken.Parse(pResponse.Body);
        }

        // ---------- Reads ----------

        [Fact]
        public void GetAllRaids_lists_the_guilds_raids_with_totals()
        {
            var vRaids = Ok(new GetAllRaids.Function().FunctionHandler(Requests.Build("GET"), null));

            Assert.Equal(4, vRaids.Count());
            var vR1 = vRaids.Single(r => (string)r["Name"] == "R1");
            Assert.Equal(5.0, (double)vR1["DKPValue"]);
            Assert.Equal(4.0, (double)vR1["DKPSpent"]);
            Assert.Equal(2, (int)vR1["TotalTicks"]);
        }

        [Fact]
        public void GetRaidById_returns_ticks_attendees_and_items()
        {
            var vRaid = Ok(new GetRaidById.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("id", fSeed.R1.ToString())), null));

            var vFirst = vRaid["Ticks"].Single(t => (string)t["Description"] == "R1 first");
            Assert.Equal(new[] { "Alice", "Bob" }, vFirst["Attendees"].Select(a => (string)a).OrderBy(a => a));
            Assert.Equal("Sword", (string)vRaid["Items"].Single()["ItemName"]);
        }

        [Fact]
        public void GetRaidById_does_not_leak_another_guilds_raid()
        {
            var vResponse = new GetRaidById.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("id", fSeed.OtherRaid.ToString())), null);
            Assert.Equal(500, vResponse.StatusCode);
        }

        [Fact]
        public void GetAllCharacters_filters_inactive_and_by_account()
        {
            var vHandler = new GetAllCharacters.Function();

            Assert.Equal(2, Ok(vHandler.FunctionHandler(Requests.Build("GET"), null)).Count());
            Assert.Equal(3, Ok(vHandler.FunctionHandler(Requests.Build("GET",
                pQuery: new Dictionary<string, string> { ["IncludeInactives"] = "true" }), null)).Count());
            // Same case as the seed: the query compares TRIM(user), and SQLite drops NOCASE through TRIM (MySQL does not)
            var vMine = Ok(vHandler.FunctionHandler(Requests.Build("GET", pPath: Requests.Path("account", " alice-user ")), null));
            Assert.Equal("Alice", (string)vMine.Single()["Name"]);
        }

        [Fact]
        public void Character_detail_endpoints_find_names_case_insensitively()
        {
            var vItems = Ok(new GetItemsByCharacter.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("id", "ALICE")), null));
            Assert.Equal("Sword", (string)vItems.Single()["ItemName"]);

            var vAdjustments = Ok(new GetAdjustmentsByCharacter.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("id", "bob")), null));
            Assert.Equal(1.5, (double)vAdjustments.Single()["Value"]);

            var vRaids = Ok(new GetRaidsByCharacter.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("id", "Bob"),
                    pQuery: new Dictionary<string, string> { ["lookback"] = "30" }), null));
            Assert.Equal("R1", (string)vRaids.Single()["Name"]);
        }

        [Fact]
        public void Item_and_adjustment_lists_cover_the_guild()
        {
            var vItems = Ok(new GetAllItems.Function().FunctionHandler(Requests.Build("GET"), null));
            Assert.Equal("Alice", (string)vItems.Single()["CharacterName"]);

            var vAdjustments = Ok(new GetAllAdjustments.Function().FunctionHandler(Requests.Build("GET"), null));
            Assert.Equal("Bob", (string)vAdjustments.Single()["Character"]);
        }

        [Fact]
        public void GetCharacter_includes_the_cached_summary()
        {
            Ok(new GetSummary.Function().FunctionHandler(ForceCacheRequest(), null));

            var vCharacter = Ok(new GetCharacter.Function().FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("character", "alice")), null));

            Assert.Equal(17.0, (double)vCharacter["SummaryModel"]["CurrentDKP"]);
        }

        [Fact]
        public void Admin_settings_are_readable_by_anyone_but_writable_only_by_admins()
        {
            var vHandler = new AdminSettingsLambda.Function();
            string vBody = JsonConvert.SerializeObject(new AdminSettings
            {
                SettingName = "summary_cards", SettingValue = "{\"a\":1}", UpdatedBy = "someone-else", UpdatedTimestamp = new DateTime(2001, 1, 1)
            });

            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("POST", vBody, TestTokens.Create("raider")), null).StatusCode);
            Ok(vHandler.FunctionHandler(Requests.Build("POST", vBody, TestTokens.Admin()), null));

            // The GET response body is the setting serialized twice (unchanged from the original API)
            var vSetting = JObject.Parse((string)Ok(vHandler.FunctionHandler(
                Requests.Build("GET", pPath: Requests.Path("setting", "SUMMARY_CARDS")), null)));
            Assert.Equal("{\"a\":1}", (string)vSetting["SettingValue"]);
            // Who and when come from the validated token and the server clock, not from the body
            Assert.Equal("admin-user", (string)vSetting["UpdatedBy"]);
            Assert.True((DateTime)vSetting["UpdatedTimestamp"] > DateTime.UtcNow.AddMinutes(-5));
        }

        // ---------- Cache refresh between Lambdas ----------

        private static APIGatewayProxyRequest ForceCacheRequest()
        {
            string vPayload = CacheManager.BuildForceCachePayload(TestDatabase.ClientId);
            using (var vStream = new MemoryStream(Encoding.UTF8.GetBytes(vPayload)))
                return new OpenDkpLambdaSerializer().Deserialize<APIGatewayProxyRequest>(vStream);
        }

        [Fact]
        public void Cache_refresh_payload_deserializes_with_the_new_Lambda_serializer()
        {
            var vRequest = ForceCacheRequest();

            Assert.Equal(TestDatabase.ClientId, vRequest.Headers["clientid"]);
            Assert.True(vRequest.Headers.ContainsKey("forceCache"));
            Assert.True(HttpHelper.TriggeredLambda(vRequest));

            var vSummary = Ok(new GetSummary.Function().FunctionHandler(vRequest, null));
            Assert.Equal(2, vSummary["Models"].Count());
        }

        [Fact]
        public void Force_cache_header_is_recognised_in_lower_case()
        {
            // Header names are case-insensitive; a proxy may well send them in lower case
            var vRequest = Requests.Build("GET");
            vRequest.Headers["forcecache"] = "true";

            var vSummary = Ok(new GetSummary.Function().FunctionHandler(vRequest, null));
            Assert.Equal(2, vSummary["Models"].Count());
            using (var vContext = fDb.NewContext())
                Assert.NotNull(CacheManager.GetCache(vContext, CacheManager.SUMMARY, TestDatabase.ClientId));
        }

        [Fact]
        public void Headers_in_the_casing_the_browser_sends_reach_the_handlers()
        {
            // An HTTP API (payload format 1.0) event keeps header names exactly as the browser sent them
            string vEvent = JsonConvert.SerializeObject(new
            {
                resource = "/characters",
                path = "/characters",
                httpMethod = "GET",
                headers = new Dictionary<string, string> { ["ClientId"] = TestDatabase.ClientId, ["Origin"] = "https://example.com" },
                multiValueHeaders = new Dictionary<string, string[]> { ["ClientId"] = new[] { TestDatabase.ClientId } }
            });
            APIGatewayProxyRequest vRequest;
            using (var vStream = new MemoryStream(Encoding.UTF8.GetBytes(vEvent)))
                vRequest = new OpenDkpLambdaSerializer().Deserialize<APIGatewayProxyRequest>(vStream);

            Assert.Equal(TestDatabase.ClientId, vRequest.Headers["clientid"]);
            Assert.True(vRequest.MultiValueHeaders.ContainsKey("clientid"));
            Assert.Equal(2, Ok(new GetAllCharacters.Function().FunctionHandler(vRequest, null)).Count());
        }

        // ---------- Raid writes ----------

        private static string RaidBody(object pRaid) => JsonConvert.SerializeObject(pRaid);

        [Fact]
        public void Admin_can_insert_a_raid_creating_new_attendees_and_items()
        {
            string vBody = RaidBody(new
            {
                Name = "New raid",
                Timestamp = DateTime.Now.AddHours(-1),
                UpdatedBy = "someone-else",
                UpdatedTimestamp = DateTime.Now,
                Pool = new { IdPool = 1 },
                Ticks = new[] { new { Description = "Kill", Value = 3, Attendees = new[] { "alice", "Newbie" } } },
                Items = new[] { new { ItemName = "Shield", DkpValue = 7, CharacterName = "newbie", ItemID = -1 } }
            });

            var vResult = Ok(new InsertOrUpdateRaid.Function().FunctionHandler(
                Requests.Build("PUT", vBody, TestTokens.Admin()), null));
            int vRaidId = (int)vResult["IdRaid"];

            using (var vContext = fDb.NewContext())
            {
                var vRaid = vContext.Raids
                    .Include(r => r.Ticks).ThenInclude(t => t.TicksXCharacters).ThenInclude(x => x.IdCharacterNavigation)
                    .Include(r => r.ItemsXCharacters).ThenInclude(i => i.Item)
                    .Single(r => r.IdRaid == vRaidId);

                Assert.Equal(TestDatabase.ClientId, vRaid.ClientId);
                Assert.Equal(new[] { "Alice", "Newbie" },
                    vRaid.Ticks.Single().TicksXCharacters.Select(x => x.IdCharacterNavigation.Name).OrderBy(n => n));
                Assert.Equal(TestDatabase.ClientId, vContext.Characters.Single(c => c.Name == "Newbie").ClientId);
                Assert.Equal(("Shield", 7.0), (vRaid.ItemsXCharacters.Single().Item.Name, vRaid.ItemsXCharacters.Single().Dkp));
                Assert.Equal("Raid Created", vContext.Audit.Single().Action);
                Assert.Equal("admin-user", vRaid.UpdatedBy);
            }
            Assert.Equal(new[] { "GetAllItems", "GetSummary" }, fDb.LambdaInvocations.Select(i => i.Function).OrderBy(f => f));
        }

        [Fact]
        public void Admin_can_update_a_raid_replacing_ticks_attendees_and_items()
        {
            int vSwordId;
            using (var vContext = fDb.NewContext())
                vSwordId = vContext.Items.Single(i => i.Name == "Sword").IdItem;

            string vBody = RaidBody(new
            {
                IdRaid = fSeed.R1,
                Name = "R1 renamed",
                Timestamp = DateTime.Now.Date.AddDays(-5).AddHours(20),
                UpdatedBy = "admin-user",
                Pool = new { IdPool = 1 },
                Ticks = new object[]
                {
                    // keep the first tick but only Bob attended; drop the second tick; add a new one
                    new { TickId = (int?)fSeed.R1Tick1, Description = "R1 first", Value = 2, Attendees = new[] { "Bob" } },
                    new { TickId = (int?)null, Description = "Bonus", Value = 4, Attendees = new[] { "carl" } }
                },
                Items = new[] { new { ItemName = "Sword", DkpValue = 6, CharacterName = "Bob", ItemID = vSwordId } }
            });

            Ok(new InsertOrUpdateRaid.Function().FunctionHandler(
                Requests.Build("POST", vBody, TestTokens.Admin()), null));

            using (var vContext = fDb.NewContext())
            {
                var vRaid = vContext.Raids
                    .Include(r => r.Ticks).ThenInclude(t => t.TicksXCharacters).ThenInclude(x => x.IdCharacterNavigation)
                    .Include(r => r.ItemsXCharacters).ThenInclude(i => i.Character)
                    .Single(r => r.IdRaid == fSeed.R1);

                Assert.Equal("R1 renamed", vRaid.Name);
                Assert.Equal(new[] { "Bonus", "R1 first" }, vRaid.Ticks.Select(t => t.Description).OrderBy(d => d));
                Assert.Equal(new[] { "Bob" }, vRaid.Ticks.Single(t => t.TickId == fSeed.R1Tick1).TicksXCharacters.Select(x => x.IdCharacterNavigation.Name));
                Assert.Equal(new[] { "Carl" }, vRaid.Ticks.Single(t => t.Description == "Bonus").TicksXCharacters.Select(x => x.IdCharacterNavigation.Name));
                Assert.Equal(("Bob", 6.0), (vRaid.ItemsXCharacters.Single().Character.Name, vRaid.ItemsXCharacters.Single().Dkp));
                Assert.False(vContext.Ticks.Any(t => t.TickId == fSeed.R1Tick2));
            }
        }

        [Fact]
        public void Raid_writes_need_a_valid_admin_token_for_this_guild()
        {
            var vHandler = new InsertOrUpdateRaid.Function();
            string vBody = RaidBody(new { Name = "x", Pool = new { IdPool = 1 }, Ticks = new object[0], Items = new object[0] });

            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("PUT", vBody), null).StatusCode);
            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("PUT", vBody, TestTokens.Create("raider")), null).StatusCode);
            // guild-1's admin token is issued for guild-1's app client, so guild-2 must not accept it
            Assert.Equal(401, vHandler.FunctionHandler(
                Requests.Build("PUT", vBody, TestTokens.Admin(), pClientId: TestDatabase.OtherClientId), null).StatusCode);
            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("PUT", vBody,
                TestTokens.Create("forger", new[] { "DKP_ADMIN" }, pSigningKey: TestTokens.OtherKey)), null).StatusCode);
        }

        [Fact]
        public void Admin_can_delete_a_raid()
        {
            Ok(new DeleteRaid.Function().FunctionHandler(
                Requests.Build("DELETE", pToken: TestTokens.Admin(), pPath: Requests.Path("id", fSeed.R2.ToString())), null));

            using (var vContext = fDb.NewContext())
                Assert.False(vContext.Raids.Any(r => r.IdRaid == fSeed.R2));
        }

        [Fact]
        public void Admin_can_add_an_adjustment_to_several_characters()
        {
            string vBody = JsonConvert.SerializeObject(new
            {
                Character = "alice,BOB",
                Name = "Late",
                Description = "Late to raid",
                Value = -1,
                Timestamp = DateTime.Now
            });

            Ok(new InsertOrUpdateAdjustment.Function().FunctionHandler(
                Requests.Build("PUT", vBody, TestTokens.Admin()), null));

            using (var vContext = fDb.NewContext())
                Assert.Equal(2, vContext.Adjustments.Count(a => a.Name == "Late"));
        }

        [Fact]
        public void Admin_cannot_create_a_duplicate_character_in_the_same_guild()
        {
            var vHandler = new InsertOrUpdateCharacter.Function();
            string Body(string pName) => JsonConvert.SerializeObject(new { Name = pName, Class = "Wizard", Active = 1 });

            var vDuplicate = vHandler.FunctionHandler(Requests.Build("PUT", Body("ALICE"), TestTokens.Admin()), null);
            Assert.Equal(500, vDuplicate.StatusCode);
            Ok(vHandler.FunctionHandler(Requests.Build("PUT", Body("Zed"), TestTokens.Admin()), null));
        }

        // ---------- User requests ----------

        [Fact]
        public void Request_list_is_for_admins_and_users_see_only_their_own()
        {
            var vHandler = new UserRequestsLambda.Function();

            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("GET"), null).StatusCode);
            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("GET", pToken: TestTokens.Create("alice-user")), null).StatusCode);
            Ok(vHandler.FunctionHandler(Requests.Build("GET", pToken: TestTokens.Admin()), null));

            Ok(vHandler.FunctionHandler(Requests.Build("GET", pToken: TestTokens.Create("alice-user"),
                pPath: Requests.Path("account", "alice-user")), null));
            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("GET", pToken: TestTokens.Create("bob-user"),
                pPath: Requests.Path("account", "alice-user")), null).StatusCode);
        }

        [Fact]
        public void Signed_in_user_can_request_a_character_and_cannot_impersonate_another()
        {
            var vHandler = new UserRequestsLambda.Function();
            string vBody = JsonConvert.SerializeObject(new
            {
                RequestType = UserRequests.TYPE_CHARACTER_ASSIGN,
                RequestDetails = JsonConvert.SerializeObject(new { characterId = fSeed.BobId })
            });

            // A forged token naming someone else is refused
            Assert.Equal(401, vHandler.FunctionHandler(Requests.Build("PUT", vBody,
                TestTokens.Create("alice-user", pSigningKey: TestTokens.OtherKey)), null).StatusCode);

            Ok(vHandler.FunctionHandler(Requests.Build("PUT", vBody, TestTokens.Create("bob-user")), null));
            using (var vContext = fDb.NewContext())
            {
                var vRequest = vContext.UserRequests.Single();
                Assert.Equal(("bob-user", UserRequests.STATUS_PENDING, TestDatabase.ClientId),
                    (vRequest.Requestor, vRequest.RequestStatus, vRequest.ClientId));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using DbSetup;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenDKPShared.ClientModels;
using OpenDKPShared.DBModels;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// The DbSetup tool: guild and pool setup, sample data seeding, and the schema script splitter.
    /// (Applying the schema needs a real MySQL / TiDB server and is not covered here.)
    /// </summary>
    public class DbSetupTests : IDisposable
    {
        private readonly TestDatabase fDb = new TestDatabase();

        public void Dispose() => fDb.Dispose();

        private static GuildOptions SoloGuild(string pName = "Solo Guild") => new GuildOptions
        {
            ClientId = "solo-guild",
            Name = pName,
            Subdomain = "solo",
            UserPool = "us-east-2_SoloPool",
            WebClientId = "solo-web-client",
            Website = "https://solo.example.com"
        };

        // ---------- guild ----------

        [Fact]
        public void Guild_upsert_is_idempotent()
        {
            using (var vContext = fDb.NewContext())
                Assert.Equal(UpsertResult.Created, GuildSetup.UpsertGuild(vContext, SoloGuild()));
            using (var vContext = fDb.NewContext())
                Assert.Equal(UpsertResult.Unchanged, GuildSetup.UpsertGuild(vContext, SoloGuild()));

            // Omitting --website keeps the stored value; other values are updated in place
            var vRenamed = SoloGuild("Renamed Guild");
            vRenamed.Website = null;
            using (var vContext = fDb.NewContext())
                Assert.Equal(UpsertResult.Updated, GuildSetup.UpsertGuild(vContext, vRenamed));

            using (var vContext = fDb.NewContext())
            {
                var vClient = vContext.Clients.Single(x => x.ClientId == "solo-guild");
                Assert.Equal("Renamed Guild", vClient.Name);
                Assert.Equal("solo", vClient.Subdomain);
                Assert.Equal("us-east-2_SoloPool", vClient.UserPool);
                Assert.Equal("solo-web-client", vClient.WebClientId);
                Assert.Equal("https://solo.example.com", vClient.Website);
                // Single-guild deployment: no identity pool, no admin IAM role
                Assert.Equal(string.Empty, vClient.Identity);
                Assert.Null(vClient.AssumedRole);
                Assert.Equal(3, vContext.Clients.Count());
            }
        }

        [Fact]
        public void Guild_upsert_clears_identity_pool_and_role_of_an_existing_guild()
        {
            var vOptions = SoloGuild();
            vOptions.ClientId = TestDatabase.ClientId;
            using (var vContext = fDb.NewContext())
                Assert.Equal(UpsertResult.Updated, GuildSetup.UpsertGuild(vContext, vOptions));

            using (var vContext = fDb.NewContext())
            {
                var vClient = vContext.Clients.Single(x => x.ClientId == TestDatabase.ClientId);
                Assert.Equal(string.Empty, vClient.Identity);
                Assert.Null(vClient.AssumedRole);
            }
        }

        [Fact]
        public void Guild_upsert_requires_the_mandatory_values()
        {
            var vOptions = SoloGuild();
            vOptions.UserPool = " ";
            using (var vContext = fDb.NewContext())
                Assert.Throws<ArgumentException>(() => GuildSetup.UpsertGuild(vContext, vOptions));
        }

        // ---------- pools ----------

        [Fact]
        public void Pools_are_created_once()
        {
            // The test database starts with a pool: nothing to do
            using (var vContext = fDb.NewContext())
                Assert.Null(GuildSetup.EnsurePools(vContext));

            using (var vContext = fDb.NewContext())
            {
                vContext.Pools.RemoveRange(vContext.Pools.ToList());
                vContext.SaveChanges();
            }

            using (var vContext = fDb.NewContext())
                Assert.NotNull(GuildSetup.EnsurePools(vContext));
            using (var vContext = fDb.NewContext())
                Assert.Null(GuildSetup.EnsurePools(vContext));

            using (var vContext = fDb.NewContext())
            {
                var vPool = vContext.Pools.Single();
                Assert.Equal(("Main", "Main DKP pool", 1), (vPool.Name, vPool.Description, vPool.Order));
            }
        }

        // ---------- sample ----------

        private SeedResult Seed(bool pForce = false, string pClientId = TestDatabase.ClientId)
        {
            using (var vContext = fDb.NewContext())
                return new SampleDataSeeder(vContext).Seed(pClientId, pForce);
        }

        private void AddCache(string pClientId)
        {
            using (var vContext = fDb.NewContext())
            {
                vContext.Cache.Add(new Cache
                {
                    ClientId = pClientId, CacheName = "summary", CacheValue = "{}",
                    CacheExpires = DateTime.Now.AddHours(12), CacheUpdated = DateTime.Now
                });
                vContext.SaveChanges();
            }
        }

        [Fact]
        public void Sample_seeds_characters_raids_ticks_items_adjustments_and_settings_for_the_guild_only()
        {
            AddCache(TestDatabase.ClientId);
            AddCache(TestDatabase.OtherClientId);

            var vResult = Seed();

            int vExpectedTicks = SampleDataSeeder.Raids.Sum(r => r.TickCount);
            Assert.Equal(20, vResult.CharactersCreated);
            Assert.Equal(8, vResult.Raids);
            Assert.Equal(vExpectedTicks, vResult.Ticks);
            Assert.Equal(7, vResult.Adjustments);
            Assert.Equal(2, vResult.SettingsCreated);
            Assert.Equal(1, vResult.CacheRowsDeleted);

            const string vGuild = TestDatabase.ClientId;
            using (var vContext = fDb.NewContext())
            {
                // Characters: every class, one inactive, alts linked to their mains, mains unlinked (-1)
                var vCharacters = vContext.Characters.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(20, vCharacters.Count);
                Assert.Equal(16, vCharacters.Select(x => x.Class).Distinct().Count());
                Assert.Equal("Quillon", vCharacters.Single(x => x.Active == 0).Name);
                var vByName = vCharacters.ToDictionary(x => x.Name);
                foreach (var vEntry in SampleDataSeeder.Roster)
                {
                    int vExpected = vEntry.AltOf == null ? -1 : vByName[vEntry.AltOf].IdCharacter;
                    Assert.Equal(vExpected, vByName[vEntry.Name].IdAssociated);
                }
                Assert.Equal(3, vCharacters.Count(x => x.IdAssociated > 0));
                Assert.NotNull(vByName["Norvik"].MainChange);

                // Raids: in the Main pool over the last ~75 days, 2-4 ticks each, entered by sample-data
                var vRaids = vContext.Raids.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(8, vRaids.Count);
                Assert.All(vRaids, r =>
                {
                    Assert.Equal(1, r.IdPool);
                    Assert.Equal(SampleDataSeeder.UpdatedBy, r.UpdatedBy);
                    Assert.NotNull(r.UpdatedTimestamp);
                    Assert.InRange(r.Timestamp, DateTime.UtcNow.AddDays(-76), DateTime.UtcNow);
                });
                var vTicks = vContext.Ticks.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(vExpectedTicks, vTicks.Count);
                Assert.All(vTicks.GroupBy(t => t.RaidId), g => Assert.InRange(g.Count(), 2, 4));
                Assert.All(vTicks, t => Assert.True(t.Value > 0));

                var vAttendance = vContext.TicksXCharacters.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(vResult.Attendances, vAttendance.Count);
                // Every tick has attendees, and nobody attends the same tick twice
                Assert.Equal(vTicks.Select(t => t.TickId).OrderBy(x => x), vAttendance.Select(a => a.IdTick).Distinct().OrderBy(x => x));
                Assert.Equal(vAttendance.Count, vAttendance.Select(a => (a.IdTick, a.IdCharacter)).Distinct().Count());

                // Items: awarded for DKP in the guild's raids, with names from the generic list
                var vAwards = vContext.ItemsXCharacters.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(vResult.ItemsAwarded, vAwards.Count);
                Assert.True(vAwards.Count >= 8, $"Only {vAwards.Count} items were awarded");
                Assert.All(vAwards, a => Assert.True(a.Dkp > 0));
                Assert.Subset(vRaids.Select(r => r.IdRaid).ToHashSet(), vAwards.Select(a => a.RaidId).ToHashSet());
                var vItemNames = vContext.Items.Select(i => i.Name).ToList();
                Assert.Subset(SampleDataSeeder.ItemNames.ToHashSet(), vItemNames.ToHashSet());
                Assert.Equal(vItemNames.Count, vItemNames.Distinct().Count());

                // Adjustments: one row per character of a multi-character adjustment, as the API does
                var vAdjustments = vContext.Adjustments.Where(x => x.ClientId == vGuild).ToList();
                Assert.Equal(7, vAdjustments.Count);
                Assert.Equal(4, vAdjustments.Count(a => a.Name == "Bonus"));
                Assert.Contains(vAdjustments, a => a.Value < 0);

                // Settings parse as the client's DKPInfoModel and SummaryCardModel
                var vDkpInfo = JObject.Parse(vContext.AdminSettings.Single(x => x.ClientId == vGuild && x.SettingName == "dkp_info").SettingValue);
                foreach (string vKey in new[] { "BRV", "MinBid", "MinBidInc", "DKPCap", "MaxBidMain", "MaxBidAlt", "MaxBidRA" })
                    Assert.Equal(JTokenType.Integer, vDkpInfo[vKey]?.Type);
                var vCard = vContext.AdminSettings.Single(x => x.ClientId == vGuild && x.SettingName == "summary_card");
                Assert.Equal(SampleDataSeeder.UpdatedBy, vCard.UpdatedBy);
                var vCardValue = JObject.Parse(vCard.SettingValue);
                Assert.Contains("Made Man", (string)vCardValue["Ranks"]);
                Assert.Equal(5, (int)vCardValue["ListSize"]);

                // Audit trail like the Lambdas leave
                var vAudit = vContext.Audit.Where(x => x.ClientId == vGuild).ToList();
                Assert.All(vAudit, a => Assert.Equal(SampleDataSeeder.UpdatedBy, a.CognitoUser));
                Assert.Equal(20, vAudit.Count(a => a.Action == Audit.ACTION_CHAR_INSERT));
                Assert.Equal(8, vAudit.Count(a => a.Action == Audit.ACTION_RAID_INSERT));
                Assert.Equal(4, vAudit.Count(a => a.Action == Audit.ACTION_ADJUST_INSERT));

                // The other guild is untouched, and only this guild's cache was cleared
                const string vOther = TestDatabase.OtherClientId;
                Assert.Equal(0, vContext.Characters.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.Raids.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.Ticks.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.TicksXCharacters.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.ItemsXCharacters.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.Adjustments.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.AdminSettings.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.Audit.Count(x => x.ClientId == vOther));
                Assert.Equal(0, vContext.Cache.Count(x => x.ClientId == vGuild));
                Assert.Equal(1, vContext.Cache.Count(x => x.ClientId == vOther));
            }
        }

        [Fact]
        public void Sample_refuses_a_guild_with_characters_unless_forced()
        {
            Seed();
            int Count<T>(Func<opendkpContext, IQueryable<T>> pQuery)
            {
                using (var vContext = fDb.NewContext()) return pQuery(vContext).Count();
            }
            int vRaids = Count(c => c.Raids);

            var vRefused = Assert.Throws<SampleDataExistsException>(() => Seed());
            Assert.Contains("--force", vRefused.Message);
            Assert.Equal(vRaids, Count(c => c.Raids));

            // An admin's own setting survives a forced run
            using (var vContext = fDb.NewContext())
            {
                vContext.AdminSettings.Single(x => x.ClientId == TestDatabase.ClientId && x.SettingName == "dkp_info").SettingValue = "{\"BRV\":99}";
                vContext.SaveChanges();
            }

            var vForced = Seed(pForce: true);

            Assert.Equal(0, vForced.CharactersCreated);
            Assert.Equal(20, vForced.CharactersReused);
            Assert.Equal(0, vForced.SettingsCreated);
            Assert.Equal(20, Count(c => c.Characters.Where(x => x.ClientId == TestDatabase.ClientId)));
            Assert.Equal(2 * vRaids, Count(c => c.Raids));
            using (var vContext = fDb.NewContext())
                Assert.Equal("{\"BRV\":99}", vContext.AdminSettings.Single(x => x.ClientId == TestDatabase.ClientId && x.SettingName == "dkp_info").SettingValue);
        }

        [Fact]
        public void Sample_refuses_an_unknown_guild()
        {
            Assert.Throws<InvalidOperationException>(() => Seed(pClientId: "no-such-guild"));
        }

        [Fact]
        public void GetSummary_over_seeded_data_reports_dkp_and_attendance()
        {
            Seed();

            // No forceCache header: the seeder cleared the cache, so the handler must compute a fresh summary
            var vResponse = new GetSummary.Function().FunctionHandler(Requests.Build("GET"), null);
            Assert.True(vResponse.StatusCode == 200, $"Expected 200, got {vResponse.StatusCode}: {vResponse.Body}");
            var vSummary = JsonConvert.DeserializeObject<SummaryModel>(vResponse.Body);
            var vModels = vSummary.Models.ToDictionary(m => m.CharacterName);

            // Active characters only
            Assert.Equal(19, vModels.Count);
            Assert.DoesNotContain("Quillon", vModels.Keys);

            // DKP = ticks earned - items bought + adjustments, worked out independently from the rows
            using (var vContext = fDb.NewContext())
            {
                var vCharacters = vContext.Characters.Where(x => x.ClientId == TestDatabase.ClientId && x.Active == 1).ToList();
                var vTickValues = vContext.Ticks.ToDictionary(t => t.TickId, t => t.Value);
                foreach (var vCharacter in vCharacters)
                {
                    double vEarned = vContext.TicksXCharacters.Where(x => x.IdCharacter == vCharacter.IdCharacter).ToList().Sum(x => vTickValues[x.IdTick]);
                    double vSpent = vContext.ItemsXCharacters.Where(x => x.CharacterId == vCharacter.IdCharacter).ToList().Sum(x => x.Dkp);
                    double vAdjusted = vContext.Adjustments.Where(x => x.IdCharacter == vCharacter.IdCharacter).ToList().Sum(x => x.Value);
                    Assert.Equal(vEarned - vSpent + vAdjusted, vModels[vCharacter.Name].CurrentDKP, 6);
                }
            }
            Assert.True(vModels.Values.Count(m => m.CurrentDKP > 0) >= 15);
            // Loot only went to characters who could afford it
            Assert.True(vModels.Values.Min(m => m.CurrentDKP) >= -15, "Only the penalty can take a character below zero");

            // Windows: 4 raids in 30 days, 7 in 60, all 8 in 90
            int TicksWithin(int pDays) => SampleDataSeeder.Raids.Where(r => r.DaysAgo <= pDays).Sum(r => r.TickCount);
            var vAldric = vModels["Aldric"];
            Assert.Equal(TicksWithin(30), vAldric.TotalTicks_30);
            Assert.Equal(TicksWithin(60), vAldric.TotalTicks_60);
            Assert.Equal(TicksWithin(90), vAldric.TotalTicks_90);
            Assert.True(vAldric.TotalTicks_30 < vAldric.TotalTicks_60 && vAldric.TotalTicks_60 < vAldric.TotalTicks_90);

            Assert.All(vModels.Values, m =>
            {
                Assert.InRange(m.Calculated_30, 0.0, 1.0);
                Assert.InRange(m.Calculated_60, 0.0, 1.0);
                Assert.InRange(m.Calculated_90, 0.0, 1.0);
            });
            // A recent recruit looks better over 30 days than 90; a fading raider the other way round
            Assert.True(vModels["Liora"].Calculated_30 > vModels["Liora"].Calculated_90);
            Assert.True(vModels["Isolde"].Calculated_30 < vModels["Isolde"].Calculated_90);
            // ...and the three windows are not all the same across the roster
            Assert.Contains(vModels.Values, m => m.Calculated_30 != m.Calculated_60 && m.Calculated_60 != m.Calculated_90);
            Assert.True(vModels.Values.Select(m => m.Calculated_30).Distinct().Count() >= 4);
        }

        // ---------- schema script ----------

        [Fact]
        public void Schema_script_is_embedded_and_splits_into_its_statements()
        {
            var vStatements = SchemaInstaller.SplitStatements(SchemaInstaller.LoadScript());

            Assert.StartsWith("SET NAMES utf8mb4", vStatements.First());
            Assert.StartsWith("SET FOREIGN_KEY_CHECKS = @OLD_FOREIGN_KEY_CHECKS", vStatements.Last());
            var vCreated = vStatements.Where(s => s.StartsWith("CREATE TABLE", StringComparison.Ordinal))
                .Select(s => s.Split('`')[1]).ToList();
            Assert.Equal(SchemaInstaller.Tables.OrderBy(x => x), vCreated.OrderBy(x => x));
            Assert.Equal(14, vStatements.Count(s => s.StartsWith("DROP TABLE IF EXISTS", StringComparison.Ordinal)));
            Assert.Equal(2 + 14 + 14 + 1, vStatements.Count);
            Assert.DoesNotContain(vStatements, s => s.Contains("--") || s.Contains("Usage:"));
        }

        [Fact]
        public void Statement_splitter_ignores_semicolons_in_quotes_and_comments()
        {
            const string vScript = "-- a comment; with a semicolon\n" +
                                   "CREATE TABLE `a;b` (x int) COMMENT='one; two';\n" +
                                   "/* block; comment */ INSERT INTO t VALUES ('it''s; fine', \"q;\\\"\");\n" +
                                   "# hash comment;\n" +
                                   "SELECT 1";

            var vStatements = SchemaInstaller.SplitStatements(vScript);

            Assert.Equal(3, vStatements.Count);
            Assert.Equal("CREATE TABLE `a;b` (x int) COMMENT='one; two'", vStatements[0]);
            Assert.Equal("INSERT INTO t VALUES ('it''s; fine', \"q;\\\"\")", vStatements[1]);
            Assert.Equal("SELECT 1", vStatements[2]);
        }

        [Fact]
        public void Cli_reports_help_and_rejects_bad_arguments_without_touching_the_database()
        {
            Assert.Equal(0, Program.Main(new[] { "--help" }));
            Assert.Equal(2, Program.Main(new string[0]));
            Assert.Equal(2, Program.Main(new[] { "frobnicate" }));
            Assert.Equal(2, Program.Main(new[] { "sample", "--client-id" }));
            Assert.Equal(2, Program.Main(new[] { "guild", "--colour", "red" }));
        }
    }
}

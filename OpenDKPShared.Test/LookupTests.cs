using System;
using System.Linq;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;
using OpenDKPShared.Operations;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// Name lookups that used StringComparison overloads EF Core can no longer translate.
    /// </summary>
    public class LookupTests : IDisposable
    {
        private readonly TestDatabase fDb = new TestDatabase();
        private readonly SeededGuild fSeed;

        public LookupTests()
        {
            fSeed = SeededGuild.Create(fDb);
        }

        public void Dispose() => fDb.Dispose();

        [Fact]
        public void Character_lookup_ignores_case_and_stays_inside_the_guild()
        {
            using (var vContext = fDb.NewContext())
            {
                Assert.Equal(fSeed.AliceId, CharacterHelper.GetCharacterByName(vContext, TestDatabase.ClientId, "aLiCe").IdCharacter);
                Assert.Equal(fSeed.OtherAliceId, CharacterHelper.GetCharacterByName(vContext, TestDatabase.OtherClientId, "ALICE").IdCharacter);
                Assert.Equal(fSeed.BobId, DkpConverters.CharacterNameToId(vContext, TestDatabase.ClientId, "  bob "));
            }
        }

        [Fact]
        public void Creating_a_raid_attendee_never_reuses_another_guilds_character()
        {
            using (var vContext = fDb.NewContext())
            {
                // Bob exists only in guild-1; asking for him in guild-2 must create a new guild-2 character
                var vCreated = CharacterHelper.CreateCharacterIfNeeded(vContext, TestDatabase.OtherClientId, "bob");

                Assert.NotEqual(fSeed.BobId, vCreated.IdCharacter);
                Assert.Equal(TestDatabase.OtherClientId, vCreated.ClientId);
                Assert.Equal("Bob", vCreated.Name);
                // And an existing name in the same guild is reused, regardless of case
                Assert.Equal(fSeed.AliceId, CharacterHelper.CreateCharacterIfNeeded(vContext, TestDatabase.ClientId, "ALICE").IdCharacter);
            }
        }

        [Fact]
        public void Item_lookup_ignores_surrounding_spaces()
        {
            // Case-insensitivity of this lookup relies on MySQL keeping the column collation through TRIM();
            // SQLite drops it, so only the trimming is checked here.
            using (var vContext = fDb.NewContext())
            {
                var vFound = ItemHelper.CreateItemIfNeeded(vContext, new Items { IdItem = -1, Name = "  Sword " });
                Assert.Equal("Sword", vFound.Name);
                Assert.Equal(1, vContext.Items.Count());
            }
        }

        [Fact]
        public void Character_raids_respect_the_lookback_window()
        {
            using (var vContext = fDb.NewContext())
            {
                Assert.Equal(new[] { "R1" }, RaidOperations.GetCharacterRaids(vContext, TestDatabase.ClientId, "BOB", 30).Select(r => r.Name));
                Assert.Equal(new[] { "R1", "R4" }, RaidOperations.GetCharacterRaids(vContext, TestDatabase.ClientId, "bob", 0).Select(r => r.Name).OrderBy(n => n));
            }
        }

        [Fact]
        public void Cache_round_trips_and_honours_the_requested_expiry()
        {
            using (var vContext = fDb.NewContext())
            {
                var vExpires = DateTime.Now.AddMinutes(5);
                CacheManager.SetCache(vContext, "Summary", "{}", TestDatabase.ClientId, vExpires);

                var vCache = CacheManager.GetCache(vContext, "SUMMARY", TestDatabase.ClientId);
                Assert.Equal("{}", vCache.CacheValue);
                Assert.Equal(vExpires, vCache.CacheExpires, TimeSpan.FromSeconds(1));
                Assert.Null(CacheManager.GetCache(vContext, "summary", TestDatabase.OtherClientId));
            }
        }
    }
}

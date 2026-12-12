using System;
using System.Linq;
using Newtonsoft.Json;
using OpenDKPShared.ClientModels;
using OpenDKPShared.DBModels;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// The DKP and attendance maths behind the summary page (GetSummary).
    /// </summary>
    public class SummaryTests : IDisposable
    {
        private readonly TestDatabase fDb = new TestDatabase();
        private readonly SeededGuild fSeed;

        public SummaryTests()
        {
            fSeed = SeededGuild.Create(fDb);
        }

        public void Dispose() => fDb.Dispose();

        private SummaryModel Summary(string pClientId = TestDatabase.ClientId)
        {
            using (var vContext = fDb.NewContext())
                return new GetSummary.Function().GetSummary(vContext, pClientId);
        }

        [Fact]
        public void Dkp_is_ticks_earned_minus_items_plus_adjustments()
        {
            var vSummary = Summary();

            Assert.Equal(17, vSummary.Models.Single(x => x.CharacterName == "Alice").CurrentDKP);
            Assert.Equal(13.5, vSummary.Models.Single(x => x.CharacterName == "Bob").CurrentDKP);
        }

        [Fact]
        public void Only_active_characters_of_the_requested_guild_are_listed()
        {
            var vNames = Summary().Models.Select(x => x.CharacterName).OrderBy(x => x).ToArray();

            Assert.Equal(new[] { "Alice", "Bob" }, vNames);
            Assert.Equal(100, Summary(TestDatabase.OtherClientId).Models.Single().CurrentDKP);
        }

        [Fact]
        public void Attendance_windows_count_ticks_from_raids_in_the_last_30_60_90_days()
        {
            var vAlice = Summary().Models.Single(x => x.CharacterName == "Alice");

            Assert.Equal((2, 2, 1.0), (vAlice.AttendedTicks_30, vAlice.TotalTicks_30, vAlice.Calculated_30));
            Assert.Equal((3, 3, 1.0), (vAlice.AttendedTicks_60, vAlice.TotalTicks_60, vAlice.Calculated_60));
            Assert.Equal((4, 4, 1.0), (vAlice.AttendedTicks_90, vAlice.TotalTicks_90, vAlice.Calculated_90));
            Assert.Equal((5, 5, 1.0), (vAlice.AttendedTicks_Life, vAlice.TotalTicks_Life, vAlice.Calculated_Life));
        }

        [Fact]
        public void Partial_attendance_is_a_ratio_and_lifetime_starts_at_first_raid()
        {
            var vBob = Summary().Models.Single(x => x.CharacterName == "Bob");

            Assert.Equal(0.5, vBob.Calculated_30, 6);
            Assert.Equal(1.0 / 3, vBob.Calculated_60, 6);
            Assert.Equal(0.25, vBob.Calculated_90, 6);
            Assert.Equal((2, 5), (vBob.AttendedTicks_Life, vBob.TotalTicks_Life));
        }

        [Fact]
        public void No_recent_raids_gives_zero_attendance_not_NaN()
        {
            // Remove every raid in the last 90 days: only the 200-day-old raid remains
            using (var vContext = fDb.NewContext())
            {
                vContext.Raids.RemoveRange(vContext.Raids.Where(x => x.IdRaid != fSeed.R4));
                vContext.SaveChanges();
            }

            var vSummary = Summary();
            var vAlice = vSummary.Models.Single(x => x.CharacterName == "Alice");

            Assert.Equal(0, vAlice.Calculated_30);
            Assert.Equal(0, vAlice.Calculated_90);
            // NaN would serialize as the bare token NaN, which browsers reject as invalid JSON
            Assert.DoesNotContain("NaN", JsonConvert.SerializeObject(vSummary));
        }

        [Fact]
        public void Main_change_restarts_the_30_day_window()
        {
            using (var vContext = fDb.NewContext())
            {
                vContext.Characters.Single(x => x.IdCharacter == fSeed.AliceId).MainChange = DateTime.Now.AddDays(-1);
                vContext.SaveChanges();
            }

            var vAlice = Summary().Models.Single(x => x.CharacterName == "Alice");

            // R1 was 5 days ago, before the main change, so none of its ticks count
            Assert.Equal(0, vAlice.AttendedTicks_30);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;

namespace DbSetup
{
    /// <summary>Thrown when the guild already has characters and the caller did not ask to seed anyway.</summary>
    public class SampleDataExistsException : InvalidOperationException
    {
        public SampleDataExistsException(string pMessage) : base(pMessage) { }
    }

    /// <summary>What a seeding run created.</summary>
    public class SeedResult
    {
        public int CharactersCreated { get; set; }
        public int CharactersReused { get; set; }
        public int Raids { get; set; }
        public int Ticks { get; set; }
        public int Attendances { get; set; }
        public int ItemsAwarded { get; set; }
        public int Adjustments { get; set; }
        public int SettingsCreated { get; set; }
        public int CacheRowsDeleted { get; set; }

        public override string ToString() =>
            $"characters created: {CharactersCreated} (reused: {CharactersReused}), raids: {Raids}, ticks: {Ticks}, " +
            $"attendances: {Attendances}, items awarded: {ItemsAwarded}, adjustments: {Adjustments}, " +
            $"settings created: {SettingsCreated}, cache rows cleared: {CacheRowsDeleted}";
    }

    /// <summary>
    /// Seeds a guild with realistic sample data so a new admin can try the app. Rows are written the way the
    /// Lambdas write them (InsertOrUpdateCharacter, InsertOrUpdateRaid via RaidHelper, InsertOrUpdateAdjustment,
    /// AdminSettings), including the audit trail, with UpdatedBy / CognitoUser "sample-data".
    /// All timestamps are UTC, as the Lambdas (which run in UTC) store them.
    /// </summary>
    public class SampleDataSeeder
    {
        public const string UpdatedBy = "sample-data";
        public const string DkpInfoSetting = "dkp_info";
        public const string SummaryCardSetting = "summary_card";

        public enum Profile { Core, Regular, Casual, Fading, Recruit, Departed, Alt }

        public sealed record RosterEntry(string Name, string Class, string Race, string Gender, string Rank, int Level,
            Profile Profile, string AltOf = null, bool Active = true, int? MainChangeDaysAgo = null);

        public sealed record RaidPlan(int DaysAgo, string Name, int TickCount);

        public sealed record AdjustmentPlan(int DaysAgo, string Characters, string Name, string Description, double Value);

        /// <summary>
        /// 20 characters covering every class in the client's Config.Classes, with ranks from Config.Ranks.
        /// Alts point at their main through IdAssociated and carry the lowest rank.
        /// </summary>
        public static readonly IReadOnlyList<RosterEntry> Roster = new[]
        {
            new RosterEntry("Aldric",  "Warrior",       "Human",     "Male",   "Godfather",   75, Profile.Core),
            new RosterEntry("Brynna",  "Cleric",        "High Elf",  "Female", "Underboss",   75, Profile.Core),
            new RosterEntry("Corwin",  "Enchanter",     "Erudite",   "Male",   "Consigliere", 75, Profile.Core),
            new RosterEntry("Daelith", "Druid",         "Wood Elf",  "Female", "Caporegime",  75, Profile.Regular),
            new RosterEntry("Elowen",  "Ranger",        "Wood Elf",  "Female", "Caporegime",  75, Profile.Core),
            new RosterEntry("Fenwick", "Rogue",         "Halfling",  "Male",   "Made Man",    75, Profile.Regular),
            new RosterEntry("Garrick", "Shadow Knight", "Dark Elf",  "Male",   "Made Man",    75, Profile.Regular),
            new RosterEntry("Halvard", "Shaman",        "Barbarian", "Male",   "Made Man",    75, Profile.Casual),
            new RosterEntry("Isolde",  "Wizard",        "Gnome",     "Female", "Made Man",    75, Profile.Fading),
            new RosterEntry("Jorund",  "Berserker",     "Dwarf",     "Male",   "Enforcer",    75, Profile.Regular),
            new RosterEntry("Kestrel", "Monk",          "Human",     "Female", "Enforcer",    75, Profile.Casual),
            new RosterEntry("Liora",   "Bard",          "Vah Shir",  "Female", "Picciotto",   74, Profile.Recruit),
            new RosterEntry("Maelis",  "Necromancer",   "Dark Elf",  "Female", "Picciotto",   73, Profile.Recruit),
            new RosterEntry("Norvik",  "Paladin",       "Dwarf",     "Male",   "Made Man",    75, Profile.Regular, MainChangeDaysAgo: 20),
            new RosterEntry("Orrin",   "Magician",      "Erudite",   "Male",   "Made Man",    75, Profile.Casual),
            new RosterEntry("Perrin",  "Beastlord",     "Iksar",     "Male",   "Enforcer",    75, Profile.Regular),
            new RosterEntry("Quillon", "Warrior",       "Ogre",      "Male",   "Made Man",    75, Profile.Departed, Active: false),
            new RosterEntry("Tamsin",  "Cleric",        "Halfling",  "Female", "Associate",   68, Profile.Alt, AltOf: "Halvard"),
            new RosterEntry("Ulric",   "Wizard",        "Human",     "Male",   "Associate",   65, Profile.Alt, AltOf: "Fenwick"),
            new RosterEntry("Vesna",   "Shaman",        "Troll",     "Female", "Associate",   70, Profile.Alt, AltOf: "Kestrel"),
        };

        /// <summary>8 raids over the last ~75 days: 4 in the last 30 days, 7 in the last 60, all 8 in the last 90.</summary>
        public static readonly IReadOnlyList<RaidPlan> Raids = new[]
        {
            new RaidPlan(73, "Sunken Halls of Vael", 3),
            new RaidPlan(58, "Thornwood Hollow", 3),
            new RaidPlan(47, "Sunken Halls of Vael", 4),
            new RaidPlan(38, "Frostmere Keep", 3),
            new RaidPlan(26, "The Ashen Spire", 3),
            new RaidPlan(17, "Hall of the Gloam King", 4),
            new RaidPlan(10, "Frostmere Keep", 2),
            new RaidPlan(3, "Hall of the Gloam King", 3),
        };

        public static readonly IReadOnlyList<AdjustmentPlan> AdjustmentPlans = new[]
        {
            new AdjustmentPlan(37, "Aldric", "Raid Leading", "Led Frostmere Keep", 25),
            new AdjustmentPlan(20, "Norvik", "DKP Transfer", "Carried over from previous main", 40),
            new AdjustmentPlan(16, "Aldric,Brynna,Corwin,Elowen", "Bonus", "First kill of the Gloam King", 10),
            new AdjustmentPlan(9, "Halvard", "Penalty", "Loot rules violation", -15),
        };

        /// <summary>Invented, generic fantasy item names.</summary>
        public static readonly IReadOnlyList<string> ItemNames = new[]
        {
            "Emberthread Cloak", "Gloamsteel Greaves", "Staff of the Quiet Moon", "Tidecaller's Ring",
            "Ashfall Helm", "Thornweave Belt", "Lantern of Lost Roads", "Rimefrost Gauntlets",
            "Mantle of the Gray Warden", "Duskglass Pendant", "Brindlehide Boots", "Mossgrown Bracer",
            "Starfall Shard", "Saltwind Sash", "Ironbark Shield", "Coldiron Spaulders",
            "Hollowbone Wand", "Veilwoven Robe", "Glimmerstone Earring", "Kingsbane Longsword",
        };

        private static readonly int[] ItemCosts = { 10, 15, 20, 25, 30, 40, 50, 65, 80 };
        private const double TickValue = 10;
        private const double FinalTickValue = 15;
        private const int MinBid = 10;
        private const int MaxBidAlt = 25;

        private readonly opendkpContext fDatabase;
        private readonly DateTime fNow;
        private readonly Random fRandom;

        /// <param name="pDatabase">The database to seed.</param>
        /// <param name="pUtcNow">"Now" for the generated history; defaults to DateTime.UtcNow.</param>
        /// <param name="pRandomSeed">Seed for the attendance and loot choices; the default gives repeatable data.</param>
        public SampleDataSeeder(opendkpContext pDatabase, DateTime? pUtcNow = null, int pRandomSeed = 20261212)
        {
            fDatabase = pDatabase ?? throw new ArgumentNullException(nameof(pDatabase));
            fNow = DateTime.SpecifyKind(pUtcNow ?? DateTime.UtcNow, DateTimeKind.Utc);
            fRandom = new Random(pRandomSeed);
        }

        /// <summary>
        /// Seeds the guild. Refuses (SampleDataExistsException) when the guild already has characters unless
        /// <paramref name="pForce"/>; with force it seeds anyway, reusing characters that already exist by name
        /// and leaving existing settings alone. Never deletes guild data; only the guild's cache rows are cleared.
        /// Everything is written in one transaction.
        /// </summary>
        public SeedResult Seed(string pClientId, bool pForce = false)
        {
            if (string.IsNullOrWhiteSpace(pClientId)) throw new ArgumentException("--client-id is required.");

            // No tracking: keeps EF from attaching the guild to every new row (which would bloat the audit JSON)
            Clients vClient = fDatabase.Clients.AsNoTracking().FirstOrDefault(x => x.ClientId == pClientId);
            if (vClient == null)
                throw new InvalidOperationException($"Guild '{pClientId}' does not exist; run the guild command first.");

            Pools vPool = fDatabase.Pools.AsNoTracking().FirstOrDefault(x => x.Name == GuildSetup.DefaultPoolName)
                          ?? fDatabase.Pools.AsNoTracking().OrderBy(x => x.Order).ThenBy(x => x.IdPool).FirstOrDefault();
            if (vPool == null)
                throw new InvalidOperationException("There are no DKP pools; run the pools command first.");

            int vExisting = fDatabase.Characters.Count(x => x.ClientId == pClientId);
            if (vExisting > 0 && !pForce)
                throw new SampleDataExistsException(
                    $"Guild '{pClientId}' already has {vExisting} character(s); not seeding sample data. Use --force to seed anyway (nothing is deleted).");

            var vResult = new SeedResult();
            using (var vTransaction = fDatabase.Database.BeginTransaction())
            {
                DateTime vFirstRaid = RaidTime(Raids.Max(r => r.DaysAgo));
                CreateCharacters(pClientId, vFirstRaid.AddDays(-2), vResult);

                var vBalances = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var vEntry in Roster) vBalances[vEntry.Name] = 0;

                // Replay the guild's history in date order so loot only goes to characters who could afford it
                var vEvents = Raids.Select(r => (Days: r.DaysAgo, Raid: r, Adjustment: (AdjustmentPlan)null))
                    .Concat(AdjustmentPlans.Select(a => (Days: a.DaysAgo, Raid: (RaidPlan)null, Adjustment: a)))
                    .OrderByDescending(e => e.Days);
                int vItemIndex = 0;
                foreach (var vEvent in vEvents)
                {
                    if (vEvent.Raid != null)
                        InsertRaid(pClientId, vPool, vEvent.Raid, vBalances, ref vItemIndex, vResult);
                    else
                        InsertAdjustment(pClientId, vEvent.Adjustment, vBalances, vResult);
                }

                CreateSettings(pClientId, vResult);

                // The Lambdas refresh the summary and item caches after a write; clear them so they rebuild
                var vCache = fDatabase.Cache.Where(x => x.ClientId == pClientId).ToList();
                fDatabase.Cache.RemoveRange(vCache);
                vResult.CacheRowsDeleted = vCache.Count;

                fDatabase.SaveChanges();
                vTransaction.Commit();
            }
            return vResult;
        }

        private static DateTime RaidStart(DateTime pNow, int pDaysAgo) => pNow.Date.AddDays(-pDaysAgo).AddHours(2);

        private DateTime RaidTime(int pDaysAgo) => RaidStart(fNow, pDaysAgo);

        private DateTime NotAfterNow(DateTime pTime) => pTime > fNow ? fNow : pTime;

        // ---------- Characters (as InsertOrUpdateCharacter PUT) ----------

        private void CreateCharacters(string pClientId, DateTime pWhen, SeedResult pResult)
        {
            var vIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // Mains first so alts can point at them
            foreach (var vEntry in Roster.OrderBy(e => e.AltOf == null ? 0 : 1))
            {
                string vName = vEntry.Name;
                Characters vExists = fDatabase.Characters.FirstOrDefault(x => x.ClientId == pClientId && x.Name == vName);
                if (vExists != null)
                {
                    vIds[vName] = vExists.IdCharacter;
                    pResult.CharactersReused++;
                    continue;
                }

                var vCharacter = new Characters
                {
                    Name = vEntry.Name,
                    Rank = vEntry.Rank,
                    Class = vEntry.Class,
                    Level = vEntry.Level,
                    Race = vEntry.Race,
                    Gender = vEntry.Gender,
                    Active = (sbyte)(vEntry.Active ? 1 : 0),
                    // Left at 0 for mains, EF omits it and the column default (-1, "no main") applies, as for app-entered characters
                    IdAssociated = vEntry.AltOf != null ? vIds[vEntry.AltOf] : 0,
                    MainChange = vEntry.MainChangeDaysAgo.HasValue ? fNow.Date.AddDays(-vEntry.MainChangeDaysAgo.Value) : null,
                    ClientId = pClientId
                };
                fDatabase.Add(vCharacter);
                fDatabase.SaveChanges();
                vIds[vName] = vCharacter.IdCharacter;
                pResult.CharactersCreated++;

                WriteAudit(pClientId, string.Empty, vCharacter, OpenDKPShared.DBModels.Audit.ACTION_CHAR_INSERT, pWhen);
            }
        }

        // ---------- Raids (as InsertOrUpdateRaid PUT, through RaidHelper) ----------

        private double Attendance(RosterEntry pEntry, int pDaysAgo, bool pMainAttends)
        {
            switch (pEntry.Profile)
            {
                case Profile.Core: return 0.95;
                case Profile.Regular: return 0.75;
                case Profile.Casual: return 0.45;
                case Profile.Fading: return pDaysAgo > 30 ? 0.9 : 0.15;
                case Profile.Recruit: return pDaysAgo <= 30 ? 0.9 : 0.0;
                case Profile.Departed: return pDaysAgo >= 55 ? 0.9 : 0.0;
                // Alts mostly fill in when their main is away
                case Profile.Alt: return pMainAttends ? 0.1 : 0.45;
                default: return 0;
            }
        }

        private void InsertRaid(string pClientId, Pools pPool, RaidPlan pPlan, Dictionary<string, double> pBalances,
            ref int pItemIndex, SeedResult pResult)
        {
            DateTime vTimestamp = RaidTime(pPlan.DaysAgo);
            DateTime vEntered = NotAfterNow(vTimestamp.AddHours(4));

            // Who was there for which tick: some arrive late or leave early
            var vTickAttendees = Enumerable.Range(0, pPlan.TickCount).Select(_ => new List<string>()).ToList();
            var vRaidAttendees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var vEntry in Roster.OrderBy(e => e.AltOf == null ? 0 : 1))
            {
                bool vMainAttends = vEntry.AltOf != null && vRaidAttendees.Contains(vEntry.AltOf);
                if (fRandom.NextDouble() >= Attendance(vEntry, pPlan.DaysAgo, vMainAttends)) continue;
                int vFirst = 0, vLast = pPlan.TickCount - 1;
                if (pPlan.TickCount > 2 && fRandom.NextDouble() < 0.12) vFirst = 1;
                if (pPlan.TickCount > 2 && fRandom.NextDouble() < 0.12) vLast = pPlan.TickCount - 2;
                for (int t = vFirst; t <= vLast; t++) vTickAttendees[t].Add(vEntry.Name);
                vRaidAttendees.Add(vEntry.Name);
            }
            // The app refuses a tick without attendees
            foreach (var vList in vTickAttendees.Where(l => l.Count == 0))
            {
                vList.Add(Roster[0].Name);
                vRaidAttendees.Add(Roster[0].Name);
            }

            var vTicks = new JArray();
            for (int t = 0; t < pPlan.TickCount; t++)
            {
                bool vFinal = t == pPlan.TickCount - 1;
                string vDescription = t == 0 ? "On Time" : vFinal ? "Final Kill" : $"Hour {t}";
                double vValue = vFinal ? FinalTickValue : TickValue;
                vTicks.Add(new JObject
                {
                    ["Description"] = vDescription,
                    ["Value"] = vValue,
                    ["Attendees"] = new JArray(vTickAttendees[t].ToArray())
                });
                foreach (string vName in vTickAttendees[t]) pBalances[vName] += vValue;
                pResult.Ticks++;
                pResult.Attendances += vTickAttendees[t].Count;
            }

            // Loot: a few drops per raid, won by an attendee who bid and could afford it
            var vItems = new JArray();
            int vDrops = fRandom.Next(2, 5);
            for (int d = 0; d < vDrops; d++)
            {
                string vItemName = ItemNames[pItemIndex++ % ItemNames.Count];
                int vCost = ItemCosts[fRandom.Next(ItemCosts.Length)];
                List<string> Bidders(int pCost, double pInterest) => vRaidAttendees
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Where(n => pBalances[n] >= pCost && (!IsAlt(n) || pCost <= MaxBidAlt) && fRandom.NextDouble() < pInterest)
                    .ToList();
                var vBidders = Bidders(vCost, 0.6);
                if (vBidders.Count == 0)
                {
                    vCost = MinBid;
                    vBidders = Bidders(vCost, 1.0);
                }
                if (vBidders.Count == 0) continue;
                string vWinner = vBidders[fRandom.Next(vBidders.Count)];
                pBalances[vWinner] -= vCost;
                vItems.Add(new JObject
                {
                    ["ItemName"] = vItemName,
                    // The client sends -1 for an item it could not find; RaidHelper then looks it up by name or creates it
                    ["ItemID"] = -1,
                    ["CharacterName"] = vWinner,
                    ["DkpValue"] = (double)vCost
                });
                pResult.ItemsAwarded++;
            }

            var vModelObject = new JObject
            {
                ["Name"] = pPlan.Name,
                ["Timestamp"] = vTimestamp,
                ["Pool"] = new JObject
                {
                    ["IdPool"] = pPool.IdPool,
                    ["Name"] = pPool.Name,
                    ["Description"] = pPool.Description,
                    ["Order"] = pPool.Order
                },
                ["Ticks"] = vTicks,
                ["Items"] = vItems,
                // Who and when, as InsertOrUpdateRaid sets them from the token and the clock
                ["UpdatedBy"] = UpdatedBy,
                ["UpdatedTimestamp"] = vEntered
            };
            dynamic vModel = vModelObject;

            Dictionary<string, Characters> vCharacterModels = RaidHelper.GetCharacterModels(fDatabase, pClientId, vModel);
            vModel.IdRaid = RaidHelper.CreateRaidId(fDatabase, pClientId, vModel);
            RaidHelper.InsertRaidItems(fDatabase, pClientId, vModel, vCharacterModels);
            RaidHelper.InsertRaidTicks(fDatabase, pClientId, vModel, vCharacterModels);
            fDatabase.SaveChanges();
            pResult.Raids++;

            WriteAudit(pClientId, string.Empty, vModelObject, OpenDKPShared.DBModels.Audit.ACTION_RAID_INSERT, vEntered);
        }

        private static bool IsAlt(string pName) =>
            Roster.Any(e => e.AltOf != null && string.Equals(e.Name, pName, StringComparison.OrdinalIgnoreCase));

        // ---------- Adjustments (as InsertOrUpdateAdjustment PUT) ----------

        private void InsertAdjustment(string pClientId, AdjustmentPlan pPlan, Dictionary<string, double> pBalances, SeedResult pResult)
        {
            // The client sends the date as yyyy-MM-dd
            DateTime vDate = fNow.Date.AddDays(-pPlan.DaysAgo);
            var vModel = new JObject
            {
                ["Character"] = pPlan.Characters,
                ["Name"] = pPlan.Name,
                ["Description"] = pPlan.Description,
                ["Value"] = pPlan.Value,
                ["Timestamp"] = vDate.ToString("yyyy-MM-dd")
            };

            foreach (string vCharacter in pPlan.Characters.Trim().Split(','))
            {
                var vAdjustment = new Adjustments
                {
                    Name = pPlan.Name,
                    Description = pPlan.Description,
                    Value = pPlan.Value,
                    Timestamp = vDate,
                    ClientId = pClientId,
                    IdCharacter = DkpConverters.CharacterNameToId(fDatabase, pClientId, vCharacter)
                };
                fDatabase.Add(vAdjustment);
                fDatabase.SaveChanges();
                pBalances[vCharacter.Trim()] += pPlan.Value;
                pResult.Adjustments++;
            }

            WriteAudit(pClientId, string.Empty, vModel, OpenDKPShared.DBModels.Audit.ACTION_ADJUST_INSERT, NotAfterNow(vDate.AddHours(18)));
        }

        // ---------- Admin settings (as AdminSettings POST) ----------

        private void CreateSettings(string pClientId, SeedResult pResult)
        {
            // Shapes of the client's DKPInfoModel and SummaryCardModel
            var vDkpInfo = new
            {
                BRV = 10,
                MinBid = MinBid,
                MinBidInc = 5,
                DKPCap = 500,
                MaxBidMain = 500,
                MaxBidAlt = MaxBidAlt,
                MaxBidRA = 50
            };
            var vSummaryCard = new
            {
                Ranks = "Godfather,Underboss,Consigliere,Caporegime,Made Man,Enforcer,Picciotto",
                ListSize = 5
            };
            if (CreateSetting(pClientId, DkpInfoSetting, JsonConvert.SerializeObject(vDkpInfo))) pResult.SettingsCreated++;
            if (CreateSetting(pClientId, SummaryCardSetting, JsonConvert.SerializeObject(vSummaryCard))) pResult.SettingsCreated++;
        }

        /// <summary>Creates the setting unless the guild already has it (an admin's own value wins).</summary>
        private bool CreateSetting(string pClientId, string pName, string pValue)
        {
            if (fDatabase.AdminSettings.Any(x => x.ClientId == pClientId && x.SettingName == pName)) return false;
            fDatabase.Add(new AdminSettings
            {
                ClientId = pClientId,
                SettingName = pName,
                SettingValue = pValue,
                UpdatedBy = UpdatedBy,
                UpdatedTimestamp = fNow
            });
            fDatabase.SaveChanges();
            return true;
        }

        // ---------- Audit (as AuditHelper.InsertAudit, but with the UTC clock the Lambdas run on) ----------

        private void WriteAudit(string pClientId, object pOld, object pNew, string pAction, DateTime pWhen)
        {
            var vSettings = new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore };
            fDatabase.Add(new Audit
            {
                OldValue = JsonConvert.SerializeObject(pOld, vSettings),
                NewValue = JsonConvert.SerializeObject(pNew, vSettings),
                Timestamp = pWhen,
                CognitoUser = UpdatedBy,
                Action = pAction,
                ClientId = pClientId
            });
            fDatabase.SaveChanges();
        }
    }
}

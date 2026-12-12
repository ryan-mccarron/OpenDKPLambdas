using System;
using System.Collections.Generic;
using System.Linq;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using OpenDKPShared.ClientModels;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.SystemTextJson.DefaultLambdaJsonSerializer))]

namespace GetSummary
{
    public class Function
    {
        private double totalTicks30 = 0.0;
        private double totalTicks60 = 0.0;
        private double totalTicks90 = 0.0;

        /// <summary>
        /// Lambda to fetch all characters from the character table
        /// </summary>
        /// <param name="pRequest">Incoming API Gateway request object, not used currently</param>
        /// <param name="pContext">Incoming Lambda Context object, not used currently</param>
        /// <returns></returns>
        public APIGatewayProxyResponse FunctionHandler(APIGatewayProxyRequest pRequest, ILambdaContext pContext)
        {
            if (pRequest.Headers != null && pRequest.Headers.Count > 0 && pRequest.Headers.Keys.Contains("warmup")) return HttpHelper.WarmupResponse();
            bool vForceUpdate = false;
            
            if (pRequest.Headers != null && pRequest.Headers.Count > 0 && pRequest.Headers.Keys.Any(k => string.Equals(k, "forceCache", StringComparison.OrdinalIgnoreCase)))
            {
                Console.WriteLine("---ForceCache Requested");
                vForceUpdate = true;
            }
            if ( HttpHelper.TriggeredLambda(pRequest))
            {
                Console.WriteLine("Auto triggered force cache update detected");
                vForceUpdate = true;
            }

            //We need to retrieve the ClientId for multitenancy purposes
            var vClientId = pRequest.Headers["clientid"];

            SummaryModel vModel = GetCachedModel(vForceUpdate, vClientId);
            return HttpHelper.HandleResponse(vModel, 200);
        }

        public SummaryModel GetCachedModel(bool pForceUpdate, string pClientId)
        {
            SummaryModel vReturnModel = new SummaryModel();
            using (opendkpContext vDatabase = new opendkpContext())
            {
                Cache vCachedSummary = CacheManager.GetCache(vDatabase, CacheManager.SUMMARY, pClientId);
                if (!pForceUpdate && vCachedSummary != null && DateTime.Compare(vCachedSummary.CacheExpires, DateTime.Now) > 0)
                {
                    vReturnModel = JsonConvert.DeserializeObject<SummaryModel>(vCachedSummary.CacheValue);
                }
                else
                {
                    vReturnModel = GetSummary(vDatabase, pClientId);
                    CacheManager.SetCache(vDatabase,
                        CacheManager.SUMMARY,
                        JsonConvert.SerializeObject(vReturnModel),
                        pClientId);
                }
            }
            return vReturnModel;
        }

        public SummaryModel GetSummary(opendkpContext pDatabase, string pClientId)
        {
            SummaryModel vModel = new SummaryModel();
            try
            {
                // Split query: three collection includes in one SQL statement would multiply rows
                var vResult = pDatabase.Characters
                    .Where(x => x.ClientId == pClientId && x.Active == 1)
                    .Include("TicksXCharacters.IdTickNavigation.Raid")
                    .Include("Adjustments")
                    .Include("ItemsXCharacters")
                    .AsSplitQuery()
                    .ToList();

                // "Raid on or after midnight N days ago" is the same as comparing Timestamp.Date, and translates to SQL
                DateTime v30Start = DateTime.Now.AddDays(-30).Date;
                DateTime v60Start = DateTime.Now.AddDays(-60).Date;
                DateTime v90Start = DateTime.Now.AddDays(-90).Date;

                totalTicks30 = pDatabase.Ticks.Count(x => x.ClientId == pClientId && x.Raid.Timestamp >= v30Start);
                totalTicks60 = pDatabase.Ticks.Count(x => x.ClientId == pClientId && x.Raid.Timestamp >= v60Start);
                totalTicks90 = pDatabase.Ticks.Count(x => x.ClientId == pClientId && x.Raid.Timestamp >= v90Start);

                foreach (Characters vCharacter in vResult)
                {
                    PlayerSummaryModel vPlayerSummary = new PlayerSummaryModel();
                    vPlayerSummary.CurrentDKP = GetCharacterDkp(vCharacter, pClientId);
                    SetAttendance(pDatabase,pClientId, vCharacter, vPlayerSummary);
                    vModel.Models.Add(vPlayerSummary);
                }
                vModel.AsOfDate = DateTime.Now;
            }
            catch (Exception vException)
            {
                Console.WriteLine("Exception creating latest summary: " + vException);
            }
            return vModel;
        }

        public PlayerSummaryModel SetAttendance(opendkpContext pDatabase, string pClientId, Characters pCharacter, PlayerSummaryModel pPlayerSummaryModel)
        {

            pPlayerSummaryModel.CharacterName = pCharacter.Name;
            pPlayerSummaryModel.CharacterClass = pCharacter.Class;
            pPlayerSummaryModel.CharacterRank = pCharacter.Rank;
            pPlayerSummaryModel.CharacterStatus = pCharacter.Active.ToString();

            var vHasAttendedRaid = pCharacter.TicksXCharacters
                .Where(y => y.ClientId.Equals(pClientId))
                .OrderBy(x => x.IdTickNavigation.Raid.Timestamp)
                .FirstOrDefault();

            DateTime vCalculatedDate = DateTime.Now;
            if (vHasAttendedRaid != null)
                vCalculatedDate = vHasAttendedRaid.IdTickNavigation.Raid.Timestamp.Date;

            DateTime v30Day = DateTime.Now.AddDays(-30).Date;

            //If a player has main changed, we calculate their 30 day RA based off their latest main change date
            DateTime vMainChange = pCharacter.MainChange ?? DateTime.MinValue;
            v30Day = new[] { v30Day, vMainChange }.Max();

            pPlayerSummaryModel.AttendedTicks_30 = (double)pCharacter.TicksXCharacters
                .Where(x => x.ClientId.Equals(pClientId) && DateTime.Compare(x.IdTickNavigation.Raid.Timestamp.Date, v30Day) >= 0)
                .Count();
            pPlayerSummaryModel.TotalTicks_30 = totalTicks30;
            pPlayerSummaryModel.Calculated_30 = Ratio(pPlayerSummaryModel.AttendedTicks_30, pPlayerSummaryModel.TotalTicks_30);

            pPlayerSummaryModel.AttendedTicks_60 = (double)pCharacter.TicksXCharacters
                .Where(x => x.ClientId.Equals(pClientId) && DateTime.Compare(x.IdTickNavigation.Raid.Timestamp.Date, DateTime.Now.AddDays(-60).Date) >= 0)
                .Count();

            pPlayerSummaryModel.TotalTicks_60 = totalTicks60;
            pPlayerSummaryModel.Calculated_60 = Ratio(pPlayerSummaryModel.AttendedTicks_60, pPlayerSummaryModel.TotalTicks_60);

            pPlayerSummaryModel.AttendedTicks_90 = (double)pCharacter.TicksXCharacters
                .Where(x => x.ClientId.Equals(pClientId) && DateTime.Compare(x.IdTickNavigation.Raid.Timestamp.Date, DateTime.Now.AddDays(-90).Date) >= 0)
                .Count();
            pPlayerSummaryModel.TotalTicks_90 = totalTicks90;
            pPlayerSummaryModel.Calculated_90 = Ratio(pPlayerSummaryModel.AttendedTicks_90, pPlayerSummaryModel.TotalTicks_90);

            pPlayerSummaryModel.AttendedTicks_Life = (double)pCharacter.TicksXCharacters
                .Where(x => x.ClientId.Equals(pClientId) && DateTime.Compare(x.IdTickNavigation.Raid.Timestamp.Date, vCalculatedDate.Date) >= 0)
                .Count();

            DateTime vLifeStart = vCalculatedDate.Date;
            pPlayerSummaryModel.TotalTicks_Life = pDatabase.Ticks
                .Count(x => x.ClientId == pClientId && x.Raid.Timestamp >= vLifeStart);
            pPlayerSummaryModel.Calculated_Life = Ratio(pPlayerSummaryModel.AttendedTicks_Life, pPlayerSummaryModel.TotalTicks_Life);

            return pPlayerSummaryModel;
        }

        /// <summary>
        /// Attendance ratio; 0 when there were no ticks in the window (previously NaN, which is not valid JSON)
        /// </summary>
        private static double Ratio(double pAttended, double pTotal)
        {
            return pTotal > 0 ? pAttended / pTotal : 0.0;
        }

        private double GetCharacterDkp(Characters pCharacter, string pClientId)
        {
            double vDkp = 0;
            vDkp += pCharacter.TicksXCharacters.Where(y => y.ClientId.Equals(pClientId)).Sum(x => x.IdTickNavigation.Value);
            vDkp -= pCharacter.ItemsXCharacters.Where(y => y.ClientId.Equals(pClientId)).Sum(x => x.Dkp);
            vDkp += pCharacter.Adjustments.Where(y => y.ClientId.Equals(pClientId)).Sum(x => x.Value);
            return vDkp;
        }
    }
}

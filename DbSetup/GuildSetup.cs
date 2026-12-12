using System;
using System.Linq;
using OpenDKPShared.DBModels;

namespace DbSetup
{
    /// <summary>The values of the guild's row in the clients table.</summary>
    public class GuildOptions
    {
        public string ClientId { get; set; }
        public string Name { get; set; }
        public string Subdomain { get; set; }
        public string UserPool { get; set; }
        public string WebClientId { get; set; }
        /// <summary>Optional; null leaves an existing value unchanged.</summary>
        public string Website { get; set; }
    }

    public enum UpsertResult { Created, Updated, Unchanged }

    /// <summary>
    /// Idempotent setup of the guild (clients row) and the global DKP pools.
    /// </summary>
    public static class GuildSetup
    {
        public const string DefaultPoolName = "Main";
        public const string DefaultPoolDescription = "Main DKP pool";

        /// <summary>
        /// Inserts or updates the clients row. A single-guild deployment has no Cognito identity pool
        /// (Identity = "") and no admin IAM role (AssumedRole = null).
        /// </summary>
        public static UpsertResult UpsertGuild(opendkpContext pDatabase, GuildOptions pOptions)
        {
            Validate(pOptions);
            string vClientId = pOptions.ClientId.Trim();
            Clients vClient = pDatabase.Clients.FirstOrDefault(x => x.ClientId == vClientId);
            bool vCreated = vClient == null;
            if (vCreated)
            {
                vClient = new Clients { ClientId = vClientId };
                pDatabase.Clients.Add(vClient);
            }

            vClient.Name = pOptions.Name.Trim();
            vClient.Subdomain = pOptions.Subdomain.Trim();
            vClient.UserPool = pOptions.UserPool.Trim();
            vClient.WebClientId = pOptions.WebClientId.Trim();
            vClient.Identity = string.Empty;
            vClient.AssumedRole = null;
            if (pOptions.Website != null) vClient.Website = pOptions.Website.Trim();

            bool vChanged = vCreated || pDatabase.Entry(vClient).Properties.Any(p => p.IsModified);
            pDatabase.SaveChanges();
            return vCreated ? UpsertResult.Created : vChanged ? UpsertResult.Updated : UpsertResult.Unchanged;
        }

        /// <summary>
        /// Pools are global (shared by every guild). Makes sure at least one exists; returns the pool created,
        /// or null when there already was one.
        /// </summary>
        public static Pools EnsurePools(opendkpContext pDatabase)
        {
            if (pDatabase.Pools.Any()) return null;
            var vPool = new Pools { Name = DefaultPoolName, Description = DefaultPoolDescription, Order = 1 };
            pDatabase.Pools.Add(vPool);
            pDatabase.SaveChanges();
            return vPool;
        }

        private static void Validate(GuildOptions pOptions)
        {
            void Require(string pValue, string pOption, int pMaxLength)
            {
                if (string.IsNullOrWhiteSpace(pValue))
                    throw new ArgumentException($"{pOption} is required.");
                if (pValue.Trim().Length > pMaxLength)
                    throw new ArgumentException($"{pOption} must be at most {pMaxLength} characters.");
            }
            // clientId is varchar(256) in clients but varchar(255) in every table that references it
            Require(pOptions.ClientId, "--client-id", 255);
            Require(pOptions.Name, "--name", 256);
            Require(pOptions.Subdomain, "--subdomain", 256);
            Require(pOptions.UserPool, "--user-pool", 256);
            Require(pOptions.WebClientId, "--web-client-id", 256);
            if (pOptions.Website != null && pOptions.Website.Trim().Length > 256)
                throw new ArgumentException("--website must be at most 256 characters.");
        }
    }
}

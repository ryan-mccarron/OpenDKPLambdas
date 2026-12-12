using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenDKPShared.DBModels;

namespace DbSetup
{
    /// <summary>
    /// Prepares the production database for a single-guild deployment. The connection string comes from
    /// the OPENDKP_DB_CONNECTION environment variable and is never printed.
    /// </summary>
    public static class Program
    {
        private const string HelpText =
@"DbSetup - prepares the OpenDKP database for a single-guild deployment.

The MySQL / TiDB connection string is read from the OPENDKP_DB_CONNECTION environment variable.

Usage: DbSetup <command> [options]

Commands:
  schema    Creates the database if needed and applies database-schema/opendkp-db-structure.sql
            when table `clients` does not exist. Does nothing if the schema is already installed.

  guild     Inserts or updates the guild's row in `clients` (idempotent).
              --client-id <id>          Guild id (required)
              --name <name>             Display name (required)
              --subdomain <sub>         Subdomain (required)
              --user-pool <poolId>      Cognito user pool id (required)
              --web-client-id <id>      Cognito app client id (required)
              --website <url>           Guild website (optional; omitted leaves the current value)

  pools     Makes sure at least one DKP pool exists (""Main"", order 1). Pools are shared by all guilds.

  sample    Seeds sample characters, raids, items, adjustments and settings for a guild.
              --client-id <id>          Guild id (required)
              --force                   Seed even if the guild already has characters (never deletes)

  help      Shows this text (also -h, --help).

Exit codes: 0 success, 1 error, 2 bad arguments, 3 sample refused because the guild has data.";

        private static readonly Dictionary<string, (string[] Values, string[] Flags)> Options =
            new Dictionary<string, (string[], string[])>(StringComparer.OrdinalIgnoreCase)
            {
                ["schema"] = (new string[0], new string[0]),
                ["guild"] = (new[] { "client-id", "name", "subdomain", "user-pool", "web-client-id", "website" }, new string[0]),
                ["pools"] = (new string[0], new string[0]),
                ["sample"] = (new[] { "client-id" }, new[] { "force" }),
            };

        public static int Main(string[] pArgs)
        {
            if (pArgs.Length == 0)
            {
                Console.Error.WriteLine(HelpText);
                return 2;
            }
            string vCommand = pArgs[0];
            if (IsHelp(vCommand) || pArgs.Skip(1).Any(IsHelp))
            {
                Console.WriteLine(HelpText);
                return 0;
            }

            try
            {
                if (!Options.TryGetValue(vCommand, out var vKnown))
                    throw new ArgumentException($"Unknown command '{vCommand}'. Run with --help to see the commands.");
                var vOptions = ParseOptions(pArgs.Skip(1).ToArray(), vKnown.Values, vKnown.Flags);

                string vConnectionString = Environment.GetEnvironmentVariable(opendkpContext.ConnectionStringVariable);
                if (string.IsNullOrWhiteSpace(vConnectionString))
                {
                    Console.Error.WriteLine($"Error: set the {opendkpContext.ConnectionStringVariable} environment variable to the database connection string.");
                    return 1;
                }

                switch (vCommand.ToLowerInvariant())
                {
                    case "schema":
                        return SchemaInstaller.Run(vConnectionString, Console.Out, Console.Error);
                    case "guild":
                        return Guild(vOptions);
                    case "pools":
                        return Pools();
                    case "sample":
                        return Sample(vOptions);
                }
                return 2;
            }
            catch (ArgumentException vException)
            {
                Console.Error.WriteLine("Error: " + vException.Message);
                return 2;
            }
            catch (SampleDataExistsException vException)
            {
                Console.Error.WriteLine(vException.Message);
                return 3;
            }
            catch (Exception vException)
            {
                // Messages only: the connector's messages name the server and user at most, never the password
                Console.Error.WriteLine("Error: " + vException.Message);
                Exception vInner = vException.GetBaseException();
                if (vInner != vException) Console.Error.WriteLine("  Cause: " + vInner.Message);
                return 1;
            }
        }

        private static bool IsHelp(string pArg) =>
            pArg is "-h" or "--help" or "-?" or "/?" || string.Equals(pArg, "help", StringComparison.OrdinalIgnoreCase);

        /// <summary>Parses "--name value" pairs and "--flag" switches; rejects anything else.</summary>
        internal static Dictionary<string, string> ParseOptions(string[] pArgs, string[] pValues, string[] pFlags)
        {
            var vResult = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pArgs.Length; i++)
            {
                string vArg = pArgs[i];
                if (!vArg.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Unexpected argument '{vArg}'.");
                string vName = vArg.Substring(2);
                string vValue = null;
                int vEquals = vName.IndexOf('=');
                if (vEquals >= 0)
                {
                    vValue = vName.Substring(vEquals + 1);
                    vName = vName.Substring(0, vEquals);
                }

                if (pFlags.Contains(vName, StringComparer.OrdinalIgnoreCase))
                {
                    if (vValue != null) throw new ArgumentException($"--{vName} does not take a value.");
                    vResult[vName] = "true";
                }
                else if (pValues.Contains(vName, StringComparer.OrdinalIgnoreCase))
                {
                    if (vValue == null)
                    {
                        if (i + 1 >= pArgs.Length) throw new ArgumentException($"--{vName} needs a value.");
                        vValue = pArgs[++i];
                    }
                    vResult[vName] = vValue;
                }
                else
                {
                    throw new ArgumentException($"Unknown option '--{vName}' for this command.");
                }
            }
            return vResult;
        }

        private static string Get(Dictionary<string, string> pOptions, string pName) =>
            pOptions.TryGetValue(pName, out var vValue) ? vValue : null;

        private static int Guild(Dictionary<string, string> pOptions)
        {
            var vGuild = new GuildOptions
            {
                ClientId = Get(pOptions, "client-id"),
                Name = Get(pOptions, "name"),
                Subdomain = Get(pOptions, "subdomain"),
                UserPool = Get(pOptions, "user-pool"),
                WebClientId = Get(pOptions, "web-client-id"),
                Website = Get(pOptions, "website")
            };
            using (var vDatabase = new opendkpContext())
            {
                UpsertResult vResult = GuildSetup.UpsertGuild(vDatabase, vGuild);
                Console.WriteLine($"Guild '{vGuild.ClientId.Trim()}': {vResult.ToString().ToLowerInvariant()}.");
            }
            return 0;
        }

        private static int Pools()
        {
            using (var vDatabase = new opendkpContext())
            {
                Pools vCreated = GuildSetup.EnsurePools(vDatabase);
                if (vCreated != null)
                    Console.WriteLine($"Created pool '{vCreated.Name}' (id {vCreated.IdPool}).");
                else
                    Console.WriteLine($"Pools already exist ({vDatabase.Pools.Count()}); nothing to do.");
            }
            return 0;
        }

        private static int Sample(Dictionary<string, string> pOptions)
        {
            string vClientId = Get(pOptions, "client-id");
            if (string.IsNullOrWhiteSpace(vClientId)) throw new ArgumentException("--client-id is required.");
            bool vForce = pOptions.ContainsKey("force");
            using (var vDatabase = new opendkpContext())
            {
                SeedResult vResult = new SampleDataSeeder(vDatabase).Seed(vClientId.Trim(), vForce);
                Console.WriteLine($"Sample data seeded for '{vClientId.Trim()}': {vResult}.");
            }
            return 0;
        }
    }
}

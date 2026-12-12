using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MySql.Data.MySqlClient;

namespace DbSetup
{
    /// <summary>
    /// Applies database-schema/opendkp-db-structure.sql (embedded in this assembly) to an empty database.
    /// </summary>
    public static class SchemaInstaller
    {
        private const string ResourceName = "DbSetup.opendkp-db-structure.sql";

        /// <summary>The table whose presence means "the schema is already installed".</summary>
        public const string MarkerTable = "clients";

        /// <summary>Every table the schema script creates.</summary>
        public static readonly string[] Tables =
        {
            "clients", "admin_settings", "audit", "cache", "characters", "adjustments", "items", "pools",
            "raids", "items_x_characters", "ticks", "ticks_x_characters", "user_requests", "user_x_character"
        };

        public static string LoadScript()
        {
            using (Stream vStream = typeof(SchemaInstaller).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (vStream == null)
                    throw new InvalidOperationException($"Embedded resource {ResourceName} is missing from the build.");
                using (var vReader = new StreamReader(vStream, Encoding.UTF8))
                    return vReader.ReadToEnd();
            }
        }

        /// <summary>
        /// Splits a MySQL script into statements on semicolons that are outside quotes and comments, dropping
        /// comments. Good enough for plain DDL scripts; DELIMITER blocks (procedures, triggers) are not supported.
        /// </summary>
        public static IReadOnlyList<string> SplitStatements(string pScript)
        {
            var vStatements = new List<string>();
            var vCurrent = new StringBuilder();
            int i = 0;
            int n = pScript.Length;

            void Flush()
            {
                string vStatement = vCurrent.ToString().Trim();
                if (vStatement.Length > 0) vStatements.Add(vStatement);
                vCurrent.Clear();
            }

            while (i < n)
            {
                char c = pScript[i];
                char vNext = i + 1 < n ? pScript[i + 1] : '\0';

                // "-- " comment (MySQL requires whitespace after --) and "#" comment: skip to end of line
                if ((c == '-' && vNext == '-' && (i + 2 >= n || char.IsWhiteSpace(pScript[i + 2]))) || c == '#')
                {
                    while (i < n && pScript[i] != '\n') i++;
                    continue;
                }
                // /* block comment */
                if (c == '/' && vNext == '*')
                {
                    int vEnd = pScript.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = vEnd < 0 ? n : vEnd + 2;
                    vCurrent.Append(' ');
                    continue;
                }
                // quoted string or identifier: copy verbatim, honouring backslash escapes and doubled quotes
                if (c == '\'' || c == '"' || c == '`')
                {
                    char vQuote = c;
                    vCurrent.Append(c);
                    i++;
                    while (i < n)
                    {
                        char q = pScript[i];
                        vCurrent.Append(q);
                        i++;
                        if (q == '\\' && vQuote != '`' && i < n)
                        {
                            vCurrent.Append(pScript[i]);
                            i++;
                        }
                        else if (q == vQuote)
                        {
                            if (i < n && pScript[i] == vQuote)
                            {
                                vCurrent.Append(pScript[i]);
                                i++;
                            }
                            else break;
                        }
                    }
                    continue;
                }
                if (c == ';')
                {
                    Flush();
                    i++;
                    continue;
                }
                vCurrent.Append(c);
                i++;
            }
            Flush();
            return vStatements;
        }

        /// <summary>
        /// Creates the database named in the connection string if it does not exist, then applies the schema
        /// unless the marker table already exists. Returns the process exit code.
        /// </summary>
        public static int Run(string pConnectionString, TextWriter pOut, TextWriter pError)
        {
            var vBuilder = new MySqlConnectionStringBuilder(pConnectionString);
            string vDatabase = vBuilder.Database;
            if (string.IsNullOrWhiteSpace(vDatabase))
            {
                pError.WriteLine("The connection string must name a database (database=...).");
                return 1;
            }

            EnsureDatabase(vBuilder, vDatabase, pOut);

            // The script saves and restores FOREIGN_KEY_CHECKS through a user variable (@OLD_FOREIGN_KEY_CHECKS),
            // which MySql.Data rejects as an undefined parameter unless user variables are allowed.
            vBuilder.AllowUserVariables = true;
            using (var vConnection = new MySqlConnection(vBuilder.ConnectionString))
            {
                vConnection.Open();
                var vExisting = ExistingTables(vConnection);
                var vMissing = Tables.Where(t => !vExisting.Contains(t)).ToList();

                if (vExisting.Contains(MarkerTable) && vMissing.Count == 0)
                {
                    pOut.WriteLine($"Schema already installed in `{vDatabase}` (table `{MarkerTable}` exists); nothing to do.");
                    return 0;
                }

                // Partial schema (e.g. an earlier run stopped half way). The script starts with DROP TABLE IF EXISTS
                // for every table, so re-running it is only safe while none of them holds data.
                var vNonEmpty = Tables.Where(t => vExisting.Contains(t) && HasRows(vConnection, t)).ToList();
                if (vNonEmpty.Count > 0)
                {
                    pError.WriteLine($"The schema is incomplete (missing: {string.Join(", ", vMissing)}) but these tables already hold data: {string.Join(", ", vNonEmpty)}.");
                    pError.WriteLine("Applying the schema script would drop them; refusing. Fix the database by hand.");
                    return 1;
                }
                if (vExisting.Overlaps(Tables))
                    pOut.WriteLine($"The schema is incomplete (missing: {string.Join(", ", vMissing)}) and the existing tables are empty; re-applying it.");

                var vStatements = SplitStatements(LoadScript());
                pOut.WriteLine($"Applying schema to `{vDatabase}` ({vStatements.Count} statements)...");
                foreach (string vStatement in vStatements)
                {
                    using (var vCommand = new MySqlCommand(vStatement, vConnection))
                    {
                        vCommand.CommandTimeout = 120;
                        try
                        {
                            vCommand.ExecuteNonQuery();
                        }
                        catch (MySqlException vException)
                        {
                            string vFirstLine = vStatement.Split('\n')[0].Trim();
                            throw new InvalidOperationException($"Schema statement failed: {vFirstLine} ... ({vException.Message})", vException);
                        }
                    }
                }

                vExisting = ExistingTables(vConnection);
                vMissing = Tables.Where(t => !vExisting.Contains(t)).ToList();
                if (vMissing.Count > 0)
                {
                    pError.WriteLine($"Schema applied but these tables are still missing: {string.Join(", ", vMissing)}.");
                    return 1;
                }
                pOut.WriteLine($"Schema installed: {Tables.Length} tables created.");
                return 0;
            }
        }

        private static void EnsureDatabase(MySqlConnectionStringBuilder pBuilder, string pDatabase, TextWriter pOut)
        {
            var vServerBuilder = new MySqlConnectionStringBuilder(pBuilder.ConnectionString) { Database = string.Empty };
            using (var vConnection = new MySqlConnection(vServerBuilder.ConnectionString))
            {
                vConnection.Open();
                using (var vCheck = new MySqlCommand("SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @name", vConnection))
                {
                    vCheck.Parameters.AddWithValue("@name", pDatabase);
                    if (Convert.ToInt64(vCheck.ExecuteScalar()) > 0) return;
                }
                pOut.WriteLine($"Database `{pDatabase}` does not exist; creating it.");
                string vQuoted = "`" + pDatabase.Replace("`", "``") + "`";
                using (var vCreate = new MySqlCommand(
                    $"CREATE DATABASE IF NOT EXISTS {vQuoted} CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci", vConnection))
                {
                    vCreate.ExecuteNonQuery();
                }
            }
        }

        private static HashSet<string> ExistingTables(MySqlConnection pConnection)
        {
            var vTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var vCommand = new MySqlCommand(
                "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()", pConnection))
            using (var vReader = vCommand.ExecuteReader())
            {
                while (vReader.Read()) vTables.Add(vReader.GetString(0));
            }
            return vTables;
        }

        private static bool HasRows(MySqlConnection pConnection, string pTable)
        {
            using (var vCommand = new MySqlCommand($"SELECT 1 FROM `{pTable}` LIMIT 1", pConnection))
                return vCommand.ExecuteScalar() != null;
        }
    }
}

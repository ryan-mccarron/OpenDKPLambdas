using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Amazon.Lambda.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using OpenDKPShared.DBModels;
using OpenDKPShared.Helpers;

// Production code reaches the database and AWS through static seams, so tests must not run in parallel:
// parallelization is turned off in xunit.runner.json.

namespace OpenDKPShared.Test
{
    /// <summary>
    /// An in-memory SQLite database with the OpenDKP schema. While it is alive, contexts created by
    /// production code (new opendkpContext()) use it, and Lambda-to-Lambda calls are recorded instead of sent.
    /// </summary>
    public sealed class TestDatabase : IDisposable
    {
        public const string ClientId = "guild-1";
        public const string OtherClientId = "guild-2";
        public const string UserPool = "us-east-2_TestPool";
        public const string WebClientId = "test-web-client";
        public const string OtherWebClientId = "other-web-client";
        public const string AdminRole = "DkpAdminRole";

        private readonly SqliteConnection fConnection;
        public DbContextOptions<opendkpContext> Options { get; }
        public List<(string Function, string Payload)> LambdaInvocations { get; } = new List<(string, string)>();

        public TestDatabase()
        {
            fConnection = new SqliteConnection("DataSource=:memory:");
            fConnection.Open();
            Options = new DbContextOptionsBuilder<opendkpContext>()
                .UseSqlite(fConnection)
                .ReplaceService<IModelCustomizer, SqliteModelCustomizer>()
                .Options;

            using (var vContext = NewContext())
            {
                vContext.Database.EnsureCreated();
                vContext.Clients.Add(NewClient(ClientId, "guild1", WebClientId));
                vContext.Clients.Add(NewClient(OtherClientId, "guild2", OtherWebClientId));
                vContext.Pools.Add(new Pools { IdPool = 1, Name = "Main", Description = "Main pool", Order = 1 });
                vContext.SaveChanges();
            }

            opendkpContext.OptionsOverride = Options;
            LambdaHelper.InvokeOverride = (vFunction, vPayload) =>
            {
                LambdaInvocations.Add((vFunction, vPayload));
                return Task.FromResult(new InvokeResponse { StatusCode = 202 });
            };
        }

        public opendkpContext NewContext() => new opendkpContext(Options);

        private static Clients NewClient(string pId, string pSubdomain, string pWebClientId) => new Clients
        {
            ClientId = pId,
            Name = pSubdomain,
            Subdomain = pSubdomain,
            Identity = "us-east-2:identity",
            UserPool = UserPool,
            WebClientId = pWebClientId,
            AssumedRole = AdminRole
        };

        public void Dispose()
        {
            opendkpContext.OptionsOverride = null;
            LambdaHelper.InvokeOverride = null;
            fConnection.Dispose();
        }
    }

    /// <summary>
    /// Adapts the MySQL-oriented model to SQLite for tests:
    /// - MySQL auto-increments the id column of the composite (id, clientId) keys; SQLite only generates
    ///   values for a single INTEGER PRIMARY KEY, so the id column alone becomes the key.
    /// - MySQL's default collation is case-insensitive; text columns get SQLite's NOCASE collation to match.
    /// </summary>
    public class SqliteModelCustomizer : RelationalModelCustomizer
    {
        public SqliteModelCustomizer(ModelCustomizerDependencies pDependencies) : base(pDependencies) { }

        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);

            modelBuilder.Entity<Adjustments>().HasKey(e => e.IdAdjustment);
            modelBuilder.Entity<Adjustments>().Property(e => e.IdAdjustment).HasColumnType("INTEGER");
            modelBuilder.Entity<Audit>().HasKey(e => e.Id);
            modelBuilder.Entity<Audit>().Property(e => e.Id).HasColumnType("INTEGER");
            modelBuilder.Entity<Cache>().Property(e => e.Id).HasColumnType("INTEGER");
            modelBuilder.Entity<Characters>().HasKey(e => e.IdCharacter);
            modelBuilder.Entity<Characters>().Property(e => e.IdCharacter).HasColumnType("INTEGER");
            modelBuilder.Entity<Items>().Property(e => e.IdItem).HasColumnType("INTEGER");
            modelBuilder.Entity<ItemsXCharacters>().HasKey(e => e.TransactionId);
            modelBuilder.Entity<ItemsXCharacters>().Property(e => e.TransactionId).HasColumnType("INTEGER");
            modelBuilder.Entity<Pools>().Property(e => e.IdPool).HasColumnType("INTEGER");
            modelBuilder.Entity<Raids>().HasKey(e => e.IdRaid);
            modelBuilder.Entity<Raids>().Property(e => e.IdRaid).HasColumnType("INTEGER");
            modelBuilder.Entity<Ticks>().HasKey(e => e.TickId);
            modelBuilder.Entity<Ticks>().Property(e => e.TickId).HasColumnType("INTEGER");
            modelBuilder.Entity<TicksXCharacters>().HasKey(e => e.Id);
            modelBuilder.Entity<TicksXCharacters>().Property(e => e.Id).HasColumnType("INTEGER");
            modelBuilder.Entity<UserRequests>().HasKey(e => e.Id);
            modelBuilder.Entity<UserRequests>().Property(e => e.Id).HasColumnType("INTEGER");

            // MySQL index names are per table (several tables have id_UNIQUE); SQLite's are per database
            foreach (var vEntity in modelBuilder.Model.GetEntityTypes())
                foreach (var vIndex in vEntity.GetIndexes())
                    vIndex.SetDatabaseName(vEntity.GetTableName() + "_" + vIndex.GetDatabaseName());

            foreach (var vProperty in modelBuilder.Model.GetEntityTypes()
                         .SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(string)))
            {
                vProperty.SetCollation("NOCASE");
            }
        }
    }
}

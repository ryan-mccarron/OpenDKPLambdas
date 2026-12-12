using System;
using OpenDKPShared.DBModels;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// Where the Lambdas get the database connection string: the environment locally, SSM Parameter Store in AWS.
    /// </summary>
    [Collection(EnvironmentCollection.Name)]
    public class ConnectionStringTests : IDisposable
    {
        private readonly string fSavedDirect = Environment.GetEnvironmentVariable(opendkpContext.ConnectionStringVariable);
        private readonly string fSavedParameter = Environment.GetEnvironmentVariable(opendkpContext.ConnectionParameterVariable);
        private readonly Func<string, string> fSavedReader = opendkpContext.ParameterReader;
        private int fReads;

        public ConnectionStringTests()
        {
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionStringVariable, null);
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionParameterVariable, null);
            opendkpContext.ResetCachedConnectionString();
            opendkpContext.ParameterReader = pName =>
            {
                fReads++;
                return pName == "/opendkp/test/db-connection" ? "server=from-ssm" : null;
            };
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionStringVariable, fSavedDirect);
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionParameterVariable, fSavedParameter);
            opendkpContext.ParameterReader = fSavedReader;
            opendkpContext.ResetCachedConnectionString();
        }

        [Fact]
        public void The_environment_variable_wins()
        {
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionStringVariable, "server=direct");
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionParameterVariable, "/opendkp/test/db-connection");

            Assert.Equal("server=direct", opendkpContext.ResolveConnectionString());
            Assert.Equal(0, fReads);
        }

        [Fact]
        public void The_SSM_parameter_is_read_once_and_cached()
        {
            Environment.SetEnvironmentVariable(opendkpContext.ConnectionParameterVariable, "/opendkp/test/db-connection");

            Assert.Equal("server=from-ssm", opendkpContext.ResolveConnectionString());
            Assert.Equal("server=from-ssm", opendkpContext.ResolveConnectionString());
            Assert.Equal(1, fReads);
        }

        [Fact]
        public void Missing_configuration_is_an_error()
        {
            Assert.Throws<InvalidOperationException>(() => opendkpContext.ResolveConnectionString());

            Environment.SetEnvironmentVariable(opendkpContext.ConnectionParameterVariable, "/opendkp/test/missing");
            Assert.Throws<InvalidOperationException>(() => opendkpContext.ResolveConnectionString());
        }
    }

    [Collection(EnvironmentCollection.Name)]
    public class FunctionNameTests
    {
        [Fact]
        public void Cache_refresh_targets_the_deployed_function_name()
        {
            string vSaved = Environment.GetEnvironmentVariable(Helpers.CacheManager.FunctionPrefixVariable);
            try
            {
                Environment.SetEnvironmentVariable(Helpers.CacheManager.FunctionPrefixVariable, null);
                Assert.Equal("GetSummary", Helpers.CacheManager.DeployedFunctionName("GetSummary"));

                Environment.SetEnvironmentVariable(Helpers.CacheManager.FunctionPrefixVariable, "opendkp-");
                Assert.Equal("opendkp-GetSummary", Helpers.CacheManager.DeployedFunctionName("GetSummary"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(Helpers.CacheManager.FunctionPrefixVariable, vSaved);
            }
        }
    }

    /// <summary>
    /// Tests that change process-wide environment variables run one at a time.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public class EnvironmentCollection
    {
        public const string Name = "Process environment";
    }
}

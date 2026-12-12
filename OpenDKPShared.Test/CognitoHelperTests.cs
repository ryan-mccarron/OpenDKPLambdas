using System;
using OpenDKPShared.Helpers;
using Xunit;

namespace OpenDKPShared.Test
{
    /// <summary>
    /// The ID token in the CognitoInfo header must be verified, not just decoded.
    /// </summary>
    public class CognitoHelperTests : IDisposable
    {
        private readonly TestDatabase fDb = new TestDatabase();

        public CognitoHelperTests()
        {
            TestTokens.UseTestKeys();
        }

        public void Dispose() => fDb.Dispose();

        private ClientModels.CognitoUser UserFor(string pToken, string pClientId = TestDatabase.ClientId)
        {
            using (var vContext = fDb.NewContext())
                return CognitoHelper.GetCognitoUser(vContext, Requests.Build("GET", pToken: pToken, pClientId: pClientId));
        }

        [Fact]
        public void Valid_token_maps_username_email_and_groups()
        {
            var vUser = UserFor(TestTokens.Create("raider", new[] { "DKP_ADMIN", "OTHER" }));

            Assert.Equal("raider", vUser.Username);
            Assert.Equal("raider@example.com", vUser.Email);
            Assert.Equal(new[] { "DKP_ADMIN", "OTHER" }, vUser.Groups);
            Assert.True(CognitoHelper.IsDkpAdmin(vUser));
        }

        [Fact]
        public void User_without_admin_group_is_not_an_admin()
        {
            Assert.False(CognitoHelper.IsDkpAdmin(UserFor(TestTokens.Create("raider"))));
        }

        [Fact]
        public void Token_signed_by_someone_else_is_rejected()
        {
            // The original code accepted any well-formed token, so anyone could claim DKP_ADMIN
            Assert.Null(UserFor(TestTokens.Create("attacker", new[] { "DKP_ADMIN" }, pSigningKey: TestTokens.OtherKey)));
        }

        [Fact]
        public void Expired_token_is_rejected()
        {
            Assert.Null(UserFor(TestTokens.Create("raider", pExpires: DateTime.UtcNow.AddMinutes(-10))));
        }

        [Fact]
        public void Token_for_another_app_client_is_rejected()
        {
            Assert.Null(UserFor(TestTokens.Create("raider", pAudience: "some-other-app")));
        }

        [Fact]
        public void Token_from_another_user_pool_is_rejected()
        {
            Assert.Null(UserFor(TestTokens.Create("raider", pIssuer: CognitoHelper.GetIssuer("us-east-2_SomeoneElse"))));
        }

        [Fact]
        public void Access_tokens_are_not_accepted_in_place_of_ID_tokens()
        {
            Assert.Null(UserFor(TestTokens.Create("raider", pTokenUse: "access")));
        }

        [Fact]
        public void Missing_header_or_unknown_client_gives_no_user()
        {
            Assert.Null(UserFor(null));
            Assert.Null(UserFor(TestTokens.Create("raider"), pClientId: "no-such-guild"));
            Assert.Null(UserFor("not-a-jwt"));
        }

        [Fact]
        public void Issuer_is_built_from_the_pools_region()
        {
            Assert.Equal("https://cognito-idp.eu-west-1.amazonaws.com/eu-west-1_Abc", CognitoHelper.GetIssuer("eu-west-1_Abc"));
        }
    }
}

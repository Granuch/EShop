using System.Security.Claims;
using EShop.Payment.IntegrationTests.Fixtures;
using EShop.Tests.Shared;

namespace EShop.Payment.IntegrationTests;

[Category("Integration")]
public abstract class AuthenticatedIntegrationTestBase : IntegrationTestBase
{
    protected string AccessToken { get; private set; } = string.Empty;

    protected virtual string TestUserRole => "User";
    protected virtual string TestUserId => "test-user-id-1";
    protected virtual string TestUserEmail => "user@test.com";

    [SetUp]
    public override async Task SetUpAsync()
    {
        await base.SetUpAsync();

        AccessToken = GenerateTestJwtToken();
        Client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);
    }

    [TearDown]
    public override Task TearDownAsync()
    {
        Client.DefaultRequestHeaders.Authorization = null;
        return base.TearDownAsync();
    }

    private string GenerateTestJwtToken()
        => TestAccessToken.Create(
            PaymentApiFactory.TokenSettings,
            TestUserId,
            roles: [TestUserRole],
            extraClaims: [new Claim(ClaimTypes.Email, TestUserEmail)]);
}

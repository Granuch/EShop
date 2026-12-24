using System.Security.Claims;
using EShop.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Catalog.IntegrationTests;

/// <summary>
/// Base class for integration tests that require authentication.
/// Generates a test JWT token and sets the bearer header before each test.
/// </summary>
[Category("Integration")]
public abstract class AuthenticatedIntegrationTestBase : IntegrationTestBase
{
    protected string AccessToken { get; private set; } = string.Empty;

    protected virtual string TestUserRole => "Admin";
    protected virtual string TestUserId => Guid.NewGuid().ToString();
    protected virtual string TestUserEmail => "admin@test.com";

    [SetUp]
    public override async Task SetUpAsync()
    {
        await base.SetUpAsync();

        AccessToken = GenerateTestJwtToken();
        Client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);
    }

    [TearDown]
    public override async Task TearDownAsync()
    {
        Client.DefaultRequestHeaders.Authorization = null;
        await base.TearDownAsync();
    }

    private string GenerateTestJwtToken() => CreateToken(TestUserRole);

    /// <summary>
    /// A token for <see cref="TestUserId"/> carrying <paramref name="role"/> (none when <c>null</c>) and any extra claims —
    /// a <c>permission</c> claim with no role is how a test shows a permission policy admits a non-Admin caller.
    /// </summary>
    protected string CreateToken(string? role, params Claim[] extraClaims)
    {
        using var scope = Factory.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var settings = new TestTokenSettings(
            configuration["JwtSettings:SecretKey"] ?? "TestSecretKey12345678901234567890!@#$",
            configuration["JwtSettings:Issuer"] ?? "EShop.Identity",
            configuration["JwtSettings:Audience"] ?? "EShop.Services");

        return TestAccessToken.Create(
            settings,
            TestUserId,
            roles: role is null ? [] : [role],
            extraClaims: [new Claim(ClaimTypes.Email, TestUserEmail), .. extraClaims]);
    }
}

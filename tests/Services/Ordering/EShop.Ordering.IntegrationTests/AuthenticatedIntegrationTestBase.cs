using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Ordering.IntegrationTests;

/// <summary>
/// Base class for integration tests that require authentication.
/// Generates a test JWT token and sets the bearer header before each test.
/// </summary>
[Category("Integration")]
public abstract class AuthenticatedIntegrationTestBase : IntegrationTestBase
{
    protected string AccessToken { get; private set; } = string.Empty;

    protected virtual string TestUserRole => "Admin";
    protected virtual string TestUserId => "test-user-id-1";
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
    /// It says <c>email_verified=true</c>, as Identity issues it to a confirmed account, unless an extra claim sets that
    /// type itself; <see cref="CreateTokenWithoutEmailVerified"/> leaves the claim out.
    /// </summary>
    protected string CreateToken(string? role, params Claim[] extraClaims)
        => CreateToken(role, includeEmailVerified: true, extraClaims);

    /// <summary>A token issued before Identity added <c>email_verified</c>: no such claim at all.</summary>
    protected string CreateTokenWithoutEmailVerified(string? role, params Claim[] extraClaims)
        => CreateToken(role, includeEmailVerified: false, extraClaims);

    private string CreateToken(string? role, bool includeEmailVerified, Claim[] extraClaims)
    {
        using var scope = Factory.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var jwtKey = configuration["JwtSettings:SecretKey"];
        if (string.IsNullOrWhiteSpace(jwtKey))
        {
            jwtKey = Fixtures.OrderingApiFactory.TestJwtSecretKey;
        }

        var issuer = configuration["JwtSettings:Issuer"];
        if (string.IsNullOrWhiteSpace(issuer))
        {
            issuer = Fixtures.OrderingApiFactory.TestJwtIssuer;
        }

        var audience = configuration["JwtSettings:Audience"];
        if (string.IsNullOrWhiteSpace(audience))
        {
            audience = Fixtures.OrderingApiFactory.TestJwtAudience;
        }

        var claims = new List<Claim> { new(ClaimTypes.Email, TestUserEmail) };

        if (includeEmailVerified && extraClaims.All(c => c.Type != EmailVerification.ClaimType))
        {
            claims.Add(new Claim(EmailVerification.ClaimType, "true", ClaimValueTypes.Boolean));
        }

        claims.AddRange(extraClaims);

        return TestAccessToken.Create(
            new TestTokenSettings(jwtKey, issuer, audience),
            TestUserId,
            roles: role is null ? [] : [role],
            extraClaims: claims);
    }
}

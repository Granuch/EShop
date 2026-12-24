using System.Net.Http.Headers;
using System.Security.Claims;
using EShop.Basket.Application.Abstractions;
using EShop.Basket.Infrastructure.Outbox;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

namespace EShop.Basket.IntegrationTests.Fixtures;

/// <summary>
/// The Basket host on a real Redis database of its own (Basket audit S2) — the default, not an opt-in.
/// Catalog is replaced by <see cref="FakeProductCatalog"/>; nothing else is mocked.
///
/// <para>
/// Every setting goes through <c>UseSetting</c> (host configuration). <c>Program.cs</c> reads the JWT settings and
/// the Redis connection string while composing the app, and a <c>ConfigureAppConfiguration</c> source arrives too
/// late; until S2 the JWT values only worked because <c>appsettings.Testing.json</c> held the same ones.
/// </para>
/// </summary>
public class BasketApiFactory : WebApplicationFactory<Program>
{
    public const string JwtSecret = "TestSecretKeyThatIsLongEnoughForHS256Algorithm12345!";
    private const string JwtIssuer = "EShop.Basket.Test";
    private const string JwtAudience = "EShop.Test";

    /// <summary>Allocates the Redis database up front: it must exist before the host is built.</summary>
    public BasketApiFactory()
    {
        RedisConnectionString = RedisTestServer.CreateDatabaseAsync().GetAwaiter().GetResult();
    }

    /// <summary>The connection string of this factory's own Redis database.</summary>
    public string RedisConnectionString { get; }

    /// <summary>The Catalog this host prices from.</summary>
    public FakeProductCatalog Catalog { get; } = new();

    /// <summary>The host's own multiplexer, for asserting on what it stored.</summary>
    public IConnectionMultiplexer Redis => Services.GetRequiredService<IConnectionMultiplexer>();

    /// <summary>
    /// A client carrying a token for <paramref name="userId"/>. <paramref name="emailVerified"/> is the token's
    /// <c>email_verified</c> claim — <c>"true"</c> by default, as Identity issues it to a confirmed account, because
    /// checkout refuses anything else; <c>null</c> leaves the claim out, as in a token issued before it existed.
    /// </summary>
    public HttpClient CreateClientFor(string userId, bool isAdmin = false, string? emailVerified = "true")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(userId, isAdmin, emailVerified: emailVerified));
        return client;
    }

    /// <summary>
    /// A client whose token carries <paramref name="permissions"/> as direct <c>permission</c> claims and no role at all
    /// (Admin panel S14) — the way to show an endpoint asks for a permission rather than for the <c>Admin</c> role.
    /// </summary>
    public HttpClient CreateClientWithPermissions(string userId, params string[] permissions)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(userId, isAdmin: false, permissions));
        return client;
    }

    /// <summary>
    /// A client whose token carries this role name, or none, next to exactly these permissions. A name with no entry in
    /// <c>RolePermissionBundles</c> is how a role made in the admin panel reaches the service.
    /// </summary>
    public HttpClient CreateClientInRole(string userId, string? role, params string[] permissions)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(userId, role is null ? [] : [role], permissions));
        return client;
    }

    public static string CreateToken(
        string userId, bool isAdmin = false, IEnumerable<string>? permissions = null, string? emailVerified = "true")
        => CreateToken(userId, isAdmin ? [RolePermissionBundles.AdminRole] : [], permissions, emailVerified);

    private static string CreateToken(
        string userId, string[] roles, IEnumerable<string>? permissions, string? emailVerified = "true")
    {
        Claim[] extraClaims = emailVerified is null
            ? []
            : [new Claim(EmailVerification.ClaimType, emailVerified, ClaimValueTypes.Boolean)];

        return TestAccessToken.Create(
            new TestTokenSettings(JwtSecret, JwtIssuer, JwtAudience),
            userId,
            roles,
            permissions,
            extraClaims);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.UseSetting("JwtSettings:SecretKey", JwtSecret);
        builder.UseSetting("JwtSettings:Issuer", JwtIssuer);
        builder.UseSetting("JwtSettings:Audience", JwtAudience);
        builder.UseSetting("ConnectionStrings:Redis", RedisConnectionString);
        // Every test client has the same address, so the default 100 requests a minute would be shared by a whole fixture,
        // and a caller matrix would be answered 429 instead of what it is asking about.
        builder.UseSetting("RateLimiting:Global:PermitLimit", int.MaxValue.ToString());

        builder.ConfigureServices(services =>
        {
            // Only registered when RabbitMQ is configured, which Testing never is; removed anyway, so a test can
            // never race a background drain of the outbox it is asserting on.
            foreach (var descriptor in services
                         .Where(d => d.ServiceType == typeof(IHostedService)
                                     && d.ImplementationType == typeof(BasketRedisOutboxProcessorService))
                         .ToList())
            {
                services.Remove(descriptor);
            }

            services.AddSingleton<IProductCatalogReader>(Catalog);
        });
    }
}

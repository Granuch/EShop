using System.Net;
using EShop.Basket.Infrastructure.Outbox;
using EShop.Basket.IntegrationTests.Fixtures;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.BuildingBlocks.Messaging.Events;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using EShop.Tests.Shared;

namespace EShop.Basket.IntegrationTests.Security;

/// <summary>
/// Admin panel S14. Who may use Basket's admin family, <c>/api/v1/basket/admin/**</c>. A suite that only signs in as an
/// admin cannot tell a permission policy from <c>RequireAuthorization()</c>, and a customer beside them cannot show which
/// permission it is: one holds everything, the other nothing. So every endpoint is also asked by a caller who holds exactly
/// the permission it names, and by one who holds every permission <b>except</b> it.
///
/// <para>
/// <see cref="ProtectedRoutes"/> is the single list everything here uses: the behavioural tests send each route, and
/// <see cref="EveryAdminEndpoint_IsListedHere_WithItsPermission"/> checks it against the endpoints the app registered.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class BasketAdminAuthorizationTests
{
    private const string Replay = "POST /api/v1/basket/admin/outbox/dead-letters/replay";

    /// <summary>
    /// Every endpoint under the admin prefix, with the one permission it asks for. A route added there without a line here
    /// fails the structural test, so one cannot ship on the owner-or-read policy, or on none.
    /// </summary>
    private static readonly Dictionary<string, string> ProtectedRoutes = new(StringComparer.Ordinal)
    {
        ["GET /api/v1/basket/admin/carts"] = EShopPermissions.BasketsRead,
        ["GET /api/v1/basket/admin/abandoned"] = EShopPermissions.BasketsRead,
        ["GET /api/v1/basket/admin/outbox/dead-letters/details"] = EShopPermissions.SystemManage,
        ["GET /api/v1/basket/admin/outbox/dead-letters"] = EShopPermissions.SystemManage,
        [Replay] = EShopPermissions.SystemManage
    };

    private static IEnumerable<string> Routes => ProtectedRoutes.Keys;

    private BasketApiFactory _factory = null!;

    [OneTimeSetUp]
    public void StartHost() => _factory = new BasketApiFactory();

    [OneTimeTearDown]
    public void StopHost() => _factory.Dispose();

    /// <summary>One dead letter, so that a replay which ran would show.</summary>
    [SetUp]
    public async Task OneDeadLetter()
    {
        var database = _factory.Redis.GetDatabase();
        await database.KeyDeleteAsync([BasketOutboxKeys.DeadLetter, BasketOutboxKeys.Pending]);
        await database.ListLeftPushAsync(BasketOutboxKeys.DeadLetter, RedisOutboxMessage.Serialize(
            new BasketCheckedOutEvent
            {
                EventId = Guid.NewGuid(),
                UserId = "user-1",
                ShippingAddress = "1 Main St/Apt 2, Springfield, IL 62701, US",
                TotalPrice = 10m
            },
            correlationId: null));
    }

    [TestCaseSource(nameof(Routes))]
    public async Task Anonymous_IsUnauthorized(string route)
    {
        using var anonymous = _factory.CreateClient();

        await AssertRefusedAsync(anonymous, route, HttpStatusCode.Unauthorized);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task ACustomer_IsForbidden(string route)
    {
        using var customer = _factory.CreateClientFor("user-1");

        await AssertRefusedAsync(customer, route, HttpStatusCode.Forbidden);
    }

    /// <summary>For the outbox this caller holds <c>baskets.read</c>, and for the carts <c>system.manage</c>.</summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithEveryOtherPermission_IsForbidden(string route)
    {
        using var client = _factory.CreateClientWithPermissions(
            "ops-3", [.. EShopPermissions.All.Where(p => p != ProtectedRoutes[route])]);

        await AssertRefusedAsync(client, route, HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// The caller a role check refuses: no <c>Admin</c>, only the permission. The role name has no bundle in the code, which
    /// is how a role made in the admin panel reaches a service.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithOnlyTheNamedPermission_IsServed(string route)
    {
        using var client = _factory.CreateClientInRole("ops-2", "NightOperator", ProtectedRoutes[route]);

        await AssertServedAsync(client, route);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAdmin_IsServed(string route)
    {
        using var admin = _factory.CreateClientFor("ops-1", isAdmin: true);

        await AssertServedAsync(admin, route);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route)
    {
        var parts = route.Split(' ', 2);
        using var request = new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]);
        return await client.SendAsync(request);
    }

    private Task<long> DeadLettersAsync() => _factory.Redis.GetDatabase().ListLengthAsync(BasketOutboxKeys.DeadLetter);

    /// <summary>The status code alone would pass if the replay ran and only the response reported a refusal.</summary>
    private async Task AssertRefusedAsync(HttpClient client, string route, HttpStatusCode expected)
    {
        using var response = await SendAsync(client, route);

        response.StatusCode.Should().Be(expected, $"{route} needs {ProtectedRoutes[route]}");
        (await DeadLettersAsync()).Should().Be(1, "a refused request must replay nothing");
    }

    private async Task AssertServedAsync(HttpClient client, string route)
    {
        using var response = await SendAsync(client, route);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await DeadLettersAsync()).Should().Be(route == Replay ? 0 : 1, "the replay, and nothing else, empties the list");
    }

    [Test]
    public void EveryAdminEndpoint_IsListedHere_WithItsPermission()
    {
        var actual = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/basket/admin", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => (Route: $"{method} {e.RoutePattern.RawText!.TrimEnd('/')}", e.Metadata)))
            .ToDictionary(x => x.Route, x => x.Metadata, StringComparer.Ordinal);

        actual.Keys.Should().BeEquivalentTo(ProtectedRoutes.Keys,
            "an endpoint under /api/v1/basket/admin was added or removed — list it above with the permission it must ask for");

        foreach (var (route, permission) in ProtectedRoutes)
        {
            // The whole list, not "contains": policies add up, so a second one would refuse a caller the first admits.
            actual[route].GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy)
                .Should().Equal([permission], $"{route} must carry exactly this policy");
            actual[route].GetMetadata<IAllowAnonymous>().Should().BeNull($"{route} must not be anonymous");
        }
    }

    /// <summary>
    /// frontend-contracts R6 (F-08, F-45). Every admin-only endpoint here must be refused at the gateway too: either it
    /// is not proxied at all, or the YARP route it lands on carries <c>AdminArea</c>. This reads the gateway's shipped
    /// <c>appsettings.json</c>, so a new admin endpoint on a path the gateway proxies under a storefront route fails
    /// here until the gateway gains a route for it. The unrouted list is what the gateway serves itself or fans out to
    /// directly, never through a YARP route.
    /// </summary>
    [Test]
    public void EveryAdminEndpoint_IsBehindTheGatewaysAdminGate()
    {
        var report = GatewayAdminGate.Check(_factory.Services);

        Assert.That(report.Violations, Is.Empty);
        Assert.That(report.AdminEndpoints.Except(report.Routed), Is.Empty,
            "an admin endpoint the gateway does not proxy, other than these, means a route stopped matching its path");
    }
}

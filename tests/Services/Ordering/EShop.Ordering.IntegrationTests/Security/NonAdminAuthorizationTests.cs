using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Ordering.API.Infrastructure.Security;
using EShop.Ordering.Domain.Entities;
using EShop.Ordering.Infrastructure.Data;
using EShop.Ordering.IntegrationTests.Helpers;
using EShop.Ordering.IntegrationTests.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EShop.Tests.Shared;

namespace EShop.Ordering.IntegrationTests.Security;

/// <summary>
/// Who may call which Ordering endpoint. The fixture's own caller is a signed-in customer (Ordering audit H1/M12); the
/// tests that need another caller sign one in for themselves.
///
/// <para>
/// Every other authenticated fixture runs as <c>Admin</c>, who passes the owner policies without the ownership check
/// ever running. That is how the owner handler could be registered as a Singleton holding a scoped repository without a
/// single test noticing.
/// </para>
///
/// <para>
/// A customer and an administrator still cannot tell <c>orders.read</c> from <c>orders.write</c>: one holds neither, the
/// other both. That takes a caller who holds exactly the named permission and no known role, and one who holds every
/// permission <b>except</b> it. On a route that changes an order the second one holds <c>orders.read</c>.
/// </para>
///
/// <para>
/// <see cref="ProtectedRoutes"/> is the single list everything here uses: the behavioural tests send each route, and the
/// structural test checks the list against the endpoints the app actually registered, so an endpoint cannot ship without
/// a line here saying who may call it.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Security")]
public class NonAdminAuthorizationTests : AuthenticatedIntegrationTestBase
{
    private const string OtherUserId = "someone-else";
    private const string CreateRoute = "POST /api/v1/orders";

    protected override string TestUserRole => "Customer";
    protected override string TestUserId => "customer-1";
    protected override string TestUserEmail => "customer@test.com";

    /// <param name="Policy">The one policy the endpoint carries.</param>
    /// <param name="Permission">What a caller who does not own the order needs.</param>
    private sealed record Access(string Policy, string Permission)
    {
        /// <summary>Whether owning the order is enough. A route that names its permission directly has no way in for the owner.</summary>
        public bool AdmitsOwner => Policy != Permission;
    }

    private static readonly Access StaffRead = new(EShopPermissions.OrdersRead, EShopPermissions.OrdersRead);
    private static readonly Access StaffWrite = new(EShopPermissions.OrdersWrite, EShopPermissions.OrdersWrite);
    private static readonly Access OwnerOrRead = new(OrderingPolicies.OrderOwnerOrRead, EShopPermissions.OrdersRead);
    private static readonly Access OwnerOrWrite = new(OrderingPolicies.OrderOwnerOrWrite, EShopPermissions.OrdersWrite);
    private static readonly Access SameUserOrRead = new(OrderingPolicies.SameUserOrRead, EShopPermissions.OrdersRead);

    /// <summary>
    /// Every route under <c>/api/</c> but <see cref="CreateRoute"/>, which any signed-in caller may send and which decides
    /// from the body whose order it is; that one has its own tests below.
    /// </summary>
    private static readonly Dictionary<string, Access> ProtectedRoutes = new(StringComparer.Ordinal)
    {
        ["GET /api/v1/orders"] = StaffRead,
        ["GET /api/v1/orders/stats"] = StaffRead,
        ["GET /api/v1/orders/{id:guid}"] = OwnerOrRead,
        ["GET /api/v1/users/{userId}/orders"] = SameUserOrRead,
        ["POST /api/v1/orders/{id:guid}/items"] = OwnerOrWrite,
        ["PUT /api/v1/orders/{id:guid}/items/{itemId:guid}"] = OwnerOrWrite,
        ["DELETE /api/v1/orders/{id:guid}/items/{itemId:guid}"] = OwnerOrWrite,
        ["PUT /api/v1/orders/{id:guid}/shipping-address"] = OwnerOrWrite,
        ["POST /api/v1/orders/{id:guid}/cancel"] = OwnerOrWrite,
        ["POST /api/v1/orders/{id:guid}/ship"] = StaffWrite,
        ["POST /api/v1/orders/{id:guid}/deliver"] = StaffWrite,
        // Admin panel S9. No way in for the owner, unlike their neighbours under the same {id}: a note is written ABOUT
        // the customer and every history row names the operator who acted, so neither may be readable by the owner.
        ["POST /api/v1/orders/{id:guid}/notes"] = StaffWrite,
        ["GET /api/v1/orders/{id:guid}/notes"] = StaffRead,
        ["GET /api/v1/orders/{id:guid}/history"] = StaffRead,
        // Admin panel S15: this service's slice of the audit trail; the gateway serves the merged view.
        ["GET /api/v1/admin/audit"] = new(EShopPermissions.AuditRead, EShopPermissions.AuditRead),
        // Admin panel S19: Ordering's slice of the read-only settings; the gateway serves the composed view.
        ["GET /api/v1/admin/settings"] = new(EShopPermissions.SystemManage, EShopPermissions.SystemManage),
    };

    private static IEnumerable<string> Routes => ProtectedRoutes.Keys;
    private static IEnumerable<string> OwnerRoutes => Routes.Where(r => ProtectedRoutes[r].AdmitsOwner);
    private static IEnumerable<string> StaffOnlyRoutes => Routes.Where(r => !ProtectedRoutes[r].AdmitsOwner);
    private static IEnumerable<string> OwnerWriteRoutes => OwnerRoutes.Where(r => !r.StartsWith("GET ", StringComparison.Ordinal));

    [TestCaseSource(nameof(Routes))]
    public async Task AnAnonymousCaller_IsUnauthorized(string route)
    {
        using var anonymous = Factory.CreateClient();

        await AssertRefusedAsync(anonymous, route, await CreateTargetAsync(route, OtherUserId), HttpStatusCode.Unauthorized);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task ACustomer_IsForbidden_OnAnotherUsersOrder(string route)
        => await AssertRefusedAsync(Client, route, await CreateTargetAsync(route, OtherUserId), HttpStatusCode.Forbidden);

    /// <summary>The owner keeps every right over their own order, holding no permission at all.</summary>
    [TestCaseSource(nameof(OwnerRoutes))]
    public async Task TheOwner_IsServed(string route)
        => await AssertServedAsync(Client, route, await CreateTargetAsync(route, TestUserId));

    /// <summary>
    /// Owning the order is not enough on a staff route. The sharpest cases are the notes and the history: every other
    /// sub-resource of the caller's own order is theirs to use.
    /// </summary>
    [TestCaseSource(nameof(StaffOnlyRoutes))]
    public async Task TheOwner_IsForbidden_OnAStaffRoute(string route)
        => await AssertRefusedAsync(Client, route, await CreateTargetAsync(route, TestUserId), HttpStatusCode.Forbidden);

    /// <summary>
    /// Everything but the one permission the route needs, on an order that is not the caller's. For a change this caller
    /// holds <c>orders.read</c>, and for a read it holds <c>orders.write</c>.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithEveryOtherPermission_IsForbidden(string route)
    {
        using var client = SignIn(role: null, AllExcept(ProtectedRoutes[route].Permission));

        await AssertRefusedAsync(client, route, await CreateTargetAsync(route, OtherUserId), HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// The caller the role check refused: no <c>Admin</c>, only the permission, on an order that is not theirs. The role
    /// name has no bundle in the code, which is how a role made in the admin panel reaches a service.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithOnlyTheNamedPermission_IsServed(string route)
    {
        using var client = SignIn("RegionalOrderClerk", ProtectedRoutes[route].Permission);

        await AssertServedAsync(client, route, await CreateTargetAsync(route, OtherUserId));
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAdministrator_IsServed(string route)
    {
        using var client = SignIn(RolePermissionBundles.AdminRole);

        await AssertServedAsync(client, route, await CreateTargetAsync(route, OtherUserId));
    }

    /// <summary>A permission adds to ownership and never replaces it: staff who may only read orders still run their own.</summary>
    [TestCaseSource(nameof(OwnerWriteRoutes))]
    public async Task AReader_StillChangesTheirOwnOrder(string route)
    {
        using var client = SignIn(role: null, EShopPermissions.OrdersRead);

        await AssertServedAsync(client, route, await CreateTargetAsync(route, TestUserId));
    }

    /// <summary>
    /// An order that does not exist looks to a customer like someone else's. A reader learns the truth, and only from the
    /// read: a change is refused before anything is looked up on their behalf.
    /// </summary>
    [Test]
    public async Task AnUnknownOrder_IsA404OnlyToAHolderOfTheRoutesPermission()
    {
        var order = $"/api/v1/orders/{Guid.NewGuid()}";
        var cancellation = new CancelOrderRequest { Reason = "no such order" };
        using var reader = SignIn(role: null, EShopPermissions.OrdersRead);
        using var writer = SignIn(role: null, EShopPermissions.OrdersWrite);

        (await Client.GetAsync(order)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reader.GetAsync(order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await reader.PostAsJsonAsync($"{order}/cancel", cancellation)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await writer.PostAsJsonAsync($"{order}/cancel", cancellation)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Several owner checks at once. The handler used to hold one root-scoped DbContext for every
    /// request; this is not what proves the fix (a race is not deterministic — the factory's scope
    /// validation is), but it pins that concurrent owners are all served.
    /// </summary>
    [Test]
    public async Task ConcurrentOwnerChecks_AreAllServed()
    {
        var order = await CreateTargetAsync("GET /api/v1/orders/{id:guid}", TestUserId);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Client.GetAsync($"/api/v1/orders/{order.Id}")));

        responses.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task CreatingAnOrder_NeedsASignedInCaller()
    {
        using var anonymous = Factory.CreateClient();

        (await anonymous.PostAsJsonAsync("/api/v1/orders", OrderFor(OtherUserId)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task ACustomer_CannotCreateAnOrderForSomeoneElse()
        => await AssertCannotCreateForSomeoneElseAsync(Client);

    /// <summary>Every permission but <c>orders.write</c>, so <c>orders.read</c> is among them.</summary>
    [Test]
    public async Task ACallerWithoutOrdersWrite_CannotCreateAnOrderForSomeoneElse()
    {
        using var client = SignIn(role: null, AllExcept(EShopPermissions.OrdersWrite));

        await AssertCannotCreateForSomeoneElseAsync(client);
    }

    /// <summary>To this endpoint a reader is a customer: no <c>userId</c> means their own order, not an error.</summary>
    [Test]
    public async Task AReader_CreatesAnOrderForThemselves()
    {
        using var client = SignIn(role: null, EShopPermissions.OrdersRead);

        using var response = await client.PostAsJsonAsync("/api/v1/orders", OrderFor(userId: ""));

        (await CreatedOrderOwnerAsync(response)).Should().Be(TestUserId);
    }

    [TestCase("RegionalOrderClerk", EShopPermissions.OrdersWrite)]
    [TestCase(RolePermissionBundles.AdminRole)]
    public async Task AWriter_CreatesAnOrderForSomeoneElse(string role, params string[] permissions)
    {
        using var client = SignIn(role, permissions);

        using var response = await client.PostAsJsonAsync("/api/v1/orders", OrderFor(OtherUserId));

        (await CreatedOrderOwnerAsync(response)).Should().Be(OtherUserId);
    }

    /// <summary>A writer has to say whose order it is, as an administrator always had to.</summary>
    [Test]
    public async Task AWriter_WhoNamesNoUser_IsAskedForOne()
    {
        using var client = SignIn(role: null, EShopPermissions.OrdersWrite);

        using var response = await client.PostAsJsonAsync("/api/v1/orders", OrderFor(userId: ""));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>())!.ErrorCode
            .Should().Be("Validation.UserIdRequired");
    }

    [Test]
    public void EveryEndpoint_IsListedHere_WithItsPolicy()
    {
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => m != "HEAD")
                .Select(m => (Route: $"{m} {e.RoutePattern.RawText!.TrimEnd('/')}", e.Metadata)))
            .ToList();

        endpoints.Select(e => e.Route).Should().BeEquivalentTo(ProtectedRoutes.Keys.Append(CreateRoute),
            "an endpoint added or removed must be listed in ProtectedRoutes with who may call it");

        foreach (var (route, metadata) in endpoints)
        {
            // The whole list, not "contains": policies add up, so a second one would refuse a caller the first admits.
            // A null policy is the bare RequireAuthorization(): any signed-in caller.
            var policies = metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy);
            var expected = route == CreateRoute ? null : ProtectedRoutes[route].Policy;

            policies.Should().Equal([expected], $"{route} must carry exactly this policy");
            metadata.GetMetadata<IAllowAnonymous>().Should().BeNull($"{route} must not be anonymous");
        }
    }

    /// <summary>
    /// frontend-contracts R6 (F-08, F-45). Every admin-only endpoint here must be refused at the gateway too: either it
    /// is not proxied at all, or the YARP route it lands on carries <c>AdminArea</c>. This reads the gateway's shipped
    /// <c>appsettings.json</c>, so a new admin endpoint on a path the gateway proxies under a storefront route fails
    /// here until the gateway gains a route for it. Before R6 every Ordering admin endpoint landed on
    /// <c>orders-route</c>, which only asks for a token. The unrouted list is what the gateway serves itself or fans
    /// out to directly, never through a YARP route.
    /// </summary>
    [Test]
    public void EveryAdminEndpoint_IsBehindTheGatewaysAdminGate()
    {
        var report = GatewayAdminGate.Check(Factory.Services);

        Assert.That(report.Violations, Is.Empty);
        Assert.That(
            report.AdminEndpoints.Except(report.Routed),
            Is.EquivalentTo(new[] { "GET /api/v1/admin/audit", "GET /api/v1/admin/settings" }),
            "an admin endpoint the gateway does not proxy, other than these, means a route stopped matching its path");
    }
    private static string[] AllExcept(string permission) => [.. EShopPermissions.All.Where(p => p != permission)];

    /// <summary>A client for <see cref="TestUserId"/> with this role and these permissions, so it owns what the fixture's customer owns.</summary>
    private HttpClient SignIn(string? role, params string[] permissions)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateToken(role, [.. permissions.Select(p => new Claim(EShopPermissions.ClaimType, p))]));
        return client;
    }

    /// <summary>
    /// An order in the state the route applies to, so that a caller who is let in gets a success. If a policy were
    /// dropped, the refused request would then really change the order rather than fail on its state.
    /// </summary>
    private async Task<Order> CreateTargetAsync(string route, string ownerId)
    {
        using var scope = Factory.Services.CreateScope();
        return route switch
        {
            "POST /api/v1/orders/{id:guid}/ship" => await OrderingDataHelper.CreatePaidOrderAsync(scope.ServiceProvider, ownerId),
            "POST /api/v1/orders/{id:guid}/deliver" => await OrderingDataHelper.CreateShippedOrderAsync(scope.ServiceProvider, ownerId),
            // Two lines: the last one cannot be removed.
            _ => await OrderingDataHelper.CreateOrderAsync(scope.ServiceProvider, ownerId, itemCount: 2)
        };
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, string route, Order target)
    {
        var method = route[..route.IndexOf(' ')];
        var path = route[(method.Length + 1)..]
            .Replace("{id:guid}", target.Id.ToString())
            .Replace("{itemId:guid}", target.Items.First().Id.ToString())
            .Replace("{userId}", target.UserId);

        object? body = route switch
        {
            "POST /api/v1/orders/{id:guid}/items" => new AddOrderItemRequest
            {
                OrderId = target.Id,
                ProductId = Factory.Catalog.Add("Added Item", 1m),
                Quantity = 1
            },
            "PUT /api/v1/orders/{id:guid}/items/{itemId:guid}" => new UpdateOrderItemQuantityRequest { Quantity = 3 },
            "PUT /api/v1/orders/{id:guid}/shipping-address" => new UpdateShippingAddressRequest
            {
                Street = "9 Somewhere Else",
                City = "Shelbyville",
                State = "IL",
                ZipCode = "62565",
                Country = "US"
            },
            "POST /api/v1/orders/{id:guid}/cancel" => new CancelOrderRequest { Reason = "changed my mind" },
            "POST /api/v1/orders/{id:guid}/notes" => new AddOrderNoteRequest { Body = "called the customer" },
            _ => null
        };

        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType())
        };
        return await client.SendAsync(request);
    }

    /// <summary>The status code alone would pass if the change ran and only the response reported a refusal.</summary>
    private async Task AssertRefusedAsync(HttpClient client, string route, Order target, HttpStatusCode expected)
    {
        var before = await StoredStateAsync(target.Id);

        using var response = await SendAsync(client, route, target);

        response.StatusCode.Should().Be(expected,
            $"{route} needs {ProtectedRoutes[route].Policy}; body: {await response.Content.ReadAsStringAsync()}");
        (await StoredStateAsync(target.Id)).Should().Be(before, $"a refused {route} must change nothing");
    }

    private async Task AssertServedAsync(HttpClient client, string route, Order target)
    {
        var before = await StoredStateAsync(target.Id);

        using var response = await SendAsync(client, route, target);

        response.IsSuccessStatusCode.Should().BeTrue(
            $"{route} answered {(int)response.StatusCode}; body: {await response.Content.ReadAsStringAsync()}");
        if (!route.StartsWith("GET ", StringComparison.Ordinal))
        {
            (await StoredStateAsync(target.Id)).Should().NotBe(before, $"{route} must have changed the order");
        }
    }

    /// <summary>Everything a route here can change about an order.</summary>
    private async Task<(OrderStatus Status, decimal Total, int Items, string Street, int Notes)> StoredStateAsync(Guid orderId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var order = await db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == orderId);

        return (order.Status, order.TotalPrice, order.Items.Count, order.ShippingAddress.Street,
            await db.OrderNotes.AsNoTracking().CountAsync(n => n.OrderId == orderId));
    }

    private CreateOrderRequest OrderFor(string userId) => new()
    {
        UserId = userId,
        Street = "1 Impersonation St",
        City = "Nowhere",
        State = "CA",
        ZipCode = "90210",
        Country = "US",
        Items = [new() { ProductId = Factory.Catalog.Add("Widget", 10m), Quantity = 1 }]
    };

    private async Task AssertCannotCreateForSomeoneElseAsync(HttpClient client)
    {
        var before = await OrderCountAsync();

        using var response = await client.PostAsJsonAsync("/api/v1/orders", OrderFor(OtherUserId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>())!.ErrorCode.Should().Be("Forbidden");
        (await OrderCountAsync()).Should().Be(before);
    }

    private async Task<int> OrderCountAsync()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.CountAsync();
    }

    private async Task<string> CreatedOrderOwnerAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = (await response.Content.ReadFromJsonAsync<CreatedResponse>())!;

        using var scope = Factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<OrderingDbContext>()
            .Orders.AsNoTracking().SingleAsync(o => o.Id == created.Id)).UserId;
    }
}

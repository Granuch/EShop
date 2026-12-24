using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EShop.Basket.API.Infrastructure.Security;
using EShop.Basket.Infrastructure.Outbox;
using EShop.Basket.IntegrationTests.Fixtures;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Basket.IntegrationTests.Security;

/// <summary>
/// Who may use a basket (Basket audit S10: D10, L9, and the audit's note that the "allowed" tests asserted too little).
/// The owner may do everything; a holder of <c>baskets.read</c> may read any basket and change none but their own; the id
/// must match exactly. Before S10 an admin passed for every route, checkout included — an order for another user at an
/// address the admin chose — an id differing only in case passed too, and the allowed cases asserted only "not 401 or
/// 403", which a 500 satisfies.
///
/// <para>
/// An administrator cannot show which permission a route asks for, because they hold all of them. So the read is also
/// asked by a caller who holds only <c>baskets.read</c>, and by one who holds everything <b>except</b> it.
/// <see cref="Staff"/> then sends every change as each kind of staff there can be: no permission may open one.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class BasketAuthorizationTests
{
    /// <summary>Every kind of staff: a role name (or none), and the permissions the token carries directly.</summary>
    private static readonly Dictionary<string, (string? Role, string[] Permissions)> Staff = new(StringComparer.Ordinal)
    {
        ["an administrator"] = (RolePermissionBundles.AdminRole, []),
        ["a holder of every permission"] = (null, [.. EShopPermissions.All]),
        ["a holder of baskets.read alone"] = (null, [EShopPermissions.BasketsRead]),
        // A role with no bundle in the code, as one made in the admin panel would be.
        ["a role with baskets.read"] = ("RegionalSupport", [EShopPermissions.BasketsRead]),
        ["a holder of everything but baskets.read"] =
            (null, [.. EShopPermissions.All.Where(p => p != EShopPermissions.BasketsRead)])
    };

    private static readonly string[] Writes = ["add", "update", "remove", "clear", "checkout"];

    private static IEnumerable<string> StaffWhoMayRead => Staff.Keys.Where(s => s != "a holder of everything but baskets.read");

    private static IEnumerable<TestCaseData> EveryWriteByEveryStaff
        => from staff in Staff.Keys from write in Writes select new TestCaseData(staff, write);

    private BasketApiFactory _factory = null!;

    [OneTimeSetUp]
    public void StartHost() => _factory = new BasketApiFactory();

    [OneTimeTearDown]
    public void StopHost() => _factory.Dispose();

    private HttpClient SignIn(string staff, string? userId = null)
        => _factory.CreateClientInRole(userId ?? NewUser(), Staff[staff].Role, Staff[staff].Permissions);

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private async Task<(string UserId, Guid ProductId)> BasketWithAnItemAsync(string? userId = null)
    {
        userId ??= NewUser();
        var product = _factory.Catalog.Add("Mug", 10m);
        using var owner = _factory.CreateClientFor(userId);
        var response = await owner.PostAsJsonAsync($"/api/v1/basket/{userId}/items", new { productId = product, quantity = 1 });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        return (userId, product);
    }

    private async Task<JsonElement> ReadAsOwnerAsync(string userId)
    {
        using var owner = _factory.CreateClientFor(userId);
        return await owner.GetFromJsonAsync<JsonElement>($"/api/v1/basket/{userId}");
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string write, string userId, Guid productId) => write switch
    {
        "add" => client.PostAsJsonAsync($"/api/v1/basket/{userId}/items", new { productId, quantity = 1 }),
        "update" => client.PutAsJsonAsync($"/api/v1/basket/{userId}/items/{productId}", new { quantity = 5 }),
        "remove" => client.DeleteAsync($"/api/v1/basket/{userId}/items/{productId}"),
        "clear" => client.DeleteAsync($"/api/v1/basket/{userId}"),
        "checkout" => client.PostAsJsonAsync($"/api/v1/basket/{userId}/checkout", new
        {
            shippingAddress = new { street = "1 Main St", city = "Springfield", state = "IL", zipCode = "62701", country = "US" },
            paymentMethod = "Card"
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(write), write, null)
    };

    /// <summary>A refusal must leave the basket as it was and queue nothing: the queued event is the order.</summary>
    private async Task AssertWriteIsRefusedAsync(HttpClient client, string write, HttpStatusCode expected)
    {
        var (userId, product) = await BasketWithAnItemAsync();
        var before = (await ReadAsOwnerAsync(userId)).GetRawText();
        var queued = await QueuedCheckoutsAsync();

        using var response = await SendAsync(client, write, userId, product);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        (await ReadAsOwnerAsync(userId)).GetRawText().Should().Be(before, "the refused request must leave the basket as it was");
        (await QueuedCheckoutsAsync()).Should().Be(queued, "a refused checkout must place no order");
    }

    private Task<long> QueuedCheckoutsAsync() => _factory.Redis.GetDatabase().ListLengthAsync(BasketOutboxKeys.Pending);

    [Test]
    public async Task WithoutAToken_ReadingIsUnauthorized()
    {
        var (userId, _) = await BasketWithAnItemAsync();
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.GetAsync($"/api/v1/basket/{userId}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [TestCaseSource(nameof(Writes))]
    public async Task WithoutAToken_ChangingIsUnauthorized(string write)
    {
        using var anonymous = _factory.CreateClient();

        await AssertWriteIsRefusedAsync(anonymous, write, HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task AnotherUser_CannotReadTheBasket()
    {
        var (userId, _) = await BasketWithAnItemAsync();
        using var other = _factory.CreateClientFor(NewUser());

        var response = await other.GetAsync($"/api/v1/basket/{userId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestCaseSource(nameof(Writes))]
    public async Task AnotherUser_CannotChangeTheBasket(string write)
    {
        using var other = _factory.CreateClientFor(NewUser());

        await AssertWriteIsRefusedAsync(other, write, HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task TheOwner_ReadsTheirBasket()
    {
        var (userId, product) = await BasketWithAnItemAsync();

        var basket = await ReadAsOwnerAsync(userId);

        basket.GetProperty("items")[0].GetProperty("productId").GetGuid().Should().Be(product);
    }

    /// <summary>The refusals above prove something only if the same requests succeed for the owner.</summary>
    [TestCaseSource(nameof(Writes))]
    public async Task TheOwner_ChangesTheirBasket(string write)
    {
        var (userId, product) = await BasketWithAnItemAsync();
        var before = (await ReadAsOwnerAsync(userId)).GetRawText();
        using var owner = _factory.CreateClientFor(userId);

        using var response = await SendAsync(owner, write, userId, product);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        (await ReadAsOwnerAsync(userId)).GetRawText().Should().NotBe(before);
    }

    /// <summary>D10: staff may still look at any basket, for support, and it takes <c>baskets.read</c> and no role.</summary>
    [TestCaseSource(nameof(StaffWhoMayRead))]
    public async Task AHolderOfBasketsRead_ReadsAnotherUsersBasket(string staff)
    {
        var (userId, product) = await BasketWithAnItemAsync();
        using var client = SignIn(staff);

        var response = await client.GetAsync($"/api/v1/basket/{userId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var basket = await response.Content.ReadFromJsonAsync<JsonElement>();
        basket.GetProperty("items")[0].GetProperty("productId").GetGuid().Should().Be(product);
    }

    [Test]
    public async Task ACallerWithEveryOtherPermission_CannotReadAnotherUsersBasket()
    {
        var (userId, _) = await BasketWithAnItemAsync();
        using var client = SignIn("a holder of everything but baskets.read");

        var response = await client.GetAsync($"/api/v1/basket/{userId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>D10: no staff member changes someone else's basket, and above all none checks it out.</summary>
    [TestCaseSource(nameof(EveryWriteByEveryStaff))]
    public async Task Staff_CannotChangeAnotherUsersBasket(string staff, string write)
    {
        using var client = SignIn(staff);

        await AssertWriteIsRefusedAsync(client, write, HttpStatusCode.Forbidden);
    }

    /// <summary>Staff are customers too: a permission takes nothing away from their own basket.</summary>
    [TestCaseSource(nameof(EveryWriteByEveryStaff))]
    public async Task Staff_StillOwnTheirOwnBasket(string staff, string write)
    {
        var staffId = NewUser();
        var (_, product) = await BasketWithAnItemAsync(staffId);
        using var client = SignIn(staff, staffId);

        using var response = await SendAsync(client, write, staffId, product);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// L9: the basket's keys are case-sensitive, so an id differing only in case is another basket. It used to pass the
    /// case-insensitive check and read and write a second, separate basket for the same user.
    /// </summary>
    [Test]
    public async Task AnIdDifferingOnlyInCase_IsSomeoneElse()
    {
        var (userId, product) = await BasketWithAnItemAsync();
        using var owner = _factory.CreateClientFor(userId);
        var otherCasing = userId.ToUpperInvariant();

        (await owner.GetAsync($"/api/v1/basket/{otherCasing}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(owner, "add", otherCasing, product)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// Structural half, as Catalog's and Ordering's <c>NonAdminAuthorizationTests</c> do: every route under
    /// <c>/api/v1/basket/{userId}</c> carries this policy and no other, so a new one cannot ship with a looser one or none.
    /// </summary>
    [Test]
    public void EveryBasketRoute_RequiresTheOwnerOrReadPolicy()
    {
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/basket/{userId}", StringComparison.Ordinal) == true)
            .ToList();

        routes.Should().HaveCount(6);
        foreach (var route in routes)
        {
            route.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy)
                .Should().Equal([OwnerOrReadPermissionRequirement.PolicyName], $"{route.DisplayName} must carry exactly this policy");
            route.Metadata.GetMetadata<IAllowAnonymous>().Should().BeNull($"{route.DisplayName} must not be anonymous");
        }
    }
}

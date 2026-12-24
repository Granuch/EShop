using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Catalog.Infrastructure.Data;
using EShop.Catalog.IntegrationTests.Helpers;
using EShop.Catalog.IntegrationTests.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EShop.Tests.Shared;

namespace EShop.Catalog.IntegrationTests.Security;

/// <summary>
/// Who may call which Catalog endpoint. The fixture's own caller is a signed-in customer (M13, Catalog audit Stage 9);
/// the tests that need another caller sign one in for themselves.
///
/// <para>
/// Until this fixture existed nothing in the suite could fail on authorization: every authenticated test ran as
/// <c>Admin</c> and <see cref="SecurityTests"/> covers only anonymous → 401. Downgrading every policy to
/// <c>RequireAuthorization()</c>, so that any valid token will do, left the whole suite green, because an admin passes
/// both and an anonymous caller fails both.
/// </para>
///
/// <para>
/// A customer alone still cannot tell a permission from the <c>Admin</c> role, nor <c>catalog.read</c> from
/// <c>catalog.write</c>: it holds none of them. That takes a caller who holds exactly the named permission and no role,
/// and one who holds every permission <b>except</b> it.
/// </para>
///
/// <para>
/// <see cref="ProtectedRoutes"/> is the single list everything here uses: the behavioural tests send each route, and the
/// structural tests check the list against the endpoints the app actually registered, so an endpoint cannot ship without
/// a line here naming its permission.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Security")]
public class NonAdminAuthorizationTests : AuthenticatedIntegrationTestBase
{
    protected override string TestUserRole => "Customer";
    protected override string TestUserEmail => "customer@test.com";

    /// <summary>
    /// Every route under <c>/api/</c> that is not public, in <c>"METHOD pattern"</c> form as registered, with the one
    /// permission it requires.
    /// </summary>
    private static readonly Dictionary<string, string> ProtectedRoutes = new(StringComparer.Ordinal)
    {
        ["POST /api/v1/products"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}"] = EShopPermissions.CatalogWrite,
        ["DELETE /api/v1/products/{id:guid}"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/{id:guid}/restore"] = EShopPermissions.CatalogWrite,
        ["PATCH /api/v1/products/{id:guid}/stock"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/{id:guid}/publish"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/{id:guid}/unpublish"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/discount"] = EShopPermissions.CatalogWrite,
        ["DELETE /api/v1/products/{id:guid}/discount"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/{id:guid}/images"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/images/reorder"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/images/{imageId:guid}"] = EShopPermissions.CatalogWrite,
        ["DELETE /api/v1/products/{id:guid}/images/{imageId:guid}"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/images/{imageId:guid}/main"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/{id:guid}/attributes"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/attributes"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/products/{id:guid}/attributes/{attributeId:guid}"] = EShopPermissions.CatalogWrite,
        ["DELETE /api/v1/products/{id:guid}/attributes/{attributeId:guid}"] = EShopPermissions.CatalogWrite,
        // Admin panel S16.
        ["POST /api/v1/products/bulk/publish"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/bulk/unpublish"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/bulk/delete"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/bulk/category"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/bulk/price"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/products/import"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/categories"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/categories/{id:guid}"] = EShopPermissions.CatalogWrite,
        ["DELETE /api/v1/categories/{id:guid}"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/categories/reorder"] = EShopPermissions.CatalogWrite,
        ["PUT /api/v1/categories/{id:guid}/parent"] = EShopPermissions.CatalogWrite,
        ["POST /api/v1/categories/{id:guid}/restore"] = EShopPermissions.CatalogWrite,
        // Reads of what the public cannot see. Three of them sit under a prefix whose other reads are anonymous.
        ["GET /api/v1/products/deleted"] = EShopPermissions.CatalogRead,
        ["GET /api/v1/products/export"] = EShopPermissions.CatalogRead,
        ["GET /api/v1/categories/{id:guid}/stats"] = EShopPermissions.CatalogRead,
        ["GET /api/v1/admin/catalog/low-stock"] = EShopPermissions.CatalogRead,
        // Admin panel S19. The cache lever is an operation on the platform rather than a catalog edit.
        ["POST /api/v1/admin/cache/invalidate"] = EShopPermissions.SystemManage,
        ["GET /api/v1/admin/audit"] = EShopPermissions.AuditRead,
    };

    /// <summary>The deliberately anonymous reads. What they show does depend on the caller: see <c>DraftVisibilityByPermissionTests</c>.</summary>
    private static readonly string[] PublicReads =
    [
        "GET /api/v1/products",
        "GET /api/v1/products/newest",
        "GET /api/v1/products/{id:guid}",
        "GET /api/v1/categories",
        "GET /api/v1/categories/{id:guid}",
        "GET /api/v1/categories/{id:guid}/products",
    ];

    private static IEnumerable<string> Routes => ProtectedRoutes.Keys;

    private Guid _categoryId;
    private Guid _productId;

    /// <summary>
    /// Real targets rather than random ids, so that if a route's policy were dropped the request
    /// would genuinely succeed instead of failing on a missing row — the failure then reads as the
    /// security hole it is, not as a 404.
    /// </summary>
    [OneTimeSetUp]
    public async Task SeedTargetsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        _categoryId = await CatalogDataHelper.CreateCategoryAsync(
            scope.ServiceProvider, "Forbidden Target", $"forbidden-{Guid.NewGuid():N}");
        _productId = await CatalogDataHelper.CreateProductAsync(
            scope.ServiceProvider, "Forbidden Target", CatalogDataHelper.GenerateUniqueSku("FORB"), 42m, 5, _categoryId);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAnonymousCaller_IsUnauthorized(string route)
    {
        using var anonymous = Factory.CreateClient();

        using var response = await SendAsync(anonymous, route, _productId, _categoryId);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"{route} must not be anonymous");
    }

    [TestCaseSource(nameof(Routes))]
    public async Task ASignedInCustomer_IsForbidden(string route)
    {
        using var response = await SendAsync(Client, route, _productId, _categoryId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            $"{route} must require {ProtectedRoutes[route]}, not merely a signed-in caller; "
            + $"body: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// Everything but the one permission the route names. For a write this caller holds <c>catalog.read</c>, and for a
    /// read it holds <c>catalog.write</c>, so a route that asks for the wrong one of the two admits it.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithEveryOtherPermission_IsForbidden(string route)
    {
        using var client = SignIn(role: null, [.. EShopPermissions.All.Where(p => p != ProtectedRoutes[route])]);

        using var response = await SendAsync(client, route, _productId, _categoryId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{route} must require {ProtectedRoutes[route]}");
    }

    /// <summary>
    /// The caller the role check refused: no <c>Admin</c>, only the permission. The role name has no bundle in the code,
    /// which is how a role made in the admin panel reaches a service.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithOnlyTheNamedPermission_IsAdmitted(string route)
    {
        using var client = SignIn("RegionalCatalogClerk", ProtectedRoutes[route]);

        await AssertAdmittedAsync(client, route);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAdministrator_IsAdmitted(string route)
    {
        using var client = SignIn(RolePermissionBundles.AdminRole);

        await AssertAdmittedAsync(client, route);
    }

    /// <summary>
    /// Sends the route at a product and category of its own, so that one route's delete is not the next one's 404. The
    /// handler may still refuse the request (a random image id is a 404), but it has to be the handler that does.
    /// </summary>
    private async Task AssertAdmittedAsync(HttpClient client, string route)
    {
        using var scope = Factory.Services.CreateScope();
        var category = await CatalogDataHelper.CreateCategoryAsync(
            scope.ServiceProvider, "Admitted Target", $"admitted-{Guid.NewGuid():N}");
        var product = await CatalogDataHelper.CreateProductAsync(
            scope.ServiceProvider, "Admitted Target", CatalogDataHelper.GenerateUniqueSku("ADMIT"), 42m, 5, category);

        using var response = await SendAsync(client, route, product, category);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, $"{route} refused the caller; body: {body}");
        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, $"{route} refused the caller; body: {body}");
        ((int)response.StatusCode).Should().BeLessThan(500, $"{route} must be handled; body: {body}");
    }

    private HttpClient SignIn(string? role, params string[] permissions)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateToken(role, [.. permissions.Select(p => new Claim(EShopPermissions.ClaimType, p))]));
        return client;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route, Guid productId, Guid categoryId)
    {
        var method = route[..route.IndexOf(' ')];
        var target = route.Contains("/categories") ? categoryId : productId;
        var path = route[(method.Length + 1)..]
            .Replace("{id:guid}", target.ToString())
            .Replace("{imageId:guid}", Guid.NewGuid().ToString())
            .Replace("{attributeId:guid}", Guid.NewGuid().ToString());

        var body = BodyFor(route, productId, categoryId);
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType())
        };

        return await client.SendAsync(request);
    }

    /// <summary>
    /// frontend-contracts R5. Reads as well as writes: a list of writes alone could not see an admin-only GET, and
    /// S16 added one under a prefix whose other reads are public.
    /// </summary>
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

        endpoints.Select(e => e.Route).Should().BeEquivalentTo(ProtectedRoutes.Keys.Concat(PublicReads),
            "an endpoint added or removed must be listed in ProtectedRoutes with its permission, or in PublicReads");

        foreach (var (route, metadata) in endpoints)
        {
            // The whole list, not "contains": policies add up, so a second one would refuse a caller the first admits.
            var policies = metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy);

            if (ProtectedRoutes.TryGetValue(route, out var permission))
            {
                policies.Should().Equal([permission], $"{route} must carry exactly this policy");

                // A policy with AllowAnonymous beside it guards nothing, and on a group-mapped endpoint the policy
                // comes from the group, so an .AllowAnonymous() on the one endpoint would leave the check above green.
                metadata.GetMetadata<IAllowAnonymous>().Should().BeNull($"{route} must not be anonymous");
            }
            else
            {
                policies.Should().BeEmpty($"{route} is a public read");
            }
        }
    }

    /// <summary>
    /// The status code alone would pass if the write ran and the response merely reported an error,
    /// so assert the stored state too.
    /// </summary>
    [Test]
    public async Task AForbiddenWrite_ChangesNothing()
    {
        using var scope = Factory.Services.CreateScope();
        var id = await CatalogDataHelper.CreateProductAsync(
            scope.ServiceProvider, "Untouchable", CatalogDataHelper.GenerateUniqueSku("UNTCH"), 42m, 5, _categoryId);

        (await Client.PutAsJsonAsync($"/api/v1/products/{id}",
                new UpdateProductRequest { ProductId = id, Price = 1m, StockQuantity = 0 }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Client.DeleteAsync($"/api/v1/products/{id}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var stored = await db.Products.AsNoTracking().IgnoreQueryFilters().SingleAsync(p => p.Id == id);
        stored.Price.Should().Be(42m);
        stored.StockQuantity.Should().Be(5);
        stored.IsDeleted.Should().BeFalse();
    }

    /// <summary>
    /// D1. Draft visibility is decided by permission, not by being signed in. The anonymous half is pinned by
    /// <c>ProductVisibilityTests</c>; this is the half that distinguishes staff from "any token".
    /// </summary>
    [Test]
    public async Task ASignedInNonAdmin_CannotSeeDrafts()
    {
        using var scope = Factory.Services.CreateScope();
        var sku = CatalogDataHelper.GenerateUniqueSku("DRAFT");
        var id = await CatalogDataHelper.CreateProductAsync(
            scope.ServiceProvider, "Draft For Customers", sku, 42m, 5, _categoryId, publish: false);

        (await Client.GetAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var list = await Client.GetFromJsonAsync<PagedResponse<ProductResponse>>(
            $"/api/v1/products?PageNumber=1&PageSize=100&IncludeUnpublished=true&SearchTerm={sku}");
        list!.Items.Should().NotContain(p => p.Id == id);
    }

    private static object? BodyFor(string route, Guid productId, Guid categoryId) => route switch
    {
        "POST /api/v1/products" => new CreateProductRequest
        {
            Name = "Forbidden Create",
            Sku = CatalogDataHelper.GenerateUniqueSku("FORBC"),
            Price = 10m,
            StockQuantity = 1,
            CategoryId = categoryId
        },
        "PUT /api/v1/products/{id:guid}" => new UpdateProductRequest { ProductId = productId, Price = 99m, StockQuantity = 1 },
        "PUT /api/v1/products/{id:guid}/discount" => new SetProductDiscountRequest { DiscountPrice = 1m },
        "POST /api/v1/products/{id:guid}/images" => new AddProductImageRequest { Url = "https://cdn.example.com/forbidden.jpg" },
        "POST /api/v1/products/{id:guid}/attributes" => new AddProductAttributeRequest { Name = "Color", Value = "Red" },
        "PUT /api/v1/products/{id:guid}/images/{imageId:guid}" => new UpdateProductImageRequest { Url = "https://cdn.example.com/forbidden-edit.jpg" },
        "PUT /api/v1/products/{id:guid}/images/reorder" => new ReorderProductImagesRequest { ImageIds = [Guid.NewGuid()] },
        "PUT /api/v1/products/{id:guid}/attributes" => new ReplaceProductAttributesRequest
        {
            Attributes = [new ReplaceProductAttributeItem { Name = "Color", Value = "Forbidden" }]
        },
        "PUT /api/v1/products/{id:guid}/attributes/{attributeId:guid}" => new UpdateProductAttributeRequest { Name = "Color", Value = "Forbidden" },
        "PATCH /api/v1/products/{id:guid}/stock" => new AdjustProductStockRequest { Delta = 100 },
        "PUT /api/v1/categories/reorder" => new ReorderCategoriesRequest { CategoryIds = [categoryId] },
        "POST /api/v1/products/bulk/publish" or "POST /api/v1/products/bulk/unpublish" or "POST /api/v1/products/bulk/delete"
            => new BulkProductIdsRequest { ProductIds = [productId] },
        "POST /api/v1/products/bulk/category" => new BulkChangeCategoryRequest { ProductIds = [productId], CategoryId = categoryId },
        "POST /api/v1/products/bulk/price" => new BulkPriceRequest { Items = [new BulkPriceItem { ProductId = productId, Price = 1m }] },
        "POST /api/v1/products/import" => new ImportProductsRequest
        {
            Products = [new ImportProductRowRequest { Name = "Forbidden Import", Sku = CatalogDataHelper.GenerateUniqueSku("FORBI"), Price = 1m, CategoryId = categoryId }]
        },
        "PUT /api/v1/categories/{id:guid}/parent" => new MoveCategoryRequest { NewParentCategoryId = null },
        "POST /api/v1/categories" => new CreateCategoryRequest { Name = "Forbidden Category" },
        "PUT /api/v1/categories/{id:guid}" => new UpdateCategoryRequest { Id = categoryId, Name = "Renamed" },
        _ => null
    };

    /// <summary>
    /// frontend-contracts R6 (F-08, F-45). Every admin-only endpoint here must be refused at the gateway too: either it
    /// is not proxied at all, or the YARP route it lands on carries <c>AdminArea</c>. This reads the gateway's shipped
    /// <c>appsettings.json</c>, so a new admin endpoint on a path the gateway proxies under a storefront route fails
    /// here until the gateway gains a route for it. Catalog's <c>/categories/{id}/stats</c> was the one that slipped
    /// (F-44). The unrouted list is what the gateway serves itself or fans out to directly, never through a YARP route.
    /// </summary>
    [Test]
    public void EveryAdminEndpoint_IsBehindTheGatewaysAdminGate()
    {
        var report = GatewayAdminGate.Check(Factory.Services);

        Assert.That(report.Violations, Is.Empty);
        Assert.That(
            report.AdminEndpoints.Except(report.Routed),
            Is.EquivalentTo(new[] { "GET /api/v1/admin/audit" }),
            "an admin endpoint the gateway does not proxy, other than these, means a route stopped matching its path");
    }
}

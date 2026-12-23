using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Catalog.Domain.Entities;
using EShop.Catalog.Infrastructure.Data;
using EShop.Catalog.IntegrationTests.Helpers;
using EShop.Catalog.IntegrationTests.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Catalog.IntegrationTests.Security;

/// <summary>
/// The five anonymous reads whose answer depends on the caller: a holder of <c>catalog.read</c> also gets drafts and
/// deactivated categories.
///
/// <para>
/// The answer is cached, and the caller is part of the cache key. So there are two ways to show a draft to the public:
/// deciding wrongly who may see it, and serving a staff answer out of the cache to someone else. The second appears only
/// when both callers ask for the same thing in a row, which is what the tests here do, starting from an empty cache.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Security")]
public class DraftVisibilityByPermissionTests : AuthenticatedIntegrationTestBase
{
    /// <summary>The reads, each named for what it returns.</summary>
    public enum Read
    {
        ProductList,
        NewestProducts,
        ProductDetail,
        ProductsOfCategory,
        CategoryTree
    }

    public enum Staff
    {
        PermissionWithoutRole,
        AdminRole
    }

    /// <summary>A draft product, in a category of its own, and a deactivated category.</summary>
    private sealed record Hidden(Guid ProductId, string Sku, Guid CategoryId, Guid InactiveCategoryId);

    [Test]
    public async Task AStaffAnswer_IsNeverServedToAnyoneElse([Values] Read read, [Values] Staff staff)
    {
        var hidden = await SeedHiddenAsync();
        using var staffClient = SignIn(staff);

        (await SeesAsync(staffClient, read, hidden)).Should().BeTrue("catalog.read shows drafts and deactivated categories");

        foreach (var (name, client) in Outsiders())
        {
            using (client)
            {
                (await SeesAsync(client, read, hidden)).Should().BeFalse($"{name} asked right after a staff member");
                (await SeesAsync(client, read, hidden, askForHidden: true)).Should().BeFalse(
                    $"{name} must not be able to ask for hidden data in the query string");
            }
        }

        // Both answers came through the cache: with the rows gone from the database, staff still get the old answer.
        // Without this the test would also pass on a host that caches nothing.
        await DeleteRowsAsync(hidden);
        (await SeesAsync(staffClient, read, hidden)).Should().BeTrue("the staff answer is cached under its own key");
    }

    /// <summary>
    /// The mirror direction. A shared key would answer staff with the public view, and the product would be invisible to
    /// the person who just created it.
    /// </summary>
    [Test]
    public async Task APublicAnswer_IsNeverServedToStaff([Values] Read read, [Values] Staff staff)
    {
        var hidden = await SeedHiddenAsync();

        foreach (var (name, client) in Outsiders())
        {
            using (client)
            {
                (await SeesAsync(client, read, hidden)).Should().BeFalse($"{name} holds no catalog.read");
            }
        }

        using var staffClient = SignIn(staff);
        (await SeesAsync(staffClient, read, hidden)).Should().BeTrue("the public answer must not hide it from staff");
    }

    /// <summary>
    /// The whole job of a catalog operator whose role exists only as claims in the token, from a new draft to the recycle
    /// bin and back, with the public view checked at every step.
    /// </summary>
    [Test]
    public async Task ACatalogOperatorWithoutTheAdminRole_CanRunAProductsWholeLife()
    {
        using var scope = Factory.Services.CreateScope();
        var category = await CatalogDataHelper.CreateCategoryAsync(
            scope.ServiceProvider, "Operator Category", $"operator-{Guid.NewGuid():N}");
        using var operatorClient = SignIn("CatalogClerk", EShopPermissions.CatalogRead, EShopPermissions.CatalogWrite);
        using var shopper = Factory.CreateClient();
        var sku = CatalogDataHelper.GenerateUniqueSku("OPER");

        using var created = await operatorClient.PostAsJsonAsync("/api/v1/products", new CreateProductRequest
        {
            Name = "Operator Product",
            Sku = sku,
            Price = 15m,
            StockQuantity = 3,
            CategoryId = category
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<CreatedResponse>())!.Id;
        var detail = $"/api/v1/products/{id}";

        (await StatusAsync(operatorClient, detail)).Should().Be(HttpStatusCode.OK, "the draft is visible to its author");
        (await StatusAsync(shopper, detail)).Should().Be(HttpStatusCode.NotFound);

        (await PostAsync(operatorClient, $"{detail}/publish")).Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(shopper, detail)).Should().Be(HttpStatusCode.OK);

        (await PostAsync(operatorClient, $"{detail}/unpublish")).Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(shopper, detail)).Should().Be(HttpStatusCode.NotFound, "the published answer was cached and must go");

        (await operatorClient.GetStringAsync($"/api/v1/products/export?SearchTerm={sku}")).Should().Contain(sku);

        using (var deleted = await operatorClient.DeleteAsync(detail))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await operatorClient.GetStringAsync($"/api/v1/products/deleted?SearchTerm={sku}")).Should().Contain(id.ToString());

        (await PostAsync(operatorClient, $"{detail}/restore")).Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(operatorClient, detail)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(shopper, detail)).Should().Be(HttpStatusCode.NotFound, "a restored product comes back as a draft");
    }

    /// <summary>Everyone who must get the public view, the holder of every permission but <c>catalog.read</c> included.</summary>
    private IEnumerable<(string Name, HttpClient Client)> Outsiders()
    {
        yield return ("an anonymous caller", Factory.CreateClient());
        yield return ("a customer", SignIn("Customer"));
        yield return ("a holder of every permission but catalog.read",
            SignIn("Writer", [.. EShopPermissions.All.Where(p => p != EShopPermissions.CatalogRead)]));
    }

    private HttpClient SignIn(Staff staff)
        => staff == Staff.AdminRole
            ? SignIn(RolePermissionBundles.AdminRole)
            : SignIn(role: null, EShopPermissions.CatalogRead);

    private HttpClient SignIn(string? role, params string[] permissions)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateToken(role, [.. permissions.Select(p => new Claim(EShopPermissions.ClaimType, p))]));
        return client;
    }

    private static async Task<bool> SeesAsync(HttpClient client, Read read, Hidden hidden, bool askForHidden = false)
    {
        var flag = askForHidden ? "&IncludeUnpublished=true&IncludeInactive=true" : "";
        var path = read switch
        {
            Read.ProductList => $"/api/v1/products?PageNumber=1&PageSize=100&SearchTerm={hidden.Sku}{flag}",
            Read.NewestProducts => $"/api/v1/products/newest?PageSize=100{flag}",
            Read.ProductDetail => $"/api/v1/products/{hidden.ProductId}?x=1{flag}",
            Read.ProductsOfCategory => $"/api/v1/categories/{hidden.CategoryId}/products?pageSize=100{flag}",
            Read.CategoryTree => $"/api/v1/categories?x=1{flag}",
            _ => throw new ArgumentOutOfRangeException(nameof(read), read, null)
        };

        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        if (read == Read.ProductDetail && response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{path} is a public read; body: {body}");
        return body.Contains((read == Read.CategoryTree ? hidden.InactiveCategoryId : hidden.ProductId).ToString());
    }

    /// <summary>
    /// Creates the hidden rows and then evicts both cache families through the API, because two of the reads
    /// (<c>/products/newest</c> and <c>/categories</c>) have one key for every test in this fixture.
    /// </summary>
    private async Task<Hidden> SeedHiddenAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var category = await CatalogDataHelper.CreateCategoryAsync(
            scope.ServiceProvider, "Draft Category", $"draft-{Guid.NewGuid():N}");
        var inactive = await CatalogDataHelper.CreateCategoryAsync(
            scope.ServiceProvider, "Deactivated Category", $"inactive-{Guid.NewGuid():N}");
        var sku = CatalogDataHelper.GenerateUniqueSku("HIDDEN");
        var product = await CatalogDataHelper.CreateProductAsync(
            scope.ServiceProvider, "Hidden Product", sku, 42m, 5, category, publish: false);

        // The fixture's own client is an administrator.
        using (var deleted = await Client.DeleteAsync($"/api/v1/categories/{inactive}"))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await PostAsync(Client, "/api/v1/admin/cache/invalidate")).Should().Be(HttpStatusCode.OK);

        return new Hidden(product, sku, category, inactive);
    }

    /// <summary>Behind the API's back, so nothing is evicted.</summary>
    private async Task DeleteRowsAsync(Hidden hidden)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

        (await db.Set<Product>().IgnoreQueryFilters().Where(p => p.Id == hidden.ProductId).ExecuteDeleteAsync())
            .Should().Be(1);
        (await db.Set<Category>().IgnoreQueryFilters().Where(c => c.Id == hidden.InactiveCategoryId).ExecuteDeleteAsync())
            .Should().Be(1);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, null);
        return response.StatusCode;
    }
}

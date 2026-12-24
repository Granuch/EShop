using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.BuildingBlocks.Infrastructure.Export;
using EShop.BuildingBlocks.Infrastructure.Http;
using EShop.Catalog.API.Infrastructure.Export;
using EShop.Catalog.Application.Products.Bulk;
using EShop.Catalog.Application.Products.Commands.BulkChangeProductCategory;
using EShop.Catalog.Application.Products.Commands.BulkDeleteProducts;
using EShop.Catalog.Application.Products.Commands.BulkPublishProducts;
using EShop.Catalog.Application.Products.Commands.BulkUnpublishProducts;
using EShop.Catalog.Application.Products.Commands.BulkUpdateProductPrices;
using EShop.Catalog.Application.Products.Commands.ImportProducts;
using EShop.Catalog.Application.Products.Queries.ExportProducts;
using MediatR;

namespace EShop.Catalog.API.Endpoints;

/// <summary>
/// Bulk actions, import and export on products (admin panel S16, endpoints #42–48; decision Q5a: synchronous,
/// hard-capped, per-row report).
/// </summary>
/// <remarks>
/// <para>
/// <b>A 200 carries the per-row report whatever the rows' outcomes</b>, even when every row was refused: the request was
/// understood and processed, and the report says what happened to each row. A non-2xx means the request as a whole was
/// refused — over the cap, malformed, a missing target category — and then <b>nothing</b> was changed.
/// </para>
/// <para>
/// <b>Two limits, both deliberate (risk A8).</b> The size of one request is capped by
/// <see cref="BulkProductLimits.MaxItemsPerRequest"/> and <see cref="ExportProductsQuery.MaxRows"/>; how often a caller
/// may send one is the <see cref="RateLimitPolicy"/> policy, partitioned per client like <c>search</c>. Without the second
/// a script could still run a thousand-product rewrite in a loop under the global limiter's 100 a minute.
/// </para>
/// <para>
/// <b>Two groups, because they need different permissions.</b> The bulk actions and the import change products and ask for
/// <c>catalog.write</c>; the export only reads them, drafts included, and asks for <c>catalog.read</c>. Policies on a group
/// and on its endpoint add up, so one group with an exception would have demanded both.
/// </para>
/// </remarks>
public static class ProductBulkEndpoints
{
    /// <summary>The named rate-limit policy every endpoint here carries. Registered in <c>Program.cs</c>.</summary>
    public const string RateLimitPolicy = "bulk";

    public static IEndpointRouteBuilder MapProductBulkEndpoints(this IEndpointRouteBuilder app)
    {
        // The permission and the rate limit are on the groups, so an endpoint added here cannot forget either.
        var writes = MapBulkGroup(app, EShopPermissions.CatalogWrite);
        var reads = MapBulkGroup(app, EShopPermissions.CatalogRead);

        writes.MapPost("/bulk/publish", (BulkPublishProductsCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("BulkPublishProducts")
            .Produces<BulkProductReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        writes.MapPost("/bulk/unpublish", (BulkUnpublishProductsCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("BulkUnpublishProducts")
            .Produces<BulkProductReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // POST, not DELETE with a body: a DELETE body has no defined meaning in HTTP, and proxies may drop it.
        writes.MapPost("/bulk/delete", (BulkDeleteProductsCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("BulkDeleteProducts")
            .Produces<BulkProductReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        writes.MapPost("/bulk/category", (BulkChangeProductCategoryCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("BulkChangeProductCategory")
            .Produces<BulkProductReport>(StatusCodes.Status200OK)
            // Category.NotFound is a 400, not a 404: the route exists, and it is the body that names a missing category.
            .ProducesProblem(StatusCodes.Status400BadRequest);

        writes.MapPost("/bulk/price", (BulkUpdateProductPricesCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("BulkUpdateProductPrices")
            .Produces<BulkProductReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        writes.MapPost("/import", (ImportProductsCommand command, IMediator mediator) => SendAsync(command, mediator))
            .WithName("ImportProducts")
            .Produces<ProductImportReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            // A SKU taken by a concurrent create between the check and the save reaches IX_Products_Sku; the whole import
            // rolls back and AddProductSkuConflict answers 409.
            .ProducesProblem(StatusCodes.Status409Conflict);

        // GET under a prefix whose reads are otherwise anonymous at the gateway: catalog-products-export-route carries
        // the AdminArea policy there, at an Order that beats catalog-products-read-route.
        reads.MapGet("/export", async ([AsParameters] ExportProductsQuery query, IMediator mediator) =>
        {
            var result = await mediator.Send(query);

            return result.Match(
                products => Results.File(
                    SafeCsv.Encode(ProductCsvWriter.Write(products)),
                    "text/csv",
                    $"products-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv"),
                error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
        })
        .WithName("ExportProducts")
        .Produces<string>(StatusCodes.Status200OK, "text/csv")
        .ProducesProblem(StatusCodes.Status400BadRequest);

        return app;
    }

    private static RouteGroupBuilder MapBulkGroup(IEndpointRouteBuilder app, string permission)
        => app.MapGroup("/api/v1/products")
            .WithTags("Products — Bulk")
            .RequireAuthorization(permission)
            .RequireRateLimiting(RateLimitPolicy);

    private static async Task<IResult> SendAsync<TReport>(IRequest<Result<TReport>> command, IMediator mediator)
    {
        var result = await mediator.Send(command);

        // Every whole-request refusal is a 400: validation (over the cap, an empty or repeated id) or a missing target
        // category, which the body names.
        return result.Match(
            report => Results.Ok(report),
            error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
    }
}

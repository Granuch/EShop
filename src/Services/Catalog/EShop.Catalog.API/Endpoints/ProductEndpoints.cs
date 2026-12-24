using MediatR;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.BuildingBlocks.Infrastructure.Http;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Pagination;
using EShop.Catalog.Application.Products.Commands.AddProductAttribute;
using EShop.Catalog.Application.Products.Commands.AddProductImage;
using EShop.Catalog.Application.Products.Commands.AdjustProductStock;
using EShop.Catalog.Application.Products.Commands.RestoreProduct;
using EShop.Catalog.Application.Products.Queries.GetDeletedProducts;
using EShop.Catalog.Application.Products.Commands.ClearProductDiscount;
using EShop.Catalog.Application.Products.Commands.CreateProduct;
using EShop.Catalog.Application.Products.Commands.PublishProduct;
using EShop.Catalog.Application.Products.Commands.SetProductDiscount;
using EShop.Catalog.Application.Products.Commands.UnpublishProduct;
using EShop.Catalog.Application.Products.Commands.DeleteProduct;
using EShop.Catalog.Application.Products.Commands.RemoveProductAttribute;
using EShop.Catalog.Application.Products.Commands.RemoveProductImage;
using EShop.Catalog.Application.Products.Commands.ReorderProductImages;
using EShop.Catalog.Application.Products.Commands.ReplaceProductAttributes;
using EShop.Catalog.Application.Products.Commands.SetMainProductImage;
using EShop.Catalog.Application.Products.Commands.UpdateProduct;
using EShop.Catalog.Application.Products.Commands.UpdateProductAttribute;
using EShop.Catalog.Application.Products.Commands.UpdateProductImage;
using EShop.Catalog.Application.Products.Queries.GetNewestProducts;
using EShop.Catalog.Application.Products.Queries.GetProducts;
using EShop.Catalog.Application.Products.Queries.GetProductsById;
using Microsoft.AspNetCore.RateLimiting;

namespace EShop.Catalog.API.Endpoints;

/// <summary>
/// Product endpoints using Minimal API.
/// Caching is handled by CachingBehavior in the MediatR pipeline via ICacheableQuery.
/// Cache invalidation is handled by CacheInvalidationBehavior via ICacheInvalidatingCommand.
/// </summary>
public static class ProductEndpoints
{
    /// <summary>
    /// Maps a failed Result to a problem response. A read or sub-resource endpoint can fail two
    /// ways: the product or image genuinely does not exist (404), or the request was rejected by
    /// ValidationBehavior, which surfaces as a "ValidationError" Result error rather than an
    /// exception (400). Mapping every error to one status gets one of those cases wrong.
    ///
    /// Used by GET /{id}, the image/attribute/publish/discount sub-resource endpoints, and
    /// CategoryEndpoints' GET /{id}/products and reorder (hence internal). POST still hard-codes 400
    /// and DELETE 404; PUT maps only Product.NotFound to 404 since frontend-contracts R5 (F-40) —
    /// see its comment for why it does not use this suffix rule.
    /// </summary>
    internal static IResult ProblemForError(Error error)
        => ProblemResults.For(
            error,
            error.Code.EndsWith(".NotFound", StringComparison.Ordinal)
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status400BadRequest);

    /// <summary>
    /// Restore's status mapping (Admin panel S4). Identical to <see cref="ProblemForError"/> except
    /// that a SKU conflict is a <b>409</b>, not a 400.
    /// </summary>
    /// <remarks>
    /// The distinction is worth the extra method: restoring fails here because of the state of a
    /// <i>different</i> product — some other product took this SKU while this one was deleted — so
    /// nothing about the request was wrong and re-sending it unchanged will succeed once that
    /// conflict is resolved. That is a 409, and it matches what <c>AddProductSkuConflict()</c>
    /// already answers when the same collision is detected by <c>IX_Products_Sku</c> instead of by
    /// the handler's pre-check, so the two paths agree on both status and errorCode.
    /// <c>Product.NotDeleted</c> stays a 400: that one really is a request about the wrong product.
    /// </remarks>
    private static IResult RestoreProblem(Error error)
        => ProblemResults.For(
            error,
            error.Code switch
            {
                "Product.SkuConflict" => StatusCodes.Status409Conflict,
                var code when code.EndsWith(".NotFound", StringComparison.Ordinal) => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest
            });

    /// <summary>
    /// D1 / H5a. Whether this caller may see unpublished (Draft) products: holders of
    /// <see cref="EShopPermissions.CatalogRead"/> only.
    ///
    /// <para>
    /// This is the single place the decision is made, and it is made from the authenticated
    /// principal rather than from anything the client can send. The read endpoints are anonymous,
    /// so an unauthenticated request simply yields false. It is the same check the
    /// <c>catalog.read</c> policy performs on the recycle bin and the export. Holding only
    /// <c>catalog.write</c> does not pass it: a write permission never grants the read one.
    /// </para>
    /// </summary>
    private static bool CanSeeUnpublished(HttpContext http) => http.User.HasPermission(EShopPermissions.CatalogRead);

    public static void MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/products")
            .WithTags("Products");

        // GET /api/v1/products (with pagination, filtering, search)
        group.MapGet("/", async ([AsParameters] GetProductsQuery query, HttpContext http, IMediator mediator) =>
        {
            // D1 / H5a. The visibility flag is set HERE, from the caller's permissions, and overwrites
            // whatever was bound. GetProductsQuery is an [AsParameters] record, so every public
            // property is a query-string parameter — without this line `?IncludeUnpublished=true`
            // would hand any anonymous caller the unpublished catalog.
            var result = await mediator.Send(query with { IncludeUnpublished = CanSeeUnpublished(http) });

            return result.Match(
                value => Results.Ok(value),
                error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
        })
        .WithName("GetProducts")
        .RequireRateLimiting("search")
        .Produces<PagedResult<ProductDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // GET /api/v1/products/newest (keyset pagination, newest first — H4)
        group.MapGet("/newest", async ([AsParameters] GetNewestProductsQuery query, HttpContext http, IMediator mediator) =>
        {
            // D1 / H5a. Same overwrite as GET / above, for the same reason: this is an
            // [AsParameters] record, so IncludeUnpublished is otherwise a client-settable
            // query-string parameter.
            var result = await mediator.Send(query with { IncludeUnpublished = CanSeeUnpublished(http) });

            return result.Match(
                value => Results.Ok(value),
                error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
        })
        .WithName("GetNewestProducts")
        .RequireRateLimiting("search")
        .Produces<CursorPagedResult<ProductDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // GET /api/v1/products/deleted (catalog.read) — the recycle bin
        //
        // Declared before /{id:guid}: a literal segment and a parameter segment both match here,
        // and while ASP.NET's :guid constraint means "deleted" could not bind as an id anyway,
        // keeping the literal first is the habit that stops a later unconstrained parameter route
        // from silently swallowing it.
        group.MapGet("/deleted", async ([AsParameters] GetDeletedProductsQuery query, IMediator mediator) =>
        {
            // No IncludeUnpublished overwrite to do: GetDeletedProductsQuery does not expose one.
            // The handler sets it, because a deleted product is always Discontinued and would
            // otherwise be filtered out of its own list — see the handler's comment.
            var result = await mediator.Send(query);

            return result.Match(
                value => Results.Ok(value),
                error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
        })
        .WithName("GetDeletedProducts")
        .RequireAuthorization(EShopPermissions.CatalogRead)
        .Produces<PagedResult<ProductDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // GET /api/v1/products/{id}
        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator) =>
        {
            var result = await mediator.Send(new GetProductByIdQuery
            {
                ProductId = id,
                IncludeUnpublished = CanSeeUnpublished(http)
            });

            // Discriminates rather than mapping every error to 404: a Guid.Empty id is rejected
            // by ValidationBehavior as a "ValidationError" Result, which owes a 400. Mapping
            // it to 404 reported a malformed request as a missing product.
            return result.Match(
                value => Results.Ok(value),
                ProblemForError);
        })
        .WithName("GetProductById")
        .Produces<ProductDetailsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products (catalog.write)
        group.MapPost("/", async (CreateProductCommand command, IMediator mediator) =>
        {
            var result = await mediator.Send(command);

            return result.Match(
                value => Results.Created($"/api/v1/products/{value}", new CreatedResourceResponse(value)),
                error => ProblemResults.For(error, StatusCodes.Status400BadRequest));
        })
        .WithName("CreateProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces<CreatedResourceResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        // PUT /api/v1/products/{id} (catalog.write)
        group.MapPut("/{id:guid}", async (Guid id, UpdateProductCommand command, IMediator mediator) =>
        {
            if (id != command.ProductId)
                return ProblemResults.For(
                    "Validation.IdMismatch",
                    "Route ID does not match command ID.",
                    StatusCodes.Status400BadRequest);

            var result = await mediator.Send(command);

            // F-40 (frontend-contracts R5): only the route's product being missing is a 404 — it
            // answered 400 Product.NotFound. Everything else stays 400 on purpose, including
            // Category.NotFound, which here means the BODY's categoryId points at nothing (the
            // create endpoint answers 400 for it too), and the pre-checked Product.SkuConflict. So
            // the suffix rule of ProblemForError is deliberately not used.
            return result.Match(
                () => Results.NoContent(),
                error => ProblemResults.For(
                    error,
                    error.Code == "Product.NotFound" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest));
        })
        .WithName("UpdateProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // DELETE /api/v1/products/{id} (catalog.write)
        group.MapDelete("/{id:guid}", async (Guid id, IMediator mediator) =>
        {
            var result = await mediator.Send(new DeleteProductCommand { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                error => ProblemResults.For(error, StatusCodes.Status404NotFound));
        })
        .WithName("DeleteProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products/{id}/restore (catalog.write)
        group.MapPost("/{id:guid}/restore", async (Guid id, IMediator mediator) =>
        {
            var result = await mediator.Send(new RestoreProductCommand { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                RestoreProblem);
        })
        .WithName("RestoreProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // PATCH /api/v1/products/{id}/stock (catalog.write)
        group.MapPatch("/{id:guid}/stock", async (Guid id, AdjustProductStockCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            // Returns the new quantity rather than 204: the whole point of a relative adjustment is
            // that the caller does not know the resulting value, and making it issue a follow-up GET
            // to find out reintroduces the read-modify-write this endpoint exists to avoid.
            return result.Match(
                quantity => Results.Ok(new ProductStockResponse(id, quantity)),
                ProblemForError);
        })
        .WithName("AdjustProductStock")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces<ProductStockResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products/{id}/publish (catalog.write)
        // D1 / H5a. Until this existed, Product.Publish() had no production caller, so every
        // product was permanently Draft — and because nothing filtered on Status, the public
        // catalog served nothing but drafts. Both halves had to land together: an endpoint without
        // the read filter changes nothing visible, and the filter without an endpoint hides the
        // entire catalog.
        group.MapPost("/{id:guid}/publish", async (Guid id, IMediator mediator) =>
        {
            var result = await mediator.Send(new PublishProductCommand { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("PublishProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products/{id}/unpublish (catalog.write)
        group.MapPost("/{id:guid}/unpublish", async (Guid id, IMediator mediator) =>
        {
            var result = await mediator.Send(new UnpublishProductCommand { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("UnpublishProduct")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT /api/v1/products/{id}/discount (catalog.write)
        // H5b / D3. Until this existed, DiscountPrice had no mutator anywhere, so it was
        // permanently null — while still being projected into both DTOs and priced against by
        // Basket (`DiscountPrice ?? Price`), a dead branch in another bounded context.
        //
        // A sub-resource with its own PUT/DELETE rather than a field on UpdateProductCommand: the
        // update command carries Price and StockQuantity as required values, so folding an optional
        // discount in would need "omitted means leave it, null means clear it" — the ambiguity the
        // root guide records as BUG-09. Two verbs make the intent explicit in the request line.
        group.MapPut("/{id:guid}/discount", async (Guid id, SetProductDiscountCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("SetProductDiscount")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // DELETE /api/v1/products/{id}/discount (catalog.write)
        group.MapDelete("/{id:guid}/discount", async (Guid id, IMediator mediator) =>
        {
            var result = await mediator.Send(new ClearProductDiscountCommand { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("ClearProductDiscount")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products/{id}/images (catalog.write)
        group.MapPost("/{id:guid}/images", async (Guid id, AddProductImageCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            // Location is the owning product, deliberately (Catalog audit Stage 10, L25): images and
            // attributes are children of the Product aggregate, reached only through it, and its
            // detail response lists this child under the id in the body. A per-child GET would add a
            // second read path with its own cache key and visibility rule for no new information.
            return result.Match(
                value => Results.Created($"/api/v1/products/{id}", new CreatedResourceResponse(value)),
                ProblemForError);
        })
        .WithName("AddProductImage")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces<CreatedResourceResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT /api/v1/products/{id}/images/reorder (catalog.write)
        //
        // Declared before the {imageId:guid} routes below for readability only — it cannot actually
        // be shadowed by them, because "reorder" does not satisfy the :guid constraint.
        group.MapPut("/{id:guid}/images/reorder", async (Guid id, ReorderProductImagesCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("ReorderProductImages")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT /api/v1/products/{id}/images/{imageId} (catalog.write)
        group.MapPut("/{id:guid}/images/{imageId:guid}", async (Guid id, Guid imageId, UpdateProductImageCommand command, IMediator mediator) =>
        {
            // The route owns both ids, so the body never has to repeat them.
            var result = await mediator.Send(command with { ProductId = id, ImageId = imageId });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("UpdateProductImage")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // DELETE /api/v1/products/{id}/images/{imageId} (catalog.write)
        group.MapDelete("/{id:guid}/images/{imageId:guid}", async (Guid id, Guid imageId, IMediator mediator) =>
        {
            var result = await mediator.Send(new RemoveProductImageCommand
            {
                ProductId = id,
                ImageId = imageId
            });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("RemoveProductImage")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT /api/v1/products/{id}/images/{imageId}/main (catalog.write)
        group.MapPut("/{id:guid}/images/{imageId:guid}/main", async (Guid id, Guid imageId, IMediator mediator) =>
        {
            var result = await mediator.Send(new SetMainProductImageCommand
            {
                ProductId = id,
                ImageId = imageId
            });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("SetMainProductImage")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // POST /api/v1/products/{id}/attributes (catalog.write)
        group.MapPost("/{id:guid}/attributes", async (Guid id, AddProductAttributeCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            // Location is the owning product, deliberately (Catalog audit Stage 10, L25): images and
            // attributes are children of the Product aggregate, reached only through it, and its
            // detail response lists this child under the id in the body. A per-child GET would add a
            // second read path with its own cache key and visibility rule for no new information.
            return result.Match(
                value => Results.Created($"/api/v1/products/{id}", new CreatedResourceResponse(value)),
                ProblemForError);
        })
        .WithName("AddProductAttribute")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces<CreatedResourceResponse>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        // PUT /api/v1/products/{id}/attributes (catalog.write) — replaces the whole set
        group.MapPut("/{id:guid}/attributes", async (Guid id, ReplaceProductAttributesCommand command, IMediator mediator) =>
        {
            // The route owns the product id, so the body never has to repeat it.
            var result = await mediator.Send(command with { ProductId = id });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("ReplaceProductAttributes")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // PUT /api/v1/products/{id}/attributes/{attributeId} (catalog.write)
        group.MapPut("/{id:guid}/attributes/{attributeId:guid}", async (Guid id, Guid attributeId, UpdateProductAttributeCommand command, IMediator mediator) =>
        {
            // The route owns both ids, so the body never has to repeat them.
            var result = await mediator.Send(command with { ProductId = id, AttributeId = attributeId });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("UpdateProductAttribute")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        // A duplicate name this request can see is a 400 from the domain; one that arrives
        // concurrently reaches M1's unique index and becomes Product.AttributeConflict.
        .ProducesProblem(StatusCodes.Status409Conflict);

        // DELETE /api/v1/products/{id}/attributes/{attributeId} (catalog.write)
        group.MapDelete("/{id:guid}/attributes/{attributeId:guid}", async (Guid id, Guid attributeId, IMediator mediator) =>
        {
            var result = await mediator.Send(new RemoveProductAttributeCommand
            {
                ProductId = id,
                AttributeId = attributeId
            });

            return result.Match(
                () => Results.NoContent(),
                ProblemForError);
        })
        .WithName("RemoveProductAttribute")
        .RequireAuthorization(EShopPermissions.CatalogWrite)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }
}

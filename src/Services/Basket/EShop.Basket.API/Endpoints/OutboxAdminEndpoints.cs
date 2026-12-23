using EShop.Basket.Infrastructure.Outbox;
using EShop.BuildingBlocks.Infrastructure.Authorization;

namespace EShop.Basket.API.Endpoints;

/// <summary>
/// Basket audit S7 (H6, D7). A dead-lettered checkout is an order Ordering never received, and until this stage nothing
/// could bring one back. Both ask for <c>system.manage</c>, the permission that names outbox dead-letter replay; the gateway
/// proxies them on <c>basket-admin-route</c>.
/// </summary>
public static class OutboxAdminEndpoints
{
    /// <summary>One request replays at most this many, oldest first; call it again for more.</summary>
    public const int MaxReplayPerRequest = 1000;

    public static void MapBasketOutboxAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/basket/admin/outbox")
            .WithTags("Basket outbox (admin)")
            .RequireAuthorization(EShopPermissions.SystemManage);

        group.MapGet("/dead-letters", async (BasketOutboxDeadLetters deadLetters) =>
            Results.Ok(new { count = await deadLetters.CountAsync() }))
        .WithName("CountOutboxDeadLetters");

        group.MapPost("/dead-letters/replay", async (BasketOutboxDeadLetters deadLetters, ILoggerFactory loggerFactory) =>
        {
            var replayed = await deadLetters.ReplayAsync(MaxReplayPerRequest);

            loggerFactory.CreateLogger(nameof(OutboxAdminEndpoints))
                .LogWarning("Replayed {Replayed} dead-lettered basket outbox messages", replayed);

            return Results.Ok(new { replayed });
        })
        .WithName("ReplayOutboxDeadLetters");
    }
}

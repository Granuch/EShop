using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace EShop.Basket.API.Infrastructure.Security;

/// <summary>
/// Who may use <c>/api/v1/basket/{userId}</c> (Basket audit S10, D10 and L9):
/// <list type="bullet">
/// <item>the basket's owner, for everything: the token's subject must equal the route's <c>userId</c> exactly;</item>
/// <item>a holder of <c>baskets.read</c>, only to read (GET or HEAD) another user's basket.</item>
/// </list>
/// Nothing a caller can hold opens a change to someone else's basket: there is no basket write permission (decision Q7a),
/// and an administrator, who holds every permission, is refused like anyone else. An earlier policy let staff through on
/// every route — checkout included, which placed an order for another user at an address the staff member chose. Deciding
/// by HTTP method keeps any new write endpoint in the group owner-only without anyone having to remember it.
/// </summary>
public sealed class OwnerOrReadPermissionRequirement : IAuthorizationRequirement
{
    public const string PolicyName = "BasketOwnerOrBasketsRead";
}

public sealed class OwnerOrReadPermissionHandler : AuthorizationHandler<OwnerOrReadPermissionRequirement>
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public OwnerOrReadPermissionHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnerOrReadPermissionRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext == null)
        {
            return Task.CompletedTask;
        }

        var routeUserId = httpContext.GetRouteValue("userId")?.ToString();
        var subjectId = context.User.GetSubjectId();

        // Ordinal (L9): the basket's Redis keys are built from this id and are case-sensitive, so an id that differs only
        // in case names another basket. The comparison used to ignore case, so both casings passed and addressed two
        // different baskets for one user.
        if (!string.IsNullOrWhiteSpace(routeUserId)
            && !string.IsNullOrWhiteSpace(subjectId)
            && string.Equals(routeUserId, subjectId, StringComparison.Ordinal))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // D10: baskets.read opens any basket, for support, and changes none. The method is part of the condition, so the
        // permission alone never reaches a write.
        var method = httpContext.Request.Method;
        if ((HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
            && context.User.HasPermission(EShopPermissions.BasketsRead))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

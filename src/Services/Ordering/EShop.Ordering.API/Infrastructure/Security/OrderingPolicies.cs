using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace EShop.Ordering.API.Infrastructure.Security;

/// <summary>
/// The policies of the routes that serve both a customer and staff: the owner always passes, and anyone else needs the
/// permission the policy names. A staff-only route asks for its permission directly.
///
/// <para>
/// Reading and changing are separate policies on purpose. <c>orders.read</c> opens every order and changes none, so a
/// route that changes an order must never carry <see cref="OrderOwnerOrRead"/>.
/// </para>
/// </summary>
public static class OrderingPolicies
{
    /// <summary>The order's owner, or a holder of <c>orders.read</c>.</summary>
    public const string OrderOwnerOrRead = "OrderOwnerOrOrdersRead";

    /// <summary>The order's owner, or a holder of <c>orders.write</c>.</summary>
    public const string OrderOwnerOrWrite = "OrderOwnerOrOrdersWrite";

    /// <summary>The user the route names, or a holder of <c>orders.read</c>.</summary>
    public const string SameUserOrRead = "SameUserOrOrdersRead";

    public static void AddOrderingPolicies(this AuthorizationOptions options)
    {
        options.AddPolicy(OrderOwnerOrRead, policy =>
            policy.Requirements.Add(new OrderOwnerOrPermissionRequirement(EShopPermissions.OrdersRead)));
        options.AddPolicy(OrderOwnerOrWrite, policy =>
            policy.Requirements.Add(new OrderOwnerOrPermissionRequirement(EShopPermissions.OrdersWrite)));
        options.AddPolicy(SameUserOrRead, policy =>
            policy.Requirements.Add(new SameUserOrPermissionRequirement(EShopPermissions.OrdersRead)));
    }
}

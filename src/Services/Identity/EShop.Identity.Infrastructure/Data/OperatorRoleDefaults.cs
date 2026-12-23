using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Security;

namespace EShop.Identity.Infrastructure.Data;

/// <summary>
/// What the operator roles hold when they are created, and nothing after that: their permissions live in the
/// <c>role_claims</c> table. Changing a set here changes only databases that do not have the role yet.
/// </summary>
/// <remarks>
/// Refunds, accounts, roles, the audit trail and the system settings are in none of them; they stay with <c>Admin</c>.
/// </remarks>
public static class OperatorRoleDefaults
{
    public static readonly IReadOnlyList<OperatorRole> All =
    [
        new(BuiltInRoles.CatalogManager,
            "Manages products and categories",
            [EShopPermissions.CatalogRead, EShopPermissions.CatalogWrite]),

        new(BuiltInRoles.OrderManager,
            "Handles orders and sees their payments, customers and notifications",
            [
                EShopPermissions.CatalogRead,
                EShopPermissions.OrdersRead,
                EShopPermissions.OrdersWrite,
                EShopPermissions.PaymentsRead,
                EShopPermissions.UsersRead,
                EShopPermissions.NotificationsRead
            ]),

        new(BuiltInRoles.Support,
            "Looks up orders, payments, customers, carts and notifications, and changes nothing",
            [
                EShopPermissions.CatalogRead,
                EShopPermissions.OrdersRead,
                EShopPermissions.PaymentsRead,
                EShopPermissions.UsersRead,
                EShopPermissions.NotificationsRead,
                EShopPermissions.BasketsRead
            ])
    ];
}

/// <summary>One operator role as it is first created.</summary>
public sealed record OperatorRole(string Name, string Description, IReadOnlyList<string> Permissions);

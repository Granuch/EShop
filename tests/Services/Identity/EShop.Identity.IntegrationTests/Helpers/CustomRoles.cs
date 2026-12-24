using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Helpers;

/// <summary>
/// Roles with permissions of their own, written where the service reads them. Their sets are chosen so that each differs
/// from another in the one permission a rule is about.
/// </summary>
internal static class CustomRoles
{
    public const string AccountDesk = "AccountDesk";
    public const string SecondAccountDesk = "SecondAccountDesk";
    public const string RoleDesk = "RoleDesk";
    public const string FrontDesk = "FrontDesk";
    public const string OrderReader = "OrderReader";
    public const string Kiosk = "Kiosk";
    public const string Everything = "Everything";

    public static readonly IReadOnlyDictionary<string, string[]> Permissions = new Dictionary<string, string[]>
    {
        [AccountDesk] = [EShopPermissions.UsersRead, EShopPermissions.UsersManage],
        [SecondAccountDesk] = [EShopPermissions.UsersManage, EShopPermissions.UsersRead],
        [RoleDesk] = [EShopPermissions.UsersRead, EShopPermissions.RolesManage, EShopPermissions.OrdersRead],
        [FrontDesk] =
        [
            EShopPermissions.UsersRead, EShopPermissions.UsersManage, EShopPermissions.RolesManage, EShopPermissions.OrdersRead
        ],
        [OrderReader] = [EShopPermissions.OrdersRead],
        [Kiosk] = [EShopPermissions.PaymentsRead, EShopPermissions.PaymentsRefund],
        [Everything] = [.. EShopPermissions.All]
    };

    public static Task CreateAsync(IServiceProvider services, string name) => CreateAsync(services, name, Permissions[name]);

    /// <summary>Creates a role that holds <paramref name="permissions"/>, known to the vocabulary or not.</summary>
    public static async Task CreateAsync(IServiceProvider services, string name, params string[] permissions)
    {
        await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var role = new ApplicationRole
        {
            Name = name,
            NormalizedName = scope.ServiceProvider.GetRequiredService<ILookupNormalizer>().NormalizeName(name)
        };

        db.Roles.Add(role);
        db.RoleClaims.AddRange(permissions.Select(permission => new IdentityRoleClaim<string>
        {
            RoleId = role.Id,
            ClaimType = EShopPermissions.ClaimType,
            ClaimValue = permission
        }));
        await db.SaveChangesAsync();
    }
}

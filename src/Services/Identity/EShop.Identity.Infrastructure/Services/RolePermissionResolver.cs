using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Interfaces;

namespace EShop.Identity.Infrastructure.Services;

/// <summary>
/// Reads <see cref="RolePermissionBundles"/>, the table every service authorizes against, so the
/// permissions Identity reports cannot disagree with the permissions a service grants.
/// </summary>
public sealed class RolePermissionResolver : IRolePermissionResolver
{
    public Task<IReadOnlyList<string>> GetPermissionsAsync(
        IEnumerable<string> roles, CancellationToken cancellationToken = default)
    {
        var roleList = roles.ToList();

        // Walking the vocabulary rather than the bundles keeps the order stable and removes
        // duplicates when two roles grant the same permission.
        return Task.FromResult<IReadOnlyList<string>>(EShopPermissions.All
            .Where(permission => roleList.Any(role => RolePermissionBundles.Grants(role, permission)))
            .ToList());
    }

    public Task<IReadOnlyList<string>> GetAdministratorRolesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(RolePermissionBundles.KnownRoles
            .Where(role => EShopPermissions.All.All(permission => RolePermissionBundles.Grants(role, permission)))
            .ToList());
}

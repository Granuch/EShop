using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Domain.Security;
using EShop.Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EShop.Identity.Infrastructure.Services;

/// <summary>
/// See <see cref="IRolePermissionResolver"/>. A stored permission is a row of <c>role_claims</c> with the type
/// <see cref="EShopPermissions.ClaimType"/>. It is read each time and not cached, so an edit is in the next token.
/// </summary>
public sealed class RolePermissionResolver : IRolePermissionResolver
{
    private readonly IdentityDbContext _db;
    private readonly ILookupNormalizer _normalizer;

    public RolePermissionResolver(IdentityDbContext db, ILookupNormalizer normalizer)
    {
        _db = db;
        _normalizer = normalizer;
    }

    public async Task<IReadOnlyList<string>> GetPermissionsAsync(
        IEnumerable<string> roles, CancellationToken cancellationToken = default)
    {
        var names = roles.ToList();
        var stored = await StoredPermissionsAsync(names, cancellationToken);

        // Walking the vocabulary keeps the order stable, lists a permission once whatever grants it, and drops a stored
        // value that is not a permission.
        return EShopPermissions.All
            .Where(permission => stored.Contains(permission) || GrantedByCode(names, permission))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetTokenPermissionsAsync(
        IEnumerable<string> roles, CancellationToken cancellationToken = default)
    {
        var names = roles.ToList();
        var stored = await StoredPermissionsAsync(names, cancellationToken);

        return EShopPermissions.All
            .Where(permission => stored.Contains(permission) && !GrantedByCode(names, permission))
            .ToList();
    }

    public Task<IReadOnlyList<string>> GetAdministratorRolesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(RolePermissionBundles.KnownRoles
            .Where(role => EShopPermissions.All.All(permission => RolePermissionBundles.Grants(role, permission)))
            .ToList());

    /// <summary>What one role grants when <paramref name="stored"/> is stored for it, by the same rules as above.</summary>
    internal static IReadOnlyList<string> PermissionsOf(string role, IReadOnlySet<string> stored)
        => EShopPermissions.All
            .Where(permission => RolePermissionBundles.Grants(role, permission)
                || (stored.Contains(permission) && !BuiltInRoles.HasFixedPermissions(role)))
            .ToList();

    private static bool GrantedByCode(List<string> roles, string permission)
        => roles.Any(role => RolePermissionBundles.Grants(role, permission));

    private async Task<HashSet<string>> StoredPermissionsAsync(List<string> roles, CancellationToken cancellationToken)
    {
        var editable = roles
            .Where(role => !BuiltInRoles.HasFixedPermissions(role))
            .Select(role => _normalizer.NormalizeName(role))
            .Distinct()
            .ToList();

        // Every customer signs in with User alone, so this keeps their sign-in free of the query.
        if (editable.Count == 0)
        {
            return [];
        }

        var stored = await _db.RoleClaims
            .AsNoTracking()
            .Where(claim => claim.ClaimType == EShopPermissions.ClaimType && claim.ClaimValue != null)
            .Where(claim => _db.Roles.Any(role => role.Id == claim.RoleId && editable.Contains(role.NormalizedName!)))
            .Select(claim => claim.ClaimValue!)
            .ToListAsync(cancellationToken);

        return stored.ToHashSet(StringComparer.Ordinal);
    }
}

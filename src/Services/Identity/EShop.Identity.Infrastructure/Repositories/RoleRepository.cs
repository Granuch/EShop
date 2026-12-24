using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EShop.Identity.Infrastructure.Repositories;

/// <summary>See <see cref="IRoleRepository"/>.</summary>
public sealed class RoleRepository : IRoleRepository
{
    private readonly IdentityDbContext _db;

    public RoleRepository(IdentityDbContext db)
    {
        _db = db;
    }

    public async Task<RoleDetails?> GetAsync(string roleId, CancellationToken cancellationToken = default)
        => (await ReadAsync(_db.Roles.Where(role => role.Id == roleId), cancellationToken)).SingleOrDefault();

    public async Task<(IReadOnlyList<RoleDetails> Roles, int TotalCount)> GetPageAsync(
        int pageNumber, int pageSize, CancellationToken cancellationToken = default)
    {
        var totalCount = await _db.Roles.CountAsync(cancellationToken);
        var roles = await ReadAsync(
            _db.Roles.OrderBy(role => role.Name).Skip((pageNumber - 1) * pageSize).Take(pageSize), cancellationToken);

        return (roles, totalCount);
    }

    public async Task<RoleDetails> ReplacePermissionsAsync(
        ApplicationRole role, IReadOnlyCollection<string> permissions, CancellationToken cancellationToken = default)
    {
        var stored = await _db.RoleClaims
            .Where(claim => claim.RoleId == role.Id && claim.ClaimType == EShopPermissions.ClaimType)
            .ToListAsync(cancellationToken);

        // Only the difference, so a permission that stays keeps its row. A value that is not a permission goes too: it was
        // not in the set the caller saw, and it must not come to life if the vocabulary ever gets that name.
        var wanted = permissions.ToHashSet(StringComparer.Ordinal);
        var kept = stored.Where(claim => claim.ClaimValue is not null && wanted.Contains(claim.ClaimValue)).ToList();

        _db.RoleClaims.RemoveRange(stored.Except(kept));
        _db.RoleClaims.AddRange(wanted
            .Except(kept.Select(claim => claim.ClaimValue!), StringComparer.Ordinal)
            .Select(permission => new IdentityRoleClaim<string>
            {
                RoleId = role.Id,
                ClaimType = EShopPermissions.ClaimType,
                ClaimValue = permission
            }));

        role.ConcurrencyStamp = Guid.NewGuid().ToString();
        await _db.SaveChangesAsync(cancellationToken);

        return Describe(role, wanted);
    }

    /// <summary>
    /// One statement for the roles and their permissions. Two could straddle somebody's save and pair the old set with the
    /// new version, and an edit based on that would undo the save without a conflict.
    /// </summary>
    private async Task<List<RoleDetails>> ReadAsync(IQueryable<ApplicationRole> roles, CancellationToken cancellationToken)
    {
        var rows = await roles
            .AsNoTracking()
            .AsSingleQuery()
            .Select(role => new
            {
                Role = role,
                Permissions = _db.RoleClaims
                    .Where(claim => claim.RoleId == role.Id && claim.ClaimType == EShopPermissions.ClaimType)
                    .Select(claim => claim.ClaimValue)
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        return rows.Select(row => Describe(row.Role, row.Permissions.OfType<string>().ToHashSet(StringComparer.Ordinal))).ToList();
    }

    private static RoleDetails Describe(ApplicationRole role, HashSet<string> stored)
        => new(role.Id, role.Name!, role.Description, role.Version, RolePermissionResolver.PermissionsOf(role.Name!, stored));
}

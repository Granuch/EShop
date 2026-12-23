using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Abstractions;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Application.Roles;
using EShop.Identity.Application.Security;
using EShop.Identity.Application.Users;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Infrastructure.Security;

/// <summary>
/// See <see cref="IAccountChangeGuard"/>. What a role may do comes from <see cref="IRolePermissionResolver"/> alone, never
/// from a role's name, so the rules hold for any role that carries permissions.
/// </summary>
public sealed class AccountChangeGuard : IAccountChangeGuard
{
    /// <summary>
    /// The PostgreSQL advisory lock these commands share. Two administrators who remove each other, or themselves, at the
    /// same moment change different rows, so neither would see the other's change and no row conflict would stop them.
    /// Any number does, as long as nothing else in this database uses it.
    /// </summary>
    private const long LockKey = 7_301_946_285_113_407;

    private readonly IdentityDbContext _db;
    private readonly IRolePermissionResolver _permissions;
    private readonly ICurrentUserContext _caller;
    private readonly ILookupNormalizer _normalizer;
    private readonly ILogger<AccountChangeGuard> _logger;

    private HashSet<string>? _callerPermissions;
    private bool _locked;

    public AccountChangeGuard(
        IdentityDbContext db,
        IRolePermissionResolver permissions,
        ICurrentUserContext caller,
        ILookupNormalizer normalizer,
        ILogger<AccountChangeGuard> logger)
    {
        _db = db;
        _permissions = permissions;
        _caller = caller;
        _normalizer = normalizer;
        _logger = logger;
    }

    public async Task<Error?> CheckAccountAsync(string userId, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        return await CallerHoldsAllOfAsync(await RolesOfAsync(userId, cancellationToken), cancellationToken)
            ? null
            : Refuse(AdminUserErrors.HigherAccess, userId);
    }

    public async Task<Error?> CheckGrantAsync(
        IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        return await CallerHoldsAllOfAsync(await StoredNamesAsync(roles, cancellationToken), cancellationToken)
            ? null
            : Refuse(RoleErrors.GrantNotAllowed, string.Join(",", roles));
    }

    public async Task<Error?> CheckRoleAsync(string roleId, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        var name = await _db.Roles
            .Where(role => role.Id == roleId)
            .Select(role => role.Name!)
            .ToListAsync(cancellationToken);

        return await CallerManagesRolesAsync(cancellationToken) && await CallerHoldsAllOfAsync(name, cancellationToken)
            ? null
            : Refuse(RoleErrors.HigherAccess, roleId);
    }

    public async Task<Error?> CheckRolePermissionsAsync(
        IReadOnlyCollection<string> permissions, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        return (await CallerPermissionsAsync(cancellationToken)).IsSupersetOf([EShopPermissions.RolesManage, .. permissions])
            ? null
            : Refuse(RoleErrors.PermissionNotHeld, string.Join(",", permissions));
    }

    public async Task<bool> CallerManagesRolesAsync(CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);
        return (await CallerPermissionsAsync(cancellationToken)).Contains(EShopPermissions.RolesManage);
    }

    public async Task<Error?> CheckAccountLossAsync(string userId, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        var administrators = await UsableAdministratorsAsync(cancellationToken);
        return administrators.Contains(userId) && administrators.Count == 1
            ? Refuse(AdminUserErrors.LastAdministrator, userId)
            : null;
    }

    public async Task<Error?> CheckRoleLossAsync(
        string userId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default)
    {
        await LockAsync(cancellationToken);

        var administratorRoles = await _permissions.GetAdministratorRolesAsync(cancellationToken);
        var kept = (await RolesOfAsync(userId, cancellationToken))
            .Except(await StoredNamesAsync(roles, cancellationToken), StringComparer.OrdinalIgnoreCase);

        return kept.Any(role => administratorRoles.Contains(role, StringComparer.OrdinalIgnoreCase))
            ? null
            : await CheckAccountLossAsync(userId, cancellationToken);
    }

    /// <summary>
    /// Held until the transaction ends. Outside a transaction PostgreSQL would release it at once and the checks would
    /// protect nothing, so that is an error in the command and not something to carry on from.
    /// </summary>
    private async Task LockAsync(CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "The account checks need a transaction: mark the command as ITransactionalCommand.");
        }

        if (_locked)
        {
            return;
        }

        await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);
        _locked = true;
    }

    private async Task<bool> CallerHoldsAllOfAsync(IReadOnlyCollection<string> roles, CancellationToken cancellationToken)
    {
        var needed = await _permissions.GetPermissionsAsync(roles, cancellationToken);
        return needed.Count == 0 || (await CallerPermissionsAsync(cancellationToken)).IsSupersetOf(needed);
    }

    private async Task<HashSet<string>> CallerPermissionsAsync(CancellationToken cancellationToken)
    {
        if (_callerPermissions is not null)
        {
            return _callerPermissions;
        }

        var callerId = _caller.UserId;
        var canSignIn = callerId is not null
            && await UsableAccounts().AnyAsync(user => user.Id == callerId, cancellationToken);
        var permissions = canSignIn
            ? await _permissions.GetPermissionsAsync(await RolesOfAsync(callerId!, cancellationToken), cancellationToken)
            : [];

        return _callerPermissions = permissions.ToHashSet(StringComparer.Ordinal);
    }

    private async Task<List<string>> UsableAdministratorsAsync(CancellationToken cancellationToken)
    {
        var roles = (await _permissions.GetAdministratorRolesAsync(cancellationToken))
            .Select(_normalizer.NormalizeName)
            .ToList();

        // An account nobody has set a password for has never been signed in to, and a mistyped address would mean it
        // never will be. It does not count as someone who can take over.
        return await UsableAccounts()
            .Where(user => user.PasswordHash != null)
            .Where(user => _db.UserRoles.Any(membership => membership.UserId == user.Id
                && _db.Roles.Any(role => role.Id == membership.RoleId && roles.Contains(role.NormalizedName))))
            .Select(user => user.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Accounts that may sign in now. The deleted ones are left out by the context's own filter.</summary>
    private IQueryable<ApplicationUser> UsableAccounts()
    {
        var now = DateTimeOffset.UtcNow;
        return _db.Users.AsNoTracking()
            .Where(user => user.IsActive && !(user.LockoutEnabled && user.LockoutEnd > now));
    }

    private Task<List<string>> RolesOfAsync(string userId, CancellationToken cancellationToken)
        => _db.UserRoles
            .Where(membership => membership.UserId == userId)
            .Join(_db.Roles, membership => membership.RoleId, role => role.Id, (_, role) => role.Name!)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The names as the database spells them. A request may spell one in any way that finds the same role, and it must
    /// not find different permissions.
    /// </summary>
    private Task<List<string>> StoredNamesAsync(IEnumerable<string> roles, CancellationToken cancellationToken)
    {
        var normalized = roles.Select(_normalizer.NormalizeName).ToList();
        return _db.Roles
            .Where(role => normalized.Contains(role.NormalizedName))
            .Select(role => role.Name!)
            .ToListAsync(cancellationToken);
    }

    private Error Refuse(Error error, string subject)
    {
        _logger.LogWarning(
            "Change refused. Error={ErrorCode}, CallerId={CallerId}, Subject={Subject}",
            error.Code, _caller.UserId, subject);
        return error;
    }
}

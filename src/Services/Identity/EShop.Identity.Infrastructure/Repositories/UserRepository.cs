using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EShop.Identity.Infrastructure.Repositories;

/// <summary>
/// Repository for user-related operations
/// </summary>
public class UserRepository : IUserRepository
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IdentityDbContext _dbContext;

    public UserRepository(
        UserManager<ApplicationUser> userManager,
        IdentityDbContext dbContext)
    {
        _userManager = userManager;
        _dbContext = dbContext;
    }

    public async Task<ApplicationUser?> GetByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _userManager.FindByIdAsync(userId);
    }

    /// <summary>
    /// See <see cref="IUserRepository.GetByIdIncludingDeletedAsync"/>. Tracked on purpose — the
    /// caller mutates and saves it — so no <c>AsNoTracking()</c> here.
    /// </summary>
    public async Task<ApplicationUser?> GetByIdIncludingDeletedAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
    }

    public async Task<ApplicationUser?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        return await _userManager.FindByEmailAsync(email);
    }

    /// <summary>
    /// See <see cref="IUserRepository.EmailIsTakenAsync"/>. Normalisation goes through
    /// <c>UserManager</c>'s own normaliser rather than a hand-rolled <c>ToUpperInvariant()</c>, so
    /// this asks the same question the unique index answers.
    /// </summary>
    public async Task<bool> EmailIsTakenAsync(
        string email,
        string? excludingUserId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = _userManager.NormalizeEmail(email);
        var normalizedUserName = _userManager.NormalizeName(email);

        return await _dbContext.Users
            .IgnoreQueryFilters()
            .AnyAsync(u =>
                (u.NormalizedEmail == normalizedEmail || u.NormalizedUserName == normalizedUserName)
                && (excludingUserId == null || u.Id != excludingUserId),
                cancellationToken);
    }

    /// <summary>
    /// See <see cref="IUserRepository.UpdateLastLoginAsync"/> for why this deliberately does not
    /// go through <c>UserManager.UpdateAsync</c>.
    ///
    /// <c>ExecuteUpdateAsync</c> emits one UPDATE with no <c>ConcurrencyStamp</c> predicate, so
    /// concurrent logins cannot conflict, and it touches no tracked entity, so there is nothing
    /// left for <c>TransactionBehavior</c>'s commit to retry. It still participates in the ambient
    /// transaction the behavior opened.
    ///
    /// Note the query must ignore the soft-delete filter's counterpart explicitly? No — the global
    /// filter on <c>!IsDeleted</c> applies here and that is correct: a deleted account should not
    /// get login bookkeeping. A row that matches nothing simply updates 0 rows and, unlike the old
    /// path, that is silent rather than fatal.
    /// </summary>
    public async Task UpdateLastLoginAsync(
        string userId,
        DateTime lastLoginAt,
        string? lastLoginIp,
        CancellationToken cancellationToken = default)
    {
        await _dbContext.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(u => u.LastLoginAt, lastLoginAt)
                .SetProperty(u => u.LastLoginIp, lastLoginIp),
                cancellationToken);
    }

    /// <summary>
    /// The only coherent way to retire an account: <see cref="ApplicationUser.SoftDelete"/> moves
    /// IsActive/IsDeleted/DeletedAt together, and the global query filter then hides the row from
    /// every query including UserManager's.
    ///
    /// <para>
    /// The persist step is inlined rather than delegated to a repository <c>UpdateAsync</c>, which
    /// was deleted as unreferenced — this was its only caller.
    /// </para>
    /// </summary>
    public async Task DeleteAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        user.SoftDelete();

        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            throw new InvalidOperationException($"Failed to soft delete user: {errors}");
        }
    }

    public async Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        // Use EF Core directly to avoid N+1 when called in loops
        // This executes a single query joining user_roles and roles tables
        var roles = await _dbContext.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .Join(
                _dbContext.Roles,
                ur => ur.RoleId,
                r => r.Id,
                (ur, r) => r.Name!)
            .ToListAsync(cancellationToken);

        return roles;
    }

    public async Task<IReadOnlyList<string>> GetMemberIdsAsync(string roleId, CancellationToken cancellationToken = default)
        => await _dbContext.UserRoles
            .Where(membership => membership.RoleId == roleId)
            .Select(membership => membership.UserId)
            .ToListAsync(cancellationToken);

    public async Task<IDictionary<string, IReadOnlyList<string>>> GetRolesForUsersAsync(
        IEnumerable<string> userIds,
        CancellationToken cancellationToken = default)
    {
        var userIdList = userIds.ToList();
        if (!userIdList.Any())
        {
            return new Dictionary<string, IReadOnlyList<string>>();
        }

        // Execute a single query to get all user-role mappings for multiple users
        // This prevents N+1 queries when loading roles for user lists
        var userRoles = await _dbContext.UserRoles
            .Where(ur => userIdList.Contains(ur.UserId))
            .Join(
                _dbContext.Roles,
                ur => ur.RoleId,
                r => r.Id,
                (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(cancellationToken);

        // Group by user ID and return as dictionary
        var result = userRoles
            .GroupBy(ur => ur.UserId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(x => x.RoleName).ToList());

        // Ensure all requested users are in the result (even if they have no roles)
        foreach (var userId in userIdList)
        {
            if (!result.ContainsKey(userId))
            {
                result[userId] = Array.Empty<string>();
            }
        }

        return result;
    }
}

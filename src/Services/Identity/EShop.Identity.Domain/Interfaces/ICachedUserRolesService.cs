using EShop.Identity.Domain.Entities;

namespace EShop.Identity.Domain.Interfaces;

/// <summary>
/// Provides cached access to user roles to reduce database queries.
///
/// Cache strategy:
/// - Key: <see cref="CacheKeyFor"/>, stored under the service's own prefix like every other entry
/// - TTL: 5 minutes (absolute expiration)
/// - Invalidation: every command that changes who is in a role names <see cref="CacheKeyFor"/> among its
///   <c>ICacheInvalidatingCommand</c> keys
///
/// Thread safety: the implementation uses cache-stampede prevention from
/// DistributedCacheExtensions.
///
/// <para>
/// <b>There is deliberately no method here to remove an entry.</b> Tokens are minted from this cache, so an entry removed
/// before the change is committed is worse than useless: a login in between reads the old roles and caches them for another
/// five minutes. <c>CacheInvalidationBehavior</c> runs after the commit; a call from a handler cannot.
/// </para>
/// </summary>
public interface ICachedUserRolesService
{
    /// <summary>
    /// The entry that holds one user's roles, for a command to name. The reader builds its key from this too, so the two
    /// cannot differ, which is how a removed role once stayed in new tokens (SEC-02).
    /// </summary>
    static string CacheKeyFor(string userId) => $"user_roles:{userId}";

    /// <summary>
    /// Gets the roles for a user, using cache when available.
    /// </summary>
    Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the roles for a user by ID, using cache when available.
    /// </summary>
    Task<IList<string>> GetRolesByUserIdAsync(string userId, CancellationToken cancellationToken = default);
}

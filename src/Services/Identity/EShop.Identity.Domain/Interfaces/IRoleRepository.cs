using EShop.Identity.Domain.Entities;

namespace EShop.Identity.Domain.Interfaces;

/// <summary>Roles together with what they may do, which <c>RoleManager</c> can only read and write one row at a time.</summary>
public interface IRoleRepository
{
    /// <summary>A role with its permissions, or <c>null</c>. Both come from one statement, so they belong together.</summary>
    Task<RoleDetails?> GetAsync(string roleId, CancellationToken cancellationToken = default);

    /// <summary>One page of roles ordered by name, and how many there are in all.</summary>
    Task<(IReadOnlyList<RoleDetails> Roles, int TotalCount)> GetPageAsync(
        int pageNumber, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="permissions"/> the whole set of a tracked role, gives the role a new
    /// <see cref="ApplicationRole.Version"/> and saves. Checks nothing: that is <c>IAccountChangeGuard</c>'s job.
    /// </summary>
    Task<RoleDetails> ReplacePermissionsAsync(
        ApplicationRole role, IReadOnlyCollection<string> permissions, CancellationToken cancellationToken = default);
}

/// <param name="Permissions">
/// What the role really grants, in the vocabulary's order: everything for <c>Admin</c>, nothing for <c>User</c>, and never a
/// stored value that is not a permission.
/// </param>
public sealed record RoleDetails(
    string Id, string Name, string? Description, string Version, IReadOnlyList<string> Permissions);

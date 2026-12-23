namespace EShop.Identity.Domain.Interfaces;

/// <summary>
/// The one place Identity asks what a role may do: for the login response and the profile, which tell a client what the
/// caller may do (frontend-contracts F-07), and for the rules about who may change whom (<c>IAccountChangeGuard</c>).
///
/// <para>
/// <b>Why this interface lives in Domain.</b> The role-to-permission map is
/// <c>RolePermissionBundles</c> in <c>BuildingBlocks.Infrastructure</c>, the same table every
/// service's <c>PermissionAuthorizationHandler</c> authorizes against. Application does not reference
/// Infrastructure, so it reaches the map through this abstraction, as it reaches
/// <see cref="ICachedUserRolesService"/>. Keeping one table is the point: a second copy of the map in
/// Identity would let the permissions a client is shown drift from the permissions it is granted.
/// </para>
///
/// <para>
/// <b>Asynchronous although the map is in memory</b>, so that a role's permissions can move to the database without a
/// change in anything that asks.
/// </para>
/// </summary>
public interface IRolePermissionResolver
{
    /// <summary>
    /// Every permission any of <paramref name="roles"/> grants, each once, in the vocabulary's own
    /// order (<c>EShopPermissions.All</c>). Role names match case-insensitively, as the authorization
    /// handler matches them; a role with no bundle grants nothing.
    /// </summary>
    Task<IReadOnlyList<string>> GetPermissionsAsync(IEnumerable<string> roles, CancellationToken cancellationToken = default);

    /// <summary>
    /// The roles that hold every permission <b>by definition</b>, whatever anyone edits. Someone in one of them has to
    /// remain, or nobody can give the others their rights back.
    /// </summary>
    Task<IReadOnlyList<string>> GetAdministratorRolesAsync(CancellationToken cancellationToken = default);
}

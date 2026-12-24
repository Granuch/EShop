namespace EShop.Identity.Domain.Interfaces;

/// <summary>
/// The one place Identity asks what a role may do: for the access token, for the login response and the profile, which tell
/// a client what the caller may do (frontend-contracts F-07), and for the rules about who may change whom
/// (<c>IAccountChangeGuard</c>).
///
/// <para>
/// What <c>Admin</c> holds is code (<c>RolePermissionBundles</c>, in <c>BuildingBlocks.Infrastructure</c>), and every
/// service knows it. What any other role holds is stored in Identity's <c>role_claims</c> table, and the services learn it
/// from the token alone. Application does not reference Infrastructure, so it reaches both through this abstraction.
/// </para>
/// </summary>
public interface IRolePermissionResolver
{
    /// <summary>
    /// Every permission any of <paramref name="roles"/> grants, each once, in the vocabulary's own order
    /// (<c>EShopPermissions.All</c>). Role names match in any casing. A stored value that is not in the vocabulary is
    /// ignored, and so is anything stored for <c>User</c>.
    /// </summary>
    Task<IReadOnlyList<string>> GetPermissionsAsync(IEnumerable<string> roles, CancellationToken cancellationToken = default);

    /// <summary>
    /// The part of <see cref="GetPermissionsAsync"/> that an access token has to carry: what the services cannot tell from
    /// the role names in it. Empty for an administrator, whose role says everything, and for a customer.
    /// </summary>
    Task<IReadOnlyList<string>> GetTokenPermissionsAsync(
        IEnumerable<string> roles, CancellationToken cancellationToken = default);

    /// <summary>
    /// The roles that hold every permission <b>by definition</b>, whatever anyone edits. Someone in one of them has to
    /// remain, or nobody can give the others their rights back. A stored role never counts, even with every permission.
    /// </summary>
    Task<IReadOnlyList<string>> GetAdministratorRolesAsync(CancellationToken cancellationToken = default);
}

namespace EShop.BuildingBlocks.Infrastructure.Authorization;

/// <summary>
/// Which permissions a role carries by code (decision Q4c: "permission claims with roles as bundles"): all of them for
/// <c>Admin</c>, and nothing for any other.
///
/// <para>
/// <b>Do not add a role here.</b> What the others carry is stored in Identity's database and reaches a service as
/// <c>permission</c> claims in the token. A caller holds what this map and the token grant <i>together</i>, so a role
/// that is in both would keep every permission named here after it was taken away in the database.
/// </para>
///
/// <para>
/// <b><c>Admin</c> must bundle every permission, and that is enforced by a test</b>
/// (<c>PermissionPolicyRegistrationTests.TheAdminBundle_CoversTheWholeVocabulary</c>), not by
/// remembering. Endpoints ask for permissions and never for the role, so this bundle is all that lets an administrator
/// through. Break the invariant and the failure is silent — an admin simply starts getting 403s on one endpoint.
/// </para>
/// </summary>
public static class RolePermissionBundles
{
    /// <summary>The administrator role.</summary>
    public const string AdminRole = "Admin";

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Bundles =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            // Everything, by construction rather than by a hand-maintained list — a new permission
            // in EShopPermissions.All joins this bundle automatically, which is what keeps the
            // "Admin can do everything it could before" invariant true without anyone maintaining it.
            [AdminRole] = EShopPermissions.All.ToHashSet(StringComparer.Ordinal)
        };

    /// <summary>
    /// Whether <paramref name="role"/> carries <paramref name="permission"/>. An unknown role
    /// carries nothing here; if it holds permissions, the token names them.
    /// </summary>
    public static bool Grants(string role, string permission)
        => Bundles.TryGetValue(role, out var permissions) && permissions.Contains(permission);

    /// <summary>The permissions <paramref name="role"/> carries, empty for an unknown role.</summary>
    public static IReadOnlySet<string> PermissionsFor(string role)
        => Bundles.TryGetValue(role, out var permissions)
            ? permissions
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Every role this map knows about.</summary>
    public static IReadOnlyCollection<string> KnownRoles => (IReadOnlyCollection<string>)Bundles.Keys;
}

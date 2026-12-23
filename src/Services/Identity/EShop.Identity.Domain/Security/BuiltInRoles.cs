namespace EShop.Identity.Domain.Security;

/// <summary>
/// The roles the service creates by itself, and what is special about them. <b>Not for deciding who may do something</b>:
/// that is a permission's job (ADR-008), and <c>RoleCheckGuardTests</c> fails on a new use of this class outside Identity's
/// management of the roles themselves.
/// </summary>
public static class BuiltInRoles
{
    /// <summary>Holds every permission, by code (<c>RolePermissionBundles</c>) and not by anything stored.</summary>
    public const string Admin = "Admin";

    /// <summary>Every customer has it, so it never holds a permission.</summary>
    public const string User = "User";

    public const string CatalogManager = "CatalogManager";

    public const string OrderManager = "OrderManager";

    public const string Support = "Support";

    /// <summary>
    /// The operator roles. They are created once with a starting set of permissions and belong to the administrators from
    /// then on: the set may be changed, and no later start brings the old one back.
    /// </summary>
    public static readonly IReadOnlyList<string> Operators = [CatalogManager, OrderManager, Support];

    /// <summary>Whether <paramref name="role"/>, in any casing, is one of the roles that cannot be deleted.</summary>
    public static bool Contains(string? role) => HasFixedPermissions(role) || IsAny(role, Operators);

    /// <summary>
    /// Whether what <paramref name="role"/> may do is fixed: everything for <see cref="Admin"/>, nothing for
    /// <see cref="User"/>. Permissions stored for such a role count for nothing.
    /// </summary>
    public static bool HasFixedPermissions(string? role) => IsAny(role, [Admin, User]);

    private static bool IsAny(string? role, IEnumerable<string> names)
        => names.Contains(role, StringComparer.OrdinalIgnoreCase);
}

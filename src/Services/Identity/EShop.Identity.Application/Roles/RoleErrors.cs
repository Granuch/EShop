using EShop.BuildingBlocks.Application;

namespace EShop.Identity.Application.Roles;

/// <summary>
/// Error codes for the role endpoints, in one place.
///
/// These used to be thirteen hardcoded string literals scattered through
/// <c>RolesController</c>, because the controller had no CQRS layer and so had no
/// <c>Result</c> to unwrap. That is what made the codes easy to typo and impossible to grep
/// as a set.
/// </summary>
public static class RoleErrors
{
    public static readonly Error NotFound =
        new("Role.NotFound", "Role not found");

    public static readonly Error UserNotFound =
        new("User.NotFound", "User not found");

    public static readonly Error AlreadyExists =
        new("Role.Exists", "Role already exists");

    public static readonly Error CannotDeleteSystemRole =
        new("Role.CannotDelete", "Cannot delete system roles");

    /// <summary>403. A role given to an account carries a permission that the caller does not hold.</summary>
    public static readonly Error GrantNotAllowed =
        new("Role.GrantNotAllowed",
            "You can give an account a role only if you may manage roles and hold every permission the role carries");

    /// <summary>403. The role itself carries a permission that the caller does not hold.</summary>
    public static readonly Error HigherAccess =
        new("Role.HigherAccess",
            "You can change or delete a role only if you may manage roles and hold every permission it has");

    /// <summary>403. The set a role would get has a permission that the caller does not hold.</summary>
    public static readonly Error PermissionNotHeld =
        new("Role.PermissionNotHeld",
            "You can give a role permissions only if you may manage roles and hold every one of them yourself");

    /// <summary>400. <c>Admin</c> holds everything and <c>User</c> nothing, whatever is stored for them.</summary>
    public static readonly Error FixedPermissions =
        new("Role.FixedPermissions", "The permissions of this role cannot be changed");

    /// <summary>409. The caller's edit is based on a state of the role that is no longer there.</summary>
    public static readonly Error Changed =
        new("Role.Changed", "This role has been changed since you opened it. Load it again and repeat your edit");

    public static Error CreateFailed(string details) => new("Role.CreateFailed", details);

    public static Error UpdateFailed(string details) => new("Role.UpdateFailed", details);

    public static Error DeleteFailed(string details) => new("Role.DeleteFailed", details);

    public static Error AddUserFailed(string details) => new("Role.AddUserFailed", details);

    public static Error RemoveUserFailed(string details) => new("Role.RemoveUserFailed", details);
}

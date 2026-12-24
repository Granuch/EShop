using System.Security.Claims;

namespace EShop.BuildingBlocks.Infrastructure.Authorization;

/// <summary>
/// Asks the caller for a permission from code — the check for a decision an endpoint policy cannot express, such as
/// "the owner, or an operator who may read any order".
///
/// <para>
/// <b>This is the one place a caller is turned into a permission.</b> <see cref="PermissionAuthorizationHandler"/> and
/// <see cref="AdminAreaAuthorizationHandler"/> both answer through it, so a policy and a check in a handler cannot
/// disagree about the same caller. No service asks <see cref="RolePermissionBundles"/> what a role carries on its own;
/// the only other reader is Identity's <c>RolePermissionResolver</c>, which decides what a token has to carry and
/// reports the same answer to the client.
/// </para>
/// </summary>
public static class PermissionClaimsPrincipalExtensions
{
    /// <summary>
    /// Whether <paramref name="user"/> is signed in and holds <paramref name="permission"/>, by either source:
    /// <list type="number">
    /// <item>a <c>permission</c> claim carrying the value directly, whatever roles the caller has;</item>
    /// <item>any role the caller holds whose <see cref="RolePermissionBundles"/> entry contains it.</item>
    /// </list>
    /// An anonymous caller holds nothing, whatever claims it carries, and neither does a role without a bundle.
    /// </summary>
    /// <param name="user">The caller; <c>null</c> is treated as anonymous.</param>
    /// <param name="permission">One of the <see cref="EShopPermissions"/> constants.</param>
    /// <exception cref="ArgumentException"><paramref name="permission"/> is blank.</exception>
    public static bool HasPermission(this ClaimsPrincipal? user, string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        return user?.Identity?.IsAuthenticated == true
               && (HasDirectGrant(user, permission) || HasRoleGrant(user, permission));
    }

    // Ordinal: a permission is an identifier, not prose. "Catalog.Write" is not "catalog.write",
    // and quietly treating them as the same would make the vocabulary's spelling unenforceable.
    private static bool HasDirectGrant(ClaimsPrincipal user, string permission)
        => user.HasClaim(EShopPermissions.ClaimType, permission);

    // A JWT may carry roles under the short "role" name rather than the long ClaimTypes.Role URI, depending on whether
    // the handler mapped inbound claims. Checking both is what keeps this working regardless of MapInboundClaims.
    private static bool HasRoleGrant(ClaimsPrincipal user, string permission)
        => user.FindAll(ClaimTypes.Role)
            .Concat(user.FindAll("role"))
            .Any(role => RolePermissionBundles.Grants(role.Value, permission));
}

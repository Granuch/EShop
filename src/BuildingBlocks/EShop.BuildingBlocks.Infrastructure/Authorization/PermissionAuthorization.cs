using Microsoft.AspNetCore.Authorization;

namespace EShop.BuildingBlocks.Infrastructure.Authorization;

/// <summary>
/// Requires one named permission. The policy registered for a permission carries exactly this and
/// nothing else — in particular <b>no</b> <c>RequireAuthenticatedUser()</c>, which is deliberate and
/// matches Identity's <c>InternalService</c> policy: the authorization middleware already answers
/// 401 to an unauthenticated caller and 403 to an authenticated one that fails the requirement, so
/// adding the authentication requirement would only turn some 403s into 401s and tell an anonymous
/// prober that the resource exists.
/// </summary>
public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public PermissionRequirement(string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        Permission = permission;
    }

    public string Permission { get; }

    public override string ToString() => $"Permission:{Permission}";
}

/// <summary>
/// Grants a <see cref="PermissionRequirement"/> when
/// <see cref="PermissionClaimsPrincipalExtensions.HasPermission"/> is true: by a <c>permission</c> claim — nothing
/// issues one today, but honouring it from the start means granting one later is an Identity-only change — or by a
/// role bundle, which is how every administrator is authorized today.
///
/// <para>
/// <b>Registered as a singleton and it must stay stateless.</b> Ordering audit H1 was a singleton
/// authorization handler that captured a scoped <c>DbContext</c>; this one reads only the principal
/// and a static map, so it has nothing to capture. Resist adding a repository lookup here — an
/// authorization handler runs on every request to every protected endpoint.
/// </para>
/// </summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (context.User.HasPermission(requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

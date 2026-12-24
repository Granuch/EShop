using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace EShop.Ordering.API.Infrastructure.Security;

/// <summary>The caller is the user the route names, or holds <paramref name="Permission"/>.</summary>
public sealed record SameUserOrPermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class SameUserOrPermissionHandler : AuthorizationHandler<SameUserOrPermissionRequirement>
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public SameUserOrPermissionHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SameUserOrPermissionRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        if (context.User.HasPermission(requirement.Permission))
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var subjectId = context.User.GetSubjectId();
        if (string.IsNullOrWhiteSpace(subjectId))
        {
            return Task.CompletedTask;
        }

        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext is null)
        {
            return Task.CompletedTask;
        }

        var routeUserId = httpContext.GetRouteValue("userId")?.ToString();

        if (!string.IsNullOrWhiteSpace(routeUserId) &&
            string.Equals(routeUserId, subjectId, StringComparison.OrdinalIgnoreCase))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

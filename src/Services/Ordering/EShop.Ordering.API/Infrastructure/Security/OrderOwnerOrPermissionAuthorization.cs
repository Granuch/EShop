using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Ordering.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace EShop.Ordering.API.Infrastructure.Security;

/// <summary>
/// The caller owns the order the route names, or holds <paramref name="Permission"/>. The permission is part of the
/// requirement, so the read and the write policy cannot admit each other's callers.
/// </summary>
public sealed record OrderOwnerOrPermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class OrderOwnerOrPermissionHandler : AuthorizationHandler<OrderOwnerOrPermissionRequirement>
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IOrderRepository _orderRepository;

    public OrderOwnerOrPermissionHandler(IHttpContextAccessor httpContextAccessor, IOrderRepository orderRepository)
    {
        _httpContextAccessor = httpContextAccessor;
        _orderRepository = orderRepository;
    }

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OrderOwnerOrPermissionRequirement requirement)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return;
        }

        if (context.User.HasPermission(requirement.Permission))
        {
            context.Succeed(requirement);
            return;
        }

        var subjectId = context.User.GetSubjectId();
        if (string.IsNullOrWhiteSpace(subjectId))
        {
            return;
        }

        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext is null)
        {
            return;
        }

        var routeValue = httpContext.GetRouteValue("id")?.ToString()
            ?? httpContext.GetRouteValue("orderId")?.ToString();

        if (!Guid.TryParse(routeValue, out var orderId))
        {
            return;
        }

        var ownerId = await _orderRepository.GetOwnerIdAsync(orderId, httpContext.RequestAborted);
        if (ownerId is null)
        {
            return;
        }

        if (string.Equals(ownerId, subjectId, StringComparison.OrdinalIgnoreCase))
        {
            context.Succeed(requirement);
        }
    }
}

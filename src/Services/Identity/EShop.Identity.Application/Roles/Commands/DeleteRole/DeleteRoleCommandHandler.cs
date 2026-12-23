using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Caching;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.DeleteRole;

public class DeleteRoleCommandHandler : IRequestHandler<DeleteRoleCommand, Result<Unit>>
{
    /// <summary>
    /// Roles the platform's own authorization policies depend on. Deleting either would strip
    /// every admin of their role with no way to grant it back through the API.
    /// </summary>
    private static readonly string[] SystemRoles = ["Admin", "User"];

    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IUserRepository _userRepository;
    private readonly ICacheInvalidationContext _cacheInvalidation;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<DeleteRoleCommandHandler> _logger;

    public DeleteRoleCommandHandler(
        RoleManager<ApplicationRole> roleManager,
        IUserRepository userRepository,
        ICacheInvalidationContext cacheInvalidation,
        IAccountChangeGuard guard,
        ILogger<DeleteRoleCommandHandler> logger)
    {
        _roleManager = roleManager;
        _userRepository = userRepository;
        _cacheInvalidation = cacheInvalidation;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<Unit>> Handle(DeleteRoleCommand request, CancellationToken cancellationToken)
    {
        var role = await _roleManager.FindByIdAsync(request.RoleId);

        if (role is null)
        {
            return Result<Unit>.Failure(RoleErrors.NotFound);
        }

        if (SystemRoles.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
        {
            return Result<Unit>.Failure(RoleErrors.CannotDeleteSystemRole);
        }

        if (await _guard.CheckRoleAsync(role.Name!, cancellationToken) is { } refused)
        {
            return Result<Unit>.Failure(refused);
        }

        // Read before the delete, which removes the memberships with the role.
        foreach (var userId in await _userRepository.GetMemberIdsAsync(role.Id, cancellationToken))
        {
            _cacheInvalidation.AddKeys([$"profile:{userId}", ICachedUserRolesService.CacheKeyFor(userId)]);
        }

        var result = await _roleManager.DeleteAsync(role);

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning("Failed to delete role. RoleId={RoleId}, Errors={Errors}", request.RoleId, errors);
            return Result<Unit>.Failure(RoleErrors.DeleteFailed(errors));
        }

        _logger.LogInformation("Role deleted: {RoleName}", role.Name);

        return Result<Unit>.Success(Unit.Value);
    }
}

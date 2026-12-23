using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Caching;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Domain.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.DeleteRole;

public class DeleteRoleCommandHandler : IRequestHandler<DeleteRoleCommand, Result<Unit>>
{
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
        // Asked before the role is loaded, so that a change of its permissions made meanwhile is seen, and answered after
        // the refusals that hold for every caller.
        var refused = await _guard.CheckRoleAsync(request.RoleId, cancellationToken);

        var role = await _roleManager.FindByIdAsync(request.RoleId);

        if (role is null)
        {
            return Result<Unit>.Failure(RoleErrors.NotFound);
        }

        // Without Admin nobody could give a role back, and every new account gets User. An operator role that was deleted
        // would come back at the next start with the permissions it started with, whatever it had been cut down to.
        if (BuiltInRoles.Contains(role.Name))
        {
            return Result<Unit>.Failure(RoleErrors.CannotDeleteSystemRole);
        }

        if (refused is not null)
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

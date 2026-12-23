using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.UpdateRole;

public class UpdateRoleCommandHandler : IRequestHandler<UpdateRoleCommand, Result<Unit>>
{
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<UpdateRoleCommandHandler> _logger;

    public UpdateRoleCommandHandler(
        RoleManager<ApplicationRole> roleManager,
        IAccountChangeGuard guard,
        ILogger<UpdateRoleCommandHandler> logger)
    {
        _roleManager = roleManager;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<Unit>> Handle(UpdateRoleCommand request, CancellationToken cancellationToken)
    {
        // Also puts this save in line with one that changes the role's permissions at the same moment: both write the
        // role's row, and the later one would fail on the other's concurrency stamp.
        if (await _guard.CheckRoleAsync(request.RoleId, cancellationToken) is { } refused)
        {
            return Result<Unit>.Failure(refused);
        }

        var role = await _roleManager.FindByIdAsync(request.RoleId);

        if (role is null)
        {
            return Result<Unit>.Failure(RoleErrors.NotFound);
        }

        role.Description = request.Description;

        var result = await _roleManager.UpdateAsync(role);

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning("Failed to update role. RoleId={RoleId}, Errors={Errors}", request.RoleId, errors);
            return Result<Unit>.Failure(RoleErrors.UpdateFailed(errors));
        }

        _logger.LogInformation("Role updated: {RoleName}", role.Name);

        return Result<Unit>.Success(Unit.Value);
    }
}

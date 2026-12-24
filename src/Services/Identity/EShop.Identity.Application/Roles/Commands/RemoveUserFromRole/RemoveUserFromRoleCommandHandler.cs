using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.RemoveUserFromRole;

public class RemoveUserFromRoleCommandHandler : IRequestHandler<RemoveUserFromRoleCommand, Result<Unit>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<RemoveUserFromRoleCommandHandler> _logger;

    public RemoveUserFromRoleCommandHandler(
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IAccountChangeGuard guard,
        ILogger<RemoveUserFromRoleCommandHandler> logger)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<Unit>> Handle(RemoveUserFromRoleCommand request, CancellationToken cancellationToken)
    {
        if (await _guard.CheckAccountAsync(request.UserId, cancellationToken) is { } refused)
        {
            return Result<Unit>.Failure(refused);
        }

        var user = await _userManager.FindByIdAsync(request.UserId);

        if (user is null)
        {
            return Result<Unit>.Failure(RoleErrors.UserNotFound);
        }

        // Symmetric with AddUserToRole. Without it a misspelled role name fell through to
        // RemoveFromRoleAsync and surfaced as 400 rather than 404.
        if (!await _roleManager.RoleExistsAsync(request.RoleName))
        {
            return Result<Unit>.Failure(RoleErrors.NotFound);
        }

        if (await _guard.CheckRoleLossAsync(user.Id, [request.RoleName], cancellationToken) is { } last)
        {
            return Result<Unit>.Failure(last);
        }

        var result = await _userManager.RemoveFromRoleAsync(user, request.RoleName);

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning(
                "Failed to remove user from role. UserId={UserId}, RoleName={RoleName}, Errors={Errors}",
                request.UserId, request.RoleName, errors);
            return Result<Unit>.Failure(RoleErrors.RemoveUserFailed(errors));
        }

        _logger.LogInformation("User {UserId} removed from role {RoleName}", request.UserId, request.RoleName);

        return Result<Unit>.Success(Unit.Value);
    }
}

using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.AddUserToRole;

public class AddUserToRoleCommandHandler : IRequestHandler<AddUserToRoleCommand, Result<Unit>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<AddUserToRoleCommandHandler> _logger;

    public AddUserToRoleCommandHandler(
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IAccountChangeGuard guard,
        ILogger<AddUserToRoleCommandHandler> logger)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<Unit>> Handle(AddUserToRoleCommand request, CancellationToken cancellationToken)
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

        if (!await _roleManager.RoleExistsAsync(request.RoleName))
        {
            return Result<Unit>.Failure(RoleErrors.NotFound);
        }

        if (await _guard.CheckGrantAsync([request.RoleName], cancellationToken) is { } notGranted)
        {
            return Result<Unit>.Failure(notGranted);
        }

        var result = await _userManager.AddToRoleAsync(user, request.RoleName);

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning(
                "Failed to add user to role. UserId={UserId}, RoleName={RoleName}, Errors={Errors}",
                request.UserId, request.RoleName, errors);
            return Result<Unit>.Failure(RoleErrors.AddUserFailed(errors));
        }

        _logger.LogInformation("User {UserId} added to role {RoleName}", request.UserId, request.RoleName);

        return Result<Unit>.Success(Unit.Value);
    }
}

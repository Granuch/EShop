using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Application.Roles.Queries.GetRoles;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.CreateRole;

public class CreateRoleCommandHandler : IRequestHandler<CreateRoleCommand, Result<RoleResponse>>
{
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IRoleRepository _roleRepository;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<CreateRoleCommandHandler> _logger;

    public CreateRoleCommandHandler(
        RoleManager<ApplicationRole> roleManager,
        IRoleRepository roleRepository,
        IAccountChangeGuard guard,
        ILogger<CreateRoleCommandHandler> logger)
    {
        _roleManager = roleManager;
        _roleRepository = roleRepository;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<RoleResponse>> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        var permissions = request.Permissions ?? [];

        // Before anything is written: a refusal returned after the role exists would still be committed.
        if (await _guard.CheckRolePermissionsAsync(permissions, cancellationToken) is { } refused)
        {
            return Result<RoleResponse>.Failure(refused);
        }

        if (await _roleManager.RoleExistsAsync(request.Name))
        {
            return Result<RoleResponse>.Failure(RoleErrors.AlreadyExists);
        }

        var role = new ApplicationRole
        {
            Name = request.Name,
            Description = request.Description
        };

        var result = await _roleManager.CreateAsync(role);

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning("Failed to create role. Name={RoleName}, Errors={Errors}", request.Name, errors);
            return Result<RoleResponse>.Failure(RoleErrors.CreateFailed(errors));
        }

        var created = await _roleRepository.ReplacePermissionsAsync(role, permissions, cancellationToken);

        _logger.LogInformation(
            "Role created: {RoleName}, Permissions={Permissions}", created.Name, string.Join(",", created.Permissions));

        return Result<RoleResponse>.Success(RoleResponse.From(created));
    }
}

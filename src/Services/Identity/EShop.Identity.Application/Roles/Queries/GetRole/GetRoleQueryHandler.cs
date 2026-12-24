using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Application.Roles.Queries.GetRoles;
using EShop.Identity.Domain.Interfaces;

namespace EShop.Identity.Application.Roles.Queries.GetRole;

public class GetRoleQueryHandler : IRequestHandler<GetRoleQuery, Result<RoleResponse>>
{
    private readonly IRoleRepository _roleRepository;

    public GetRoleQueryHandler(IRoleRepository roleRepository)
    {
        _roleRepository = roleRepository;
    }

    public async Task<Result<RoleResponse>> Handle(GetRoleQuery request, CancellationToken cancellationToken)
        => await _roleRepository.GetAsync(request.RoleId, cancellationToken) is { } role
            ? Result<RoleResponse>.Success(RoleResponse.From(role))
            : Result<RoleResponse>.Failure(RoleErrors.NotFound);
}

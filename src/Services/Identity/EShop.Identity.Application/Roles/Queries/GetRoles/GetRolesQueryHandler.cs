using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Pagination;
using EShop.Identity.Domain.Interfaces;

namespace EShop.Identity.Application.Roles.Queries.GetRoles;

public class GetRolesQueryHandler : IRequestHandler<GetRolesQuery, Result<PagedResult<RoleResponse>>>
{
    private readonly IRoleRepository _roleRepository;

    public GetRolesQueryHandler(IRoleRepository roleRepository)
    {
        _roleRepository = roleRepository;
    }

    public async Task<Result<PagedResult<RoleResponse>>> Handle(
        GetRolesQuery request,
        CancellationToken cancellationToken)
    {
        var pageNumber = request.EffectivePageNumber();
        var pageSize = request.EffectivePageSize();

        var (roles, totalCount) = await _roleRepository.GetPageAsync(pageNumber, pageSize, cancellationToken);

        return Result<PagedResult<RoleResponse>>.Success(
            PagedResult<RoleResponse>.Create(roles.Select(RoleResponse.From).ToList(), pageNumber, pageSize, totalCount));
    }
}

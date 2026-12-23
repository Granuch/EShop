using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Pagination;
using EShop.Identity.Domain.Interfaces;
using FluentValidation;
using MediatR;

namespace EShop.Identity.Application.Roles.Queries.GetRoles;

/// <summary>
/// Lists roles, one page at a time — see <see cref="RolePaging"/>. The controller action this
/// replaced returned an unmaterialised <c>IQueryable</c> over the whole table, so the query executed
/// inside the serializer while the response was being written and had no row limit at all.
/// </summary>
public record GetRolesQuery : IRequest<Result<PagedResult<RoleResponse>>>, IRolePageQuery
{
    public int? PageNumber { get; init; }
    public int? PageSize { get; init; }
}

public class GetRolesQueryValidator : AbstractValidator<GetRolesQuery>
{
    public GetRolesQueryValidator() => RolePaging.Apply(this);
}

public record RoleResponse
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }

    /// <summary>What the role may do, in the vocabulary's own order. All of it for <c>Admin</c>, none for <c>User</c>.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>Opaque. A change of the permissions has to send back the one it is based on.</summary>
    public string Version { get; init; } = string.Empty;

    public static RoleResponse From(RoleDetails role) => new()
    {
        Id = role.Id,
        Name = role.Name,
        Description = role.Description,
        Permissions = role.Permissions,
        Version = role.Version
    };
}

using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Auditing;
using EShop.BuildingBlocks.Application.Behaviors;
using EShop.BuildingBlocks.Application.Caching;
using EShop.Identity.Domain.Interfaces;

namespace EShop.Identity.Application.Roles.Commands.AddUserToRole;

/// <summary>
/// Grants a role, if the caller holds everything it carries and everything the account already holds.
/// </summary>
public record AddUserToRoleCommand : IRequest<Result<Unit>>, ICacheInvalidatingCommand, ITransactionalCommand, IAuditedCommand
{
    string IAuditedCommand.AuditEntityType => "User";

    string? IAuditedCommand.AuditEntityId => UserId;

    public string RoleName { get; init; } = string.Empty;
    public string UserId { get; init; } = string.Empty;

    /// <summary>
    /// Two entries carry the user's roles: the profile, with the permissions they grant (frontend-contracts F-07), and the
    /// role list that new tokens are minted from. <c>CacheInvalidationBehavior</c> removes both after the commit; before
    /// it, a login could put the old roles back for five minutes.
    /// </summary>
    public IEnumerable<string> CacheKeysToInvalidate
        => [$"profile:{UserId}", ICachedUserRolesService.CacheKeyFor(UserId)];
}

using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Auditing;
using EShop.BuildingBlocks.Application.Behaviors;
using EShop.BuildingBlocks.Application.Caching;
using EShop.Identity.Domain.Interfaces;

namespace EShop.Identity.Application.Roles.Commands.RemoveUserFromRole;

/// <summary>
/// Revokes a role, unless the account holds more than the caller or it is the last administrator losing theirs. This is
/// the security-critical direction of the pair: a cached role list that outlives the change keeps the role in every token
/// minted until it expires.
/// </summary>
public record RemoveUserFromRoleCommand : IRequest<Result<Unit>>, ICacheInvalidatingCommand, ITransactionalCommand, IAuditedCommand
{
    string IAuditedCommand.AuditEntityType => "User";

    string? IAuditedCommand.AuditEntityId => UserId;

    public string RoleName { get; init; } = string.Empty;
    public string UserId { get; init; } = string.Empty;

    /// <summary>As in <c>AddUserToRoleCommand</c>: the profile, and the role list tokens are minted from.</summary>
    public IEnumerable<string> CacheKeysToInvalidate
        => [$"profile:{UserId}", ICachedUserRolesService.CacheKeyFor(UserId)];
}

using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Auditing;
using EShop.BuildingBlocks.Application.Behaviors;
using EShop.BuildingBlocks.Application.Caching;

namespace EShop.Identity.Application.Roles.Commands.DeleteRole;

/// <summary>
/// Deletes a role and takes it from everyone who has it. Their cached profiles and role lists go too, or the role would
/// stay in their new tokens until the lists expire.
/// </summary>
public record DeleteRoleCommand : IRequest<Result<Unit>>, ICacheInvalidatingCommand, ITransactionalCommand, IAuditedCommand
{
    string IAuditedCommand.AuditEntityType => "Role";

    string? IAuditedCommand.AuditEntityId => RoleId;

    public string RoleId { get; init; } = string.Empty;

    /// <summary>Empty, because the members are known only to the handler, which adds their keys to the context.</summary>
    public IEnumerable<string> CacheKeysToInvalidate => [];
}

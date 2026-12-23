using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Auditing;
using EShop.BuildingBlocks.Application.Behaviors;
using EShop.BuildingBlocks.Application.Caching;
using EShop.Identity.Application.Roles.Queries.GetRoles;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Domain.Security;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Roles.Commands.SetRolePermissions;

/// <summary>
/// Replaces what a role may do. The caller has to hold everything the role has now <b>and</b> everything it would have
/// after: without the second they could raise their own role, without the first take apart one above them.
/// </summary>
/// <remarks>
/// A member's next access token carries the new set, so it takes effect within the lifetime of a token. Nothing cached
/// holds a token's permissions; only the members' profiles have to go, which the panel shows its sections by.
/// </remarks>
public record SetRolePermissionsCommand
    : IRequest<Result<RolePermissionsChange>>, ICacheInvalidatingCommand, ITransactionalCommand, IAuditedCommand
{
    string IAuditedCommand.AuditEntityType => "Role";

    string? IAuditedCommand.AuditEntityId => RoleId;

    /// <summary>
    /// One item, because only an item can record something the request does not know: the set the role had before.
    /// </summary>
    IReadOnlyList<AuditedItem>? IAuditedCommand.AuditItemsFromResult(object? value)
        => value is RolePermissionsChange change
            ? [new AuditedItem(change.Role.Id, Detail: new
            {
                RoleName = change.Role.Name,
                Before = change.Before,
                After = change.Role.Permissions
            })]
            : null;

    public string RoleId { get; init; } = string.Empty;

    /// <summary>
    /// The complete set. Empty means the role grants nothing. <c>null</c> is refused rather than read as empty, because a
    /// request that misspells the field would otherwise take everything away.
    /// </summary>
    public IReadOnlyList<string>? Permissions { get; init; }

    /// <summary>The version of the role this edit is based on (<see cref="RoleResponse.Version"/>).</summary>
    public string? Version { get; init; }

    /// <summary>Empty, because the members are known only to the handler, which adds their keys to the context.</summary>
    public IEnumerable<string> CacheKeysToInvalidate => [];
}

/// <summary>The role as it is now, and the permissions it had before.</summary>
public sealed record RolePermissionsChange(RoleResponse Role, IReadOnlyList<string> Before);

public class SetRolePermissionsCommandValidator : AbstractValidator<SetRolePermissionsCommand>
{
    public SetRolePermissionsCommandValidator(IPermissionVocabulary vocabulary)
    {
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role ID is required");
        RuleFor(x => x.Permissions).NotNull().WithMessage("Permissions are required. Send an empty list to remove them all");
        RuleFor(x => x.Permissions).MustBeAPermissionSet(vocabulary);
        RuleFor(x => x.Version).NotEmpty().WithMessage("The version of the role you are changing is required");
    }
}

public class SetRolePermissionsCommandHandler
    : IRequestHandler<SetRolePermissionsCommand, Result<RolePermissionsChange>>
{
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IRoleRepository _roleRepository;
    private readonly IUserRepository _userRepository;
    private readonly ICacheInvalidationContext _cacheInvalidation;
    private readonly IAccountChangeGuard _guard;
    private readonly ILogger<SetRolePermissionsCommandHandler> _logger;

    public SetRolePermissionsCommandHandler(
        RoleManager<ApplicationRole> roleManager,
        IRoleRepository roleRepository,
        IUserRepository userRepository,
        ICacheInvalidationContext cacheInvalidation,
        IAccountChangeGuard guard,
        ILogger<SetRolePermissionsCommandHandler> logger)
    {
        _roleManager = roleManager;
        _roleRepository = roleRepository;
        _userRepository = userRepository;
        _cacheInvalidation = cacheInvalidation;
        _guard = guard;
        _logger = logger;
    }

    public async Task<Result<RolePermissionsChange>> Handle(
        SetRolePermissionsCommand request, CancellationToken cancellationToken)
    {
        // First, because it takes the lock: from here to the commit nobody else changes a role or who is in one, so the
        // version read below is still the current one when this is saved.
        var refused = await _guard.CheckRoleAsync(request.RoleId, cancellationToken);

        var role = await _roleManager.FindByIdAsync(request.RoleId);

        if (role is null)
        {
            return Result<RolePermissionsChange>.Failure(RoleErrors.NotFound);
        }

        if (BuiltInRoles.HasFixedPermissions(role.Name))
        {
            return Result<RolePermissionsChange>.Failure(RoleErrors.FixedPermissions);
        }

        refused ??= await _guard.CheckRolePermissionsAsync(request.Permissions!, cancellationToken);

        if (refused is not null)
        {
            return Result<RolePermissionsChange>.Failure(refused);
        }

        if (!string.Equals(request.Version, role.Version, StringComparison.Ordinal))
        {
            return Result<RolePermissionsChange>.Failure(RoleErrors.Changed);
        }

        var before = (await _roleRepository.GetAsync(role.Id, cancellationToken))!.Permissions;
        var after = await _roleRepository.ReplacePermissionsAsync(role, request.Permissions!, cancellationToken);

        _cacheInvalidation.AddKeys(
            (await _userRepository.GetMemberIdsAsync(role.Id, cancellationToken)).Select(userId => $"profile:{userId}"));

        _logger.LogInformation(
            "Role permissions replaced. RoleName={RoleName}, Before={Before}, After={After}",
            after.Name, string.Join(",", before), string.Join(",", after.Permissions));

        return Result<RolePermissionsChange>.Success(new RolePermissionsChange(RoleResponse.From(after), before));
    }
}

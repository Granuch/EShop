using EShop.BuildingBlocks.Application;
using EShop.BuildingBlocks.Application.Pagination;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Application.Roles.Commands.AddUserToRole;
using EShop.Identity.Application.Roles.Commands.CreateRole;
using EShop.Identity.Application.Roles.Commands.DeleteRole;
using EShop.Identity.Application.Roles.Commands.RemoveUserFromRole;
using EShop.Identity.Application.Roles.Commands.SetRolePermissions;
using EShop.Identity.Application.Roles.Commands.UpdateRole;
using EShop.Identity.Application.Roles.Queries.GetRole;
using EShop.Identity.Application.Roles.Queries.GetRoles;
using EShop.Identity.Application.Roles.Queries.GetUsersInRole;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EShop.Identity.API.Controllers;

/// <summary>
/// Admin controller for managing roles.
///
/// Every action is a thin <c>_mediator.Send</c> plus a <c>ProblemForError</c> unwrap, matching
/// the other Identity controllers. It used to call <c>RoleManager</c>/<c>UserManager</c> inline
/// across all eight actions, which meant role mutations bypassed <c>ValidationBehavior</c>,
/// <c>LoggingBehavior</c>, <c>TransactionBehavior</c> **and** <c>CacheInvalidationBehavior</c> —
/// every other write in the service goes through all four. That was the structural reason SEC-02
/// (stale role cache) existed at all, and why its thirteen failure sites were hardcoded string
/// literals rather than <c>Result</c> unwraps.
///
/// The status code is still passed explicitly at every site rather than inferred from the error
/// code — see <see cref="ApiControllerBase"/> for why that contract matters here.
/// </summary>
/// <remarks>
/// <b>Reading needs <c>users.read</c>; changing anything needs <c>roles.manage</c> as well.</b> The attributes on the
/// class and on an action add up, as in <see cref="AdminUsersController"/>, so every write asks for both, and an action
/// added here without an attribute of its own is still not open to every signed-in caller. Such an action would be
/// readable with <c>users.read</c> alone, which is why <c>RoleEndpointsAuthorizationTests</c> lists every endpoint with
/// the exact permissions it asks for.
/// </remarks>
[ApiController]
[Route("api/v1/[controller]")]
[Authorize(Policy = EShopPermissions.UsersRead)]
public class RolesController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public RolesController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Get one page of roles, ordered by name (frontend-contracts F-12).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<RoleResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<RoleResponse>>> GetRoles(
        [FromQuery] int? pageNumber,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetRolesQuery { PageNumber = pageNumber, PageSize = pageSize },
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : ProblemForError(result.Error!, StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// Get role by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(RoleResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RoleResponse>> GetRole(string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetRoleQuery { RoleId = id }, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : ProblemForError(result.Error!, StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Create a new role, with the permissions it starts with
    /// </summary>
    [HttpPost]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(typeof(RoleResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<RoleResponse>> CreateRole(
        [FromBody] CreateRoleCommand command,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(command, cancellationToken);

        if (!result.IsSuccess)
        {
            return ProblemForError(result.Error!, StatusFor(result.Error!.Code));
        }

        return CreatedAtAction(nameof(GetRole), new { id = result.Value!.Id }, result.Value);
    }

    /// <summary>
    /// Change a role's description
    /// </summary>
    [HttpPut("{id}")]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdateRole(
        string id,
        [FromBody] UpdateRoleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new UpdateRoleCommand { RoleId = id, Description = request.Description },
            cancellationToken);

        if (result.IsSuccess)
        {
            return NoContent();
        }

        return ProblemForError(result.Error!, StatusFor(result.Error!.Code));
    }

    /// <summary>
    /// Replace the whole set of permissions of a role
    /// </summary>
    /// <remarks>
    /// The caller has to hold everything the role has now and everything it would have after. <c>version</c> is the one from
    /// the role as the caller read it; if the role has changed since, the answer is 409 and nothing is saved.
    /// </remarks>
    [HttpPut("{id}/permissions")]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(typeof(RoleResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoleResponse>> SetRolePermissions(
        string id,
        [FromBody] SetRolePermissionsRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SetRolePermissionsCommand { RoleId = id, Permissions = request.Permissions, Version = request.Version },
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value!.Role)
            : ProblemForError(result.Error!, StatusFor(result.Error!.Code));
    }

    /// <summary>
    /// Delete a role
    /// </summary>
    [HttpDelete("{id}")]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteRole(string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DeleteRoleCommand { RoleId = id }, cancellationToken);

        if (result.IsSuccess)
        {
            return NoContent();
        }

        return ProblemForError(result.Error!, StatusFor(result.Error!.Code));
    }

    /// <summary>
    /// Get one page of a role's members, ordered by email (frontend-contracts F-12).
    /// </summary>
    [HttpGet("{roleName}/users")]
    [ProducesResponseType(typeof(PagedResult<UserInRoleResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<UserInRoleResponse>>> GetUsersInRole(
        string roleName,
        [FromQuery] int? pageNumber,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetUsersInRoleQuery { RoleName = roleName, PageNumber = pageNumber, PageSize = pageSize },
            cancellationToken);

        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }

        // The paging rules fail validation (400) before the role is looked up (404).
        var status = result.Error is FieldValidationError
            ? StatusCodes.Status400BadRequest
            : StatusCodes.Status404NotFound;

        return ProblemForError(result.Error!, status);
    }

    /// <summary>
    /// Add user to role
    /// </summary>
    [HttpPost("{roleName}/users/{userId}")]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> AddUserToRole(
        string roleName,
        string userId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new AddUserToRoleCommand { RoleName = roleName, UserId = userId },
            cancellationToken);

        if (result.IsSuccess)
        {
            return NoContent();
        }

        return ProblemForError(result.Error!, StatusFor(result.Error!.Code));
    }

    /// <summary>
    /// Remove user from role
    /// </summary>
    [HttpDelete("{roleName}/users/{userId}")]
    [Authorize(Policy = EShopPermissions.RolesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> RemoveUserFromRole(
        string roleName,
        string userId,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new RemoveUserFromRoleCommand { RoleName = roleName, UserId = userId },
            cancellationToken);

        if (result.IsSuccess)
        {
            return NoContent();
        }

        return ProblemForError(result.Error!, StatusFor(result.Error!.Code));
    }

    /// <summary>
    /// For the endpoints that change something. A missing user and a missing role are both 404; the refusals of
    /// <c>IAccountChangeGuard</c> are 403 when they are about the caller and 409 when they are about the last administrator.
    /// An edit of a role that has changed meanwhile is 409 too.
    /// </summary>
    private static int StatusFor(string errorCode) => errorCode switch
    {
        "Role.NotFound" or "User.NotFound" => StatusCodes.Status404NotFound,
        "User.HigherAccess" or "Role.HigherAccess" or "Role.GrantNotAllowed" or "Role.PermissionNotHeld"
            => StatusCodes.Status403Forbidden,
        "User.LastAdministrator" or "Role.Changed" => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest
    };
}

public record UpdateRoleRequest
{
    public string? Description { get; init; }
}

public record SetRolePermissionsRequest
{
    /// <summary>The complete set, not a change to it. An empty list removes every permission.</summary>
    public IReadOnlyList<string>? Permissions { get; init; }

    /// <summary>The <c>version</c> of the role this edit is based on.</summary>
    public string? Version { get; init; }
}

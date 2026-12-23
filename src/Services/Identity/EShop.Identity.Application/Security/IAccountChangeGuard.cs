using EShop.BuildingBlocks.Application;

namespace EShop.Identity.Application.Security;

/// <summary>
/// The rules about who may change whom, asked by every admin command that changes an account, its roles, or a role itself:
/// nobody gives out more than they hold, nobody changes an account or a role that holds more than they do, and an
/// administrator who can sign in always remains.
/// </summary>
/// <remarks>
/// <para>
/// The endpoint policies cannot say any of this. They see that the caller has <c>users.manage</c>, not whose account the
/// request is about, and without these rules that permission is a way to become an administrator.
/// </para>
/// <para>
/// <b>Everything is read from the database, the caller's own rights included.</b> An access token keeps the roles it was
/// issued with until it expires, so an administrator demoted a minute ago could use theirs to take the role back. A caller
/// who may no longer sign in holds nothing here.
/// </para>
/// <para>
/// <b>Ask before loading what the command will change.</b> The first question takes a lock that is held until the
/// transaction ends, so these commands run one at a time and the answer stays true until the change is committed. An entity
/// loaded earlier could already be out of date. It also means the command has to be an <c>ITransactionalCommand</c>.
/// </para>
/// <para>Each check returns the refusal, or <c>null</c> when the change may go ahead.</para>
/// </remarks>
public interface IAccountChangeGuard
{
    /// <summary>
    /// Whether the caller may change this account at all: not if it holds a permission they do not. The account's state
    /// does not matter, so bringing back a deleted administrator is refused like changing a live one. An id that does not
    /// exist passes, and the command answers its own not-found.
    /// </summary>
    Task<Error?> CheckAccountAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Whether the caller holds everything these roles carry, and so may give them to someone.</summary>
    Task<Error?> CheckGrantAsync(IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller may change or delete the role with this id: they manage roles, and hold everything it carries now.
    /// An id that does not exist carries nothing, and the command answers its own not-found.
    /// </summary>
    /// <remarks>
    /// <c>roles.manage</c> is asked again here although the endpoint has asked for it, because the endpoint read it from the
    /// token: whoever lost it a minute ago must not empty or delete roles on their way out.
    /// </remarks>
    Task<Error?> CheckRoleAsync(string roleId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller may make these the permissions of a role: they manage roles, and hold every one of them.
    /// </summary>
    /// <remarks>For an edit, ask <see cref="CheckRoleAsync"/> as well: taking permissions away is limited too.</remarks>
    Task<Error?> CheckRolePermissionsAsync(
        IReadOnlyCollection<string> permissions, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller holds <c>roles.manage</c>. For the one command that puts someone in a role and is guarded by
    /// another permission.
    /// </summary>
    Task<bool> CallerManagesRolesAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether another administrator remains once this account cannot be used any more.</summary>
    Task<Error?> CheckAccountLossAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Whether an administrator remains once this account has lost these roles.</summary>
    Task<Error?> CheckRoleLossAsync(
        string userId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken = default);
}

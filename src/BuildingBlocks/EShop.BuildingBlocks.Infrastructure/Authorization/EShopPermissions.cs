namespace EShop.BuildingBlocks.Infrastructure.Authorization;

/// <summary>
/// The permission vocabulary every admin-facing endpoint authorizes against (decision Q4c).
///
/// <para>
/// A permission names <b>what may be done</b>, not <b>who may do it</b>. That separation is the
/// whole point: <c>RequireRole("Admin")</c> spread across six components means introducing a
/// second operator class later is a change to every endpoint, whereas with permissions it is a
/// change to what Identity stores for a role, and to no code at all.
/// </para>
///
/// <para>
/// <b>The string is the policy name.</b> <c>RequireAuthorization(EShopPermissions.CatalogWrite)</c>
/// resolves the policy that <c>AddEShopPermissionPolicies()</c> registered under the same string,
/// so there is no second table mapping one to the other and nothing to keep in sync. A typo
/// therefore fails loudly at request time with "The AuthorizationPolicy named ... was not found"
/// rather than silently authorizing — but see <c>PermissionPolicyRegistrationTests</c>, which asserts every
/// constant here is registered, so a typo fails at build time instead.
/// </para>
/// </summary>
public static class EShopPermissions
{
    /// <summary>The claim type that carries a permission, one claim for each.</summary>
    /// <remarks>
    /// Identity's <c>TokenService</c> writes it into the access token for every permission of the caller's roles that
    /// <see cref="RolePermissionBundles"/> does not already grant, so an administrator's token has none. The same string
    /// is the type of the rows in Identity's <c>role_claims</c> table: changing it would silently empty every stored role.
    /// </remarks>
    public const string ClaimType = "permission";

    // Catalog
    /// <summary>Read catalog data the public cannot see: drafts, soft-deleted products, stock reports.</summary>
    public const string CatalogRead = "catalog.read";

    /// <summary>Create, change, publish, delete and restore products and categories.</summary>
    public const string CatalogWrite = "catalog.write";

    // Ordering
    /// <summary>List and read any order, not only one's own.</summary>
    public const string OrdersRead = "orders.read";

    /// <summary>
    /// Change any order: ship, deliver, cancel, edit lines and the shipping address, add notes, and create an order for
    /// another user.
    /// </summary>
    public const string OrdersWrite = "orders.write";

    // Payment
    /// <summary>List, export and read any payment and its event history, and read the simulator's settings.</summary>
    public const string PaymentsRead = "payments.read";

    /// <summary>
    /// Record a payment, including an offline one (decision Q6a), settle one through the simulator, replay failed webhooks
    /// and start the payment of another user's order. It does not allow a refund.
    /// </summary>
    public const string PaymentsWrite = "payments.write";

    /// <summary>
    /// Refund a payment. Deliberately separate from <see cref="PaymentsWrite"/>: refunding moves
    /// real money outward and is the one action most worth withholding from a junior operator.
    /// </summary>
    public const string PaymentsRefund = "payments.refund";

    // Identity
    /// <summary>List and read user accounts, their roles and their live sessions.</summary>
    public const string UsersRead = "users.read";

    /// <summary>Create, edit, lock, deactivate, delete and restore user accounts.</summary>
    public const string UsersManage = "users.manage";

    /// <summary>Create and delete roles, and change what they may do and who is in them.</summary>
    public const string RolesManage = "roles.manage";

    // Notification
    /// <summary>Read the notification delivery journal.</summary>
    public const string NotificationsRead = "notifications.read";

    /// <summary>Resend, retry and close notifications, and send template test messages.</summary>
    public const string NotificationsManage = "notifications.manage";

    // Basket
    /// <summary>Read another user's basket. There is deliberately no basket write permission (decision Q7a).</summary>
    public const string BasketsRead = "baskets.read";

    // Cross-cutting
    /// <summary>Read the admin audit trail.</summary>
    public const string AuditRead = "audit.read";

    /// <summary>
    /// Operate the platform: aggregate health, cache invalidation, feature flags, outbox
    /// dead-letter replay, and the read-only settings projection.
    /// </summary>
    public const string SystemManage = "system.manage";

    /// <summary>
    /// Every permission. The registration source for <c>AddEShopPermissionPolicies()</c> and the
    /// definition of the <c>Admin</c> bundle, so a permission added above cannot be forgotten in
    /// either place. The admin panel keeps its own copy, with a text for each, in <c>ui/lib/admin/permissions.ts</c>;
    /// <c>AdminPanelPermissionsTests</c> fails until a new one is there too.
    /// </summary>
    public static readonly IReadOnlyList<string> All =
    [
        CatalogRead,
        CatalogWrite,
        OrdersRead,
        OrdersWrite,
        PaymentsRead,
        PaymentsWrite,
        PaymentsRefund,
        UsersRead,
        UsersManage,
        RolesManage,
        NotificationsRead,
        NotificationsManage,
        BasketsRead,
        AuditRead,
        SystemManage
    ];

    /// <summary>
    /// For each permission that acts on data, the read permission it is useless without: whoever may ship an order has
    /// to be able to open it. A permission that is itself a read, or that names no data to read
    /// (<see cref="SystemManage"/>), has no entry.
    /// </summary>
    /// <remarks>
    /// This is a rule about composing a role, not about authorizing a request. Holding a write permission does
    /// <b>not</b> grant the read one, so a role that has the first without the second is locked out of its own screens.
    /// <see cref="MissingReads"/> finds that before the role is used.
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, string> RequiredRead =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CatalogWrite] = CatalogRead,
            [OrdersWrite] = OrdersRead,
            [PaymentsWrite] = PaymentsRead,
            [PaymentsRefund] = PaymentsRead,
            [UsersManage] = UsersRead,
            [RolesManage] = UsersRead,
            [NotificationsManage] = NotificationsRead
        };

    /// <summary>
    /// The read permissions that <paramref name="permissions"/> needs and does not contain, in the order of
    /// <see cref="All"/> and without duplicates. Empty means the set is complete.
    /// </summary>
    public static IReadOnlyList<string> MissingReads(IEnumerable<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        var held = permissions.ToHashSet(StringComparer.Ordinal);
        var needed = held
            .Where(RequiredRead.ContainsKey)
            .Select(permission => RequiredRead[permission])
            .ToHashSet(StringComparer.Ordinal);

        return All.Where(permission => needed.Contains(permission) && !held.Contains(permission)).ToList();
    }
}

using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Infrastructure.Services;
using EShop.Identity.IntegrationTests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Infrastructure;

/// <summary>
/// A host where roles besides <c>Admin</c> carry permissions. Today no such role exists, and the rules about them must not
/// wait for the first one, so this replaces the only thing that knows what a role may do. Everything else is the real host.
/// </summary>
public class OperatorRolesApiFactory : PostgresIdentityApiFactory
{
    public const string AccountDesk = "AccountDesk";
    public const string SecondAccountDesk = "SecondAccountDesk";
    public const string RoleDesk = "RoleDesk";
    public const string FrontDesk = "FrontDesk";
    public const string OrderReader = "OrderReader";
    public const string Kiosk = "Kiosk";
    public const string Everything = "Everything";

    public static readonly IReadOnlyDictionary<string, string[]> Permissions = new Dictionary<string, string[]>
    {
        [AccountDesk] = [EShopPermissions.UsersRead, EShopPermissions.UsersManage],
        [SecondAccountDesk] = [EShopPermissions.UsersManage, EShopPermissions.UsersRead],
        [RoleDesk] = [EShopPermissions.UsersRead, EShopPermissions.RolesManage, EShopPermissions.OrdersRead],
        [FrontDesk] =
        [
            EShopPermissions.UsersRead, EShopPermissions.UsersManage, EShopPermissions.RolesManage, EShopPermissions.OrdersRead
        ],
        [OrderReader] = [EShopPermissions.OrdersRead],
        [Kiosk] = [EShopPermissions.PaymentsRead, EShopPermissions.PaymentsRefund],
        [Everything] = [.. EShopPermissions.All]
    };

    private OperatorRolesApiFactory(string connectionString) : base(connectionString)
    {
    }

    public static async Task<OperatorRolesApiFactory> CreateAsync(CancellationToken cancellationToken = default)
        => new(await PostgresTestServer.CreateDatabaseAsync(cancellationToken));

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddScoped<IRolePermissionResolver, WithOperatorRoles>();
    }

    private sealed class WithOperatorRoles : IRolePermissionResolver
    {
        private readonly RolePermissionResolver _shipped = new();

        public async Task<IReadOnlyList<string>> GetPermissionsAsync(
            IEnumerable<string> roles, CancellationToken cancellationToken = default)
        {
            var names = roles.ToList();
            var shipped = await _shipped.GetPermissionsAsync(names, cancellationToken);
            var added = names.Where(Permissions.ContainsKey).SelectMany(name => Permissions[name]);
            return [.. shipped.Union(added)];
        }

        public Task<IReadOnlyList<string>> GetAdministratorRolesAsync(CancellationToken cancellationToken = default)
            => _shipped.GetAdministratorRolesAsync(cancellationToken);
    }
}

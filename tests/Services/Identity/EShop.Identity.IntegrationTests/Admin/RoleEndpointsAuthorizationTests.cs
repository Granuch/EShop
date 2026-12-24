using System.Net;
using System.Net.Http.Json;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.IntegrationTests.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HttpMethodMetadata = Microsoft.AspNetCore.Routing.HttpMethodMetadata;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// Who may call which <c>/roles</c> endpoint: <c>users.read</c> to look, and <c>roles.manage</c> on top of it to change
/// anything.
///
/// <para>
/// An administrator and a customer cannot show that: one holds every permission, the other none. So every endpoint is
/// also asked by a caller who holds exactly what it names, and by one who holds everything <b>except</b> one of those
/// permissions. The tokens are signed here, so a caller who is to be refused needs neither a role nor an account made for
/// each such set. One who is to be served is a real account with the same rights in the database, because the rules
/// behind the writes read them there.
/// </para>
///
/// <para>
/// <see cref="RequiredPermissions"/> is the single list everything here uses, and
/// <see cref="EveryRoleEndpoint_IsListedHere_WithItsPermissions"/> checks it against the endpoints the app registered.
/// The read permission sits on the controller, so an action added there inherits it without a line of its own; only this
/// list notices a write that asks for nothing more.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class RoleEndpointsAuthorizationTests : IntegrationTestBase
{
    private static readonly string[] Read = [EShopPermissions.UsersRead];
    private static readonly string[] Write = [EShopPermissions.UsersRead, EShopPermissions.RolesManage];

    private static readonly Dictionary<string, string[]> RequiredPermissions = new(StringComparer.Ordinal)
    {
        ["GET api/v1/Roles"] = Read,
        ["GET api/v1/Roles/{id}"] = Read,
        ["GET api/v1/Roles/{roleName}/users"] = Read,
        ["POST api/v1/Roles"] = Write,
        ["PUT api/v1/Roles/{id}"] = Write,
        ["PUT api/v1/Roles/{id}/permissions"] = Write,
        ["DELETE api/v1/Roles/{id}"] = Write,
        ["POST api/v1/Roles/{roleName}/users/{userId}"] = Write,
        ["DELETE api/v1/Roles/{roleName}/users/{userId}"] = Write
    };

    private static IEnumerable<string> Routes => RequiredPermissions.Keys;

    private static IEnumerable<string> WriteRoutes => RequiredPermissions.Where(r => r.Value == Write).Select(r => r.Key);

    private static IEnumerable<TestCaseData> RoutesWithOnePermissionMissing
        => from route in RequiredPermissions
           from missing in route.Value
           select new TestCaseData(route.Key, missing);

    private const string RoleKeeper = "RoleKeeper";

    private Target _target = null!;
    private string _adminId = null!;
    private string _roleKeeperId = null!;

    [OneTimeSetUp]
    public async Task CreateServedCallersAsync()
    {
        _adminId = (await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, TestUsers.Admin.Email))!;
        await CustomRoles.CreateAsync(Factory.Services, RoleKeeper, Write);
        _roleKeeperId = await CreateTestUserAsync(role: RoleKeeper);
    }

    /// <summary>
    /// A role with one member, and a user outside it, so that every write below would succeed and would show. New for each
    /// test, because the host and its database are shared by the fixture.
    /// </summary>
    [SetUp]
    public async Task SeedTargetAsync()
    {
        var name = $"Matrix_{Guid.NewGuid():N}";
        using var admin = ClientFor(_adminId, roles: [TestUsers.Roles.Admin]);
        using var created = await admin.PostAsJsonAsync("/api/v1/roles", new { Name = name, Description = "before" });
        created.EnsureSuccessStatusCode();
        var role = (await created.Content.ReadFromJsonAsync<RoleDto>())!;

        _target = new Target(
            role.Id,
            name,
            role.Version,
            MemberId: await CreateTestUserAsync(role: name),
            OutsiderId: await CreateTestUserAsync(),
            NewRoleName: $"New_{Guid.NewGuid():N}");
    }

    [TestCaseSource(nameof(Routes))]
    public async Task Anonymous_IsUnauthorized(string route)
    {
        using var anonymous = Factory.CreateClient();

        await AssertRefusedAsync(anonymous, route, HttpStatusCode.Unauthorized);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task ACustomer_IsForbidden(string route)
    {
        using var customer = ClientFor(roles: [TestUsers.Roles.User]);

        await AssertRefusedAsync(customer, route, HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// What finds a permission asked for by mistake: without <c>roles.manage</c> this caller still has
    /// <c>users.manage</c>, and without <c>users.read</c> they still have <c>roles.manage</c>.
    /// </summary>
    [TestCaseSource(nameof(RoutesWithOnePermissionMissing))]
    public async Task ACallerWithEveryPermissionButOneItNeeds_IsForbidden(string route, string missing)
    {
        using var client = ClientFor(permissions: EShopPermissions.All.Where(p => p != missing));

        await AssertRefusedAsync(client, route, HttpStatusCode.Forbidden);
    }

    /// <summary>The operator who may look at accounts and roles, and must not be able to change who holds what.</summary>
    [TestCaseSource(nameof(WriteRoutes))]
    public async Task ACallerWithOnlyUsersRead_ChangesNothing(string route)
    {
        using var reader = ClientFor(roles: ["AccountViewer"], permissions: Read);

        await AssertRefusedAsync(reader, route, HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// The caller a role check refuses: no <c>Admin</c>, only the permissions. The role name has no bundle in the code,
    /// which is how a role made in the admin panel reaches a service.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithOnlyTheNamedPermissions_IsServed(string route)
    {
        using var client = ClientFor(_roleKeeperId, roles: [RoleKeeper], permissions: RequiredPermissions[route]);

        await AssertServedAsync(client, route);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAdmin_IsServed(string route)
    {
        using var admin = ClientFor(_adminId, roles: [TestUsers.Roles.Admin]);

        await AssertServedAsync(admin, route);
    }

    [Test]
    public void EveryRoleEndpoint_IsListedHere_WithItsPermissions()
    {
        var actual = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("api/v1/roles", StringComparison.OrdinalIgnoreCase) == true)
            .ToDictionary(
                e => $"{string.Join('/', e.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)} {e.RoutePattern.RawText}",
                Access,
                StringComparer.Ordinal);

        // The whole list of policies, not "contains": they add up, so one too many refuses a caller the others admit.
        var expected = RequiredPermissions.ToDictionary(r => r.Key, r => string.Join(" and ", r.Value));
        Assert.That(actual, Is.EquivalentTo(expected));
    }

    private static string Access(RouteEndpoint endpoint)
        => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
            ? "anonymous"
            : string.Join(" and ", endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(rule => rule.Roles is not null ? $"role {rule.Roles}" : rule.Policy ?? "signed in"));

    /// <summary>The status code alone would pass if the change was made and only the response reported a refusal.</summary>
    private async Task AssertRefusedAsync(HttpClient client, string route, HttpStatusCode expected)
    {
        var before = await StoredAsync();

        using var response = await SendAsync(client, route);

        Assert.That(response.StatusCode, Is.EqualTo(expected),
            $"{route} needs {string.Join(" and ", RequiredPermissions[route])}");
        Assert.That(await StoredAsync(), Is.EqualTo(before), "a refused request must change nothing");
    }

    private async Task AssertServedAsync(HttpClient client, string route)
    {
        var before = await StoredAsync();

        using var response = await SendAsync(client, route);

        var expected = route switch
        {
            "POST api/v1/Roles" => HttpStatusCode.Created,
            "PUT api/v1/Roles/{id}/permissions" => HttpStatusCode.OK,
            _ when WriteRoutes.Contains(route) => HttpStatusCode.NoContent,
            _ => HttpStatusCode.OK
        };
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());

        // Proves the refusals above: the same request does change what they compare, when it is let through.
        var stored = await StoredAsync();
        Assert.That(stored, WriteRoutes.Contains(route) ? Is.Not.EqualTo(before) : Is.EqualTo(before));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, string route)
    {
        var parts = route.Split(' ', 2);

        // Only the user the request names tells the two membership writes apart: one adds an outsider, one removes a member.
        var userId = parts[0] == "POST" ? _target.OutsiderId : _target.MemberId;
        var path = parts[1]
            .Replace("{id}", _target.RoleId, StringComparison.Ordinal)
            .Replace("{roleName}", _target.RoleName, StringComparison.Ordinal)
            .Replace("{userId}", userId, StringComparison.Ordinal);

        using var request = new HttpRequestMessage(new HttpMethod(parts[0]), $"/{path}");
        request.Content = route switch
        {
            "POST api/v1/Roles" => JsonContent.Create(new { Name = _target.NewRoleName, Description = "new" }),
            "PUT api/v1/Roles/{id}" => JsonContent.Create(new { Description = "after" }),
            "PUT api/v1/Roles/{id}/permissions" => JsonContent.Create(
                new { Permissions = new[] { EShopPermissions.UsersRead }, Version = _target.RoleVersion }),
            _ => null
        };
        return await client.SendAsync(request);
    }

    /// <summary>Everything the requests could change, read from the tables: both roles, what the seeded one may do and who is in it.</summary>
    private async Task<string> StoredAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var roles = await db.Roles.AsNoTracking()
            .Where(r => r.Id == _target.RoleId || r.Name == _target.NewRoleName)
            .OrderBy(r => r.Name)
            .Select(r => $"{r.Name}: {r.Description}")
            .ToListAsync();
        var members = await db.UserRoles.AsNoTracking()
            .Where(m => m.RoleId == _target.RoleId)
            .Select(m => m.UserId)
            .OrderBy(id => id)
            .ToListAsync();
        var permissions = await db.RoleClaims.AsNoTracking()
            .Where(c => c.RoleId == _target.RoleId)
            .Select(c => c.ClaimValue)
            .ToListAsync();

        return $"roles [{string.Join(", ", roles)}], permissions [{string.Join(", ", permissions)}], "
            + $"members [{string.Join(", ", members)}]";
    }

    private HttpClient ClientFor(
        string userId = "matrix-caller", IEnumerable<string>? roles = null, IEnumerable<string>? permissions = null)
        => Factory.CreateOperatorClient(userId, roles, permissions);

    private sealed record Target(
        string RoleId, string RoleName, string RoleVersion, string MemberId, string OutsiderId, string NewRoleName);

    private sealed record RoleDto(string Id, string Name, string Version);
}

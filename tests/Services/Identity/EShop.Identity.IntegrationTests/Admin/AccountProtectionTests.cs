using System.Net;
using System.Net.Http.Json;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.IntegrationTests.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// What an operator may <b>not</b> do with the permissions they have: give out more than they hold, or change an account
/// that holds more than they do. Without these rules <c>users.manage</c> and <c>roles.manage</c> each lead to a full
/// administrator, by creating one, by becoming one, or by taking over the account of one.
///
/// <para>
/// The callers are real accounts whose tokens carry the permission the endpoint asks for, so every refusal here comes
/// from a rule and not from a policy. The rules read the caller's rights from the database, where these accounts hold
/// nothing; <see cref="OperatorRoleTests"/> has the operators whose roles do carry something.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class AccountProtectionTests : IntegrationTestBase
{
    private const string Users = "/api/v1/admin/users";
    private const string Roles = "/api/v1/roles";

    private static readonly string[] AccountManager = [EShopPermissions.UsersRead, EShopPermissions.UsersManage];
    private static readonly string[] RoleManager = [EShopPermissions.UsersRead, EShopPermissions.RolesManage];

    /// <summary>
    /// Every endpoint that changes an existing account, with the permissions its caller needs. The state each one needs to
    /// succeed is arranged by <see cref="ArrangeTargetAsync"/>, so that a request let through would show.
    /// </summary>
    private static readonly Dictionary<string, string[]> AccountWrites = new(StringComparer.Ordinal)
    {
        ["PUT api/v1/admin/users/{id}"] = AccountManager,
        ["PUT api/v1/admin/users/{id}/email"] = AccountManager,
        ["POST api/v1/admin/users/{id}/activate"] = AccountManager,
        ["POST api/v1/admin/users/{id}/deactivate"] = AccountManager,
        ["DELETE api/v1/admin/users/{id}"] = AccountManager,
        ["POST api/v1/admin/users/{id}/restore"] = AccountManager,
        ["POST api/v1/admin/users/{id}/lock"] = AccountManager,
        ["POST api/v1/admin/users/{id}/unlock"] = AccountManager,
        ["POST api/v1/admin/users/{id}/reset-password"] = AccountManager,
        ["POST api/v1/admin/users/{id}/confirm-email"] = AccountManager,
        ["POST api/v1/admin/users/{id}/disable-2fa"] = AccountManager,
        ["POST api/v1/admin/users/{id}/revoke-tokens"] = AccountManager,
        ["PUT api/v1/admin/users/{id}/roles"] = RoleManager,
        ["POST api/v1/Roles/{roleName}/users/{userId}"] = RoleManager,
        ["DELETE api/v1/Roles/{roleName}/users/{userId}"] = RoleManager
    };

    private static IEnumerable<string> AccountWriteRoutes => AccountWrites.Keys;

    #region Giving out more than one holds

    [Test]
    public async Task AnAccountManager_CannotCreateAnAdministrator()
    {
        var email = UniqueEmail();
        using var client = await OperatorAsync(AccountManager);

        using var response = await client.PostAsJsonAsync(Users, NewUser(email, TestUsers.Roles.User, TestUsers.Roles.Admin));

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.GrantNotAllowed");
        Assert.That(await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, email), Is.Null,
            "a refused request must not leave the account behind");
    }

    /// <summary>Who is in a role is what <c>roles.manage</c> is about, whatever the role carries.</summary>
    [Test]
    public async Task AnAccountManager_CannotPutANewAccountInARole()
    {
        var role = await CreateRoleAsync();
        using var client = await OperatorAsync(AccountManager);

        using var response = await client.PostAsJsonAsync(Users, NewUser(UniqueEmail(), role));

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.GrantNotAllowed");
    }

    /// <summary>The three ways to ask for what registration gives, or for less.</summary>
    [TestCase(null)]
    [TestCase("User")]
    [TestCase("")]
    public async Task AnAccountManager_CanCreateAnOrdinaryAccount(string? role)
    {
        using var client = await OperatorAsync(AccountManager);
        string[]? roles = role switch { null => null, "" => [], _ => [role] };

        using var response = await client.PostAsJsonAsync(Users, NewUser(UniqueEmail(), roles));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
    }

    [TestCase("PUT api/v1/admin/users/{id}/roles", true)]
    [TestCase("PUT api/v1/admin/users/{id}/roles", false)]
    [TestCase("POST api/v1/Roles/{roleName}/users/{userId}", true)]
    [TestCase("POST api/v1/Roles/{roleName}/users/{userId}", false)]
    public async Task ARoleManager_CannotMakeAnyoneAnAdministrator(string route, bool themselves)
    {
        var operatorId = await CreateTestUserAsync();
        var targetId = themselves ? operatorId : await CreateTestUserAsync();
        using var client = Factory.CreateOperatorClient(operatorId, permissions: RoleManager);

        using var response = route.StartsWith("PUT", StringComparison.Ordinal)
            ? await client.PutAsJsonAsync($"{Users}/{targetId}/roles", new { roles = new[] { "User", "Admin" } })
            : await client.PostAsync($"{Roles}/Admin/users/{targetId}", null);

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.GrantNotAllowed");
        Assert.That(await RoleNamesAsync(targetId), Is.EqualTo(new[] { "User" }));
    }

    /// <summary>
    /// The access token of someone who has just lost <c>Admin</c> still says so for a few minutes. That is why the caller's
    /// rights come from the database: from the token, they could hand the role straight back to themselves.
    /// </summary>
    [TestCase("demoted")]
    [TestCase("deactivated")]
    [TestCase("locked")]
    public async Task AnAdministratorWhoLostTheirAccess_CannotTakeItBackWithAnOldToken(string how)
    {
        var id = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
        using var admin = await SeededAdminAsync();
        using var client = Factory.CreateOperatorClient(id, roles: [TestUsers.Roles.Admin]);
        using var removed = how switch
        {
            "demoted" => await admin.DeleteAsync($"{Roles}/Admin/users/{id}"),
            "deactivated" => await admin.PostAsync($"{Users}/{id}/deactivate", null),
            _ => await admin.PostAsJsonAsync($"{Users}/{id}/lock", new { until = DateTimeOffset.UtcNow.AddHours(1) })
        };
        removed.EnsureSuccessStatusCode();
        var before = await StoredAsync(id);

        using var response = how switch
        {
            "demoted" => await client.PostAsync($"{Roles}/Admin/users/{id}", null),
            "deactivated" => await client.PostAsync($"{Users}/{id}/activate", null),
            _ => await client.PostAsync($"{Users}/{id}/unlock", null)
        };

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden,
            how == "demoted" ? "Role.GrantNotAllowed" : "User.HigherAccess");
        Assert.That(await StoredAsync(id), Is.EqualTo(before));
    }

    #endregion

    #region Changing an account that holds more

    [TestCaseSource(nameof(AccountWriteRoutes))]
    public async Task AnOperator_CannotChangeAnAdministrator(string route)
    {
        var target = await ArrangeTargetAsync(route, TestUsers.Roles.Admin);
        using var client = await OperatorAsync(AccountWrites[route]);
        var before = await StoredAsync(target.Id);

        using var response = await SendAsync(client, route, target);

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "User.HigherAccess");
        Assert.That(await StoredAsync(target.Id), Is.EqualTo(before), "a refused request must change nothing");
    }

    /// <summary>Proves the refusals above: the same request by the same operator does change an ordinary account.</summary>
    [TestCaseSource(nameof(AccountWriteRoutes))]
    public async Task AnOperator_CanChangeAnOrdinaryAccount(string route)
    {
        var target = await ArrangeTargetAsync(route, TestUsers.Roles.User);
        using var client = await OperatorAsync(AccountWrites[route]);
        var before = await StoredAsync(target.Id);

        using var response = await SendAsync(client, route, target);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());
        Assert.That(await StoredAsync(target.Id), Is.Not.EqualTo(before));
    }

    [TestCaseSource(nameof(AccountWriteRoutes))]
    public async Task AnAdministrator_CanChangeAnotherAdministrator(string route)
    {
        var target = await ArrangeTargetAsync(route, TestUsers.Roles.Admin);
        using var admin = await SeededAdminAsync();
        var before = await StoredAsync(target.Id);

        using var response = await SendAsync(admin, route, target);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());
        Assert.That(await StoredAsync(target.Id), Is.Not.EqualTo(before));
    }

    /// <summary>An endpoint added to either controller has to join the list, and with it the three tests above.</summary>
    [Test]
    public void EveryEndpointThatChangesAnAccount_IsListedHere()
    {
        var actual = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(rule => rule.Policy is EShopPermissions.UsersManage or EShopPermissions.RolesManage))
            .Where(e => e.RoutePattern.Parameters.Any(p => p.Name == "userId")
                || (e.RoutePattern.RawText!.StartsWith("api/v1/admin/users", StringComparison.OrdinalIgnoreCase)
                    && e.RoutePattern.Parameters.Any(p => p.Name == "id")))
            .Select(AdminUserEndpoints.Describe);

        Assert.That(actual, Is.EquivalentTo(AccountWriteRoutes));
    }

    #endregion

    private static string UniqueEmail() => $"protect-{Guid.NewGuid():N}@test.com";

    private static object NewUser(string email, params string[]? roles) => new
    {
        email,
        firstName = "Ada",
        lastName = "Lovelace",
        password = "Created@123456",
        roles
    };

    private async Task<HttpClient> OperatorAsync(IEnumerable<string> permissions)
        => Factory.CreateOperatorClient(await CreateTestUserAsync(), permissions: permissions);

    private async Task<HttpClient> SeededAdminAsync()
        => Factory.CreateOperatorClient(
            (await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, TestUsers.Admin.Email))!,
            roles: [TestUsers.Roles.Admin]);

    private async Task<string> CreateRoleAsync()
    {
        var name = $"Label_{Guid.NewGuid():N}";
        using var admin = await SeededAdminAsync();
        using var response = await admin.PostAsJsonAsync(Roles, new { Name = name });
        response.EnsureSuccessStatusCode();
        return name;
    }

    /// <summary>An account in the state the endpoint needs, plus a role without rights for the membership endpoints.</summary>
    private async Task<Target> ArrangeTargetAsync(string route, string role)
    {
        var id = await CreateTestUserAsync(role: role);
        var label = await CreateRoleAsync();
        await ChangeStoredUserAsync(id, user =>
        {
            user.TwoFactorEnabled = true;
            user.AccessFailedCount = 3;
            user.EmailConfirmed = !route.EndsWith("/confirm-email", StringComparison.Ordinal);
            if (route.EndsWith("/activate", StringComparison.Ordinal)) user.Deactivate();
            if (route.EndsWith("/restore", StringComparison.Ordinal)) user.SoftDelete();
        });
        await AddRefreshTokenAsync(id);
        if (route.StartsWith("DELETE api/v1/Roles", StringComparison.Ordinal))
        {
            await UserManagementHelper.AddRoleAsync(Factory.Services, id, label);
        }

        return new Target(id, label);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route, Target target)
    {
        var parts = route.Split(' ', 2);
        var path = parts[1]
            .Replace("{id}", target.Id, StringComparison.Ordinal)
            .Replace("{userId}", target.Id, StringComparison.Ordinal)
            .Replace("{roleName}", target.Label, StringComparison.Ordinal);

        using var request = new HttpRequestMessage(new HttpMethod(parts[0]), $"/{path}");
        request.Content = route switch
        {
            "PUT api/v1/admin/users/{id}" => JsonContent.Create(new { firstName = "Changed" }),
            "PUT api/v1/admin/users/{id}/email" => JsonContent.Create(new { email = UniqueEmail(), markConfirmed = true }),
            "POST api/v1/admin/users/{id}/lock" => JsonContent.Create(new { until = DateTimeOffset.UtcNow.AddHours(1) }),
            "PUT api/v1/admin/users/{id}/roles" => JsonContent.Create(new { roles = new[] { target.Label } }),
            _ => null
        };
        return await client.SendAsync(request);
    }

    private async Task ChangeStoredUserAsync(string id, Action<Domain.Entities.ApplicationUser> change)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        change(await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == id));
        await db.SaveChangesAsync();
    }

    private async Task AddRefreshTokenAsync(string userId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.RefreshTokens.Add(new Domain.Entities.RefreshTokenEntity
        {
            Id = Guid.NewGuid(),
            TokenHash = $"{Guid.NewGuid():N}{Guid.NewGuid():N}",
            UserId = userId,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        });
        await db.SaveChangesAsync();
    }

    private async Task<string[]> RoleNamesAsync(string userId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return await db.UserRoles.AsNoTracking()
            .Where(m => m.UserId == userId)
            .Join(db.Roles, m => m.RoleId, r => r.Id, (_, r) => r.Name!)
            .OrderBy(name => name)
            .ToArrayAsync();
    }

    /// <summary>
    /// Everything these endpoints can change about one account: the row itself, its roles, its live sessions, and the
    /// messages queued about it, which is all that a password reset leaves behind.
    /// </summary>
    private async Task<string> StoredAsync(string id)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var user = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == id);
        var sessions = await db.RefreshTokens.IgnoreQueryFilters().CountAsync(t => t.UserId == id && t.RevokedAt == null);
        var payloads = await db.OutboxMessages.AsNoTracking().Select(m => m.Payload).ToListAsync();

        return string.Join("; ",
            user.ConcurrencyStamp, user.Email, user.FirstName, user.EmailConfirmed, user.TwoFactorEnabled, user.IsActive,
            user.IsDeleted, user.LockoutEnd, user.AccessFailedCount,
            $"roles {string.Join(',', await RoleNamesAsync(id))}",
            $"sessions {sessions}",
            $"messages {payloads.Count(p => p.Contains(id, StringComparison.Ordinal))}");
    }

    private sealed record Target(string Id, string Label);
}

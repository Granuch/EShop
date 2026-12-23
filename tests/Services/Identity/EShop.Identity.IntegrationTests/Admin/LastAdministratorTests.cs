using System.Net;
using System.Net.Http.Json;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.IntegrationTests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// There is always an administrator who can sign in. Nobody could restore the last one through the API: every endpoint
/// that could needs an administrator to call it.
///
/// <para>
/// Every test starts from a database with one administrator, the seeded one, and is told what else to put in it.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class LastAdministratorTests : IntegrationTestBase
{
    private const string Users = "/api/v1/admin/users";
    private const string Roles = "/api/v1/roles";

    private static readonly string[] WaysToLoseAccess =
        ["no roles", "another role", "removed from Admin", "deactivated", "deleted", "locked"];

    /// <summary>Accounts that are in the role and still cannot sign in, so they do not count as an administrator left.</summary>
    private static readonly string[] UnusableAccounts = ["deactivated", "deleted", "locked", "never set a password"];

    private string _adminId = null!;

    /// <summary>Whatever the test before left behind, so that one failure does not become a row of them.</summary>
    [SetUp]
    public async Task StartWithOneAdministratorAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var admin = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == TestUsers.Admin.Email);
        admin.Restore();
        admin.Activate();
        admin.LockoutEnd = null;
        await db.SaveChangesAsync();
        _adminId = admin.Id;

        var adminRole = await db.Roles.SingleAsync(r => r.Name == TestUsers.Roles.Admin);
        await db.UserRoles.Where(m => m.RoleId == adminRole.Id && m.UserId != _adminId).ExecuteDeleteAsync();
        if (!await db.UserRoles.AnyAsync(m => m.RoleId == adminRole.Id))
        {
            await UserManagementHelper.AddRoleAsync(Factory.Services, _adminId, TestUsers.Roles.Admin);
        }
    }

    [TestCaseSource(nameof(WaysToLoseAccess))]
    public async Task TheOnlyAdministrator_CannotLoseAccess(string how)
    {
        using var admin = AdminClient(_adminId);

        using var response = await TakeAwayAsync(admin, _adminId, how);

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Conflict, "User.LastAdministrator");
        await AssertCanSignInAsAdministratorAsync();
    }

    [TestCaseSource(nameof(UnusableAccounts))]
    public async Task AnAdministratorWhoCannotSignIn_DoesNotCount(string how)
    {
        await CreateUnusableAdministratorAsync(how);
        using var admin = AdminClient(_adminId);

        using var response = await TakeAwayAsync(admin, _adminId, "removed from Admin");

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Conflict, "User.LastAdministrator");
        await AssertCanSignInAsAdministratorAsync();
    }

    /// <summary>Changing the last administrator is not the same as removing them.</summary>
    [Test]
    public async Task TheOnlyAdministrator_CanStillBeGivenAnotherRole()
    {
        using var admin = AdminClient(_adminId);

        using var response = await admin.PutAsJsonAsync($"{Users}/{_adminId}/roles", new { roles = new[] { "Admin", "User" } });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());
    }

    [TestCaseSource(nameof(WaysToLoseAccess))]
    public async Task WithASecondAdministrator_OneMayGo(string how)
    {
        var secondId = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
        using var second = AdminClient(secondId);

        using var response = await TakeAwayAsync(second, secondId, how);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());
        Assert.That(await UsableAdministratorsAsync(), Is.EqualTo(new[] { _adminId }));
    }

    /// <summary>
    /// The case a count alone gets wrong: each request sees the other administrator still there, and both go through. Every
    /// round starts with exactly two administrators, and each takes away their own access, or the other's, at the same
    /// moment, in every combination of ways. One must always be left.
    /// </summary>
    [Test]
    public async Task TwoAdministratorsRemovedAtTheSameMoment_LeaveOne([Values] bool eachOther)
    {
        foreach (var (firstWay, secondWay) in from a in WaysToLoseAccess from b in WaysToLoseAccess select (a, b))
        {
            await StartWithOneAdministratorAsync();
            var firstId = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
            var secondId = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
            await RemoveFromAdminAsync(_adminId);
            using var first = AdminClient(firstId);
            using var second = AdminClient(secondId);

            HttpStatusCode[] statuses;
            try
            {
                var responses = await Task.WhenAll(
                    TakeAwayAsync(first, eachOther ? secondId : firstId, firstWay),
                    TakeAwayAsync(second, eachOther ? firstId : secondId, secondWay));
                statuses = responses.Select(r => r.StatusCode).ToArray();
            }
            finally
            {
                await UserManagementHelper.AddRoleAsync(Factory.Services, _adminId, TestUsers.Roles.Admin);
            }

            var left = (await UsableAdministratorsAsync()).Except([_adminId]);
            Assert.That(left.Count(), Is.EqualTo(1),
                $"'{firstWay}' and '{secondWay}' answered {string.Join(" and ", statuses)}");
            Assert.That(statuses, Has.One.EqualTo(HttpStatusCode.NoContent));
            Assert.That(statuses, Has.One.EqualTo(eachOther ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict));
        }
    }

    private static Task<HttpResponseMessage> TakeAwayAsync(HttpClient client, string userId, string how) => how switch
    {
        "no roles" => client.PutAsJsonAsync($"{Users}/{userId}/roles", new { roles = Array.Empty<string>() }),
        "another role" => client.PutAsJsonAsync($"{Users}/{userId}/roles", new { roles = new[] { "User" } }),
        "removed from Admin" => client.DeleteAsync($"{Roles}/Admin/users/{userId}"),
        "deactivated" => client.PostAsync($"{Users}/{userId}/deactivate", null),
        "deleted" => client.DeleteAsync($"{Users}/{userId}"),
        "locked" => client.PostAsJsonAsync($"{Users}/{userId}/lock", new { until = DateTimeOffset.UtcNow.AddDays(1) }),
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, null)
    };

    private HttpClient AdminClient(string userId) => Factory.CreateOperatorClient(userId, roles: [TestUsers.Roles.Admin]);

    private async Task CreateUnusableAdministratorAsync(string how)
    {
        var id = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == id);
        switch (how)
        {
            case "deactivated": user.Deactivate(); break;
            case "deleted": user.SoftDelete(); break;
            case "locked": user.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1); break;
            default: user.PasswordHash = null; break;
        }

        await db.SaveChangesAsync();
    }

    private async Task RemoveFromAdminAsync(string userId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var adminRole = await db.Roles.SingleAsync(r => r.Name == TestUsers.Roles.Admin);
        await db.UserRoles.Where(m => m.RoleId == adminRole.Id && m.UserId == userId).ExecuteDeleteAsync();
    }

    private async Task<string[]> UsableAdministratorsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTimeOffset.UtcNow;
        return await (
            from user in db.Users
            where user.IsActive && user.PasswordHash != null && (user.LockoutEnd == null || user.LockoutEnd <= now)
            join membership in db.UserRoles on user.Id equals membership.UserId
            join role in db.Roles on membership.RoleId equals role.Id
            where role.Name == TestUsers.Roles.Admin
            select user.Id).ToArrayAsync();
    }

    /// <summary>A real login, since the point is that someone can still get in.</summary>
    private async Task AssertCanSignInAsAdministratorAsync()
    {
        var login = await Client.LoginAsync(TestUsers.Admin.Email, TestUsers.Admin.Password);
        Assert.That(login.User!.Roles, Does.Contain(TestUsers.Roles.Admin));
    }
}

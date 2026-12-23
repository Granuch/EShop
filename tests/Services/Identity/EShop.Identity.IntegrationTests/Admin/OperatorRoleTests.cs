using System.Net;
using System.Net.Http.Json;
using EShop.Identity.Application.Security;
using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Identity.IntegrationTests.Helpers;
using EShop.Identity.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static EShop.Identity.IntegrationTests.Infrastructure.OperatorRolesApiFactory;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// The rules of <see cref="AccountProtectionTests"/> between operators whose roles do carry permissions. An operator works
/// freely with whatever stays inside their own rights, and with nothing beyond them, one permission being enough.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class OperatorRoleTests : IntegrationTestBase
{
    private const string Users = "/api/v1/admin/users";
    private const string Roles = "/api/v1/roles";

    protected override async Task<IdentityApiFactory> CreateFactoryAsync() => await OperatorRolesApiFactory.CreateAsync();

    [OneTimeSetUp]
    public async Task CreateRolesAsync()
    {
        using var admin = await SeededAdminAsync();
        foreach (var name in Permissions.Keys)
        {
            using var response = await admin.PostAsJsonAsync(Roles, new { Name = name });
            response.EnsureSuccessStatusCode();
        }
    }

    [TestCase(OrderReader, true)]
    [TestCase(RoleDesk, true)]
    [TestCase(TestUsers.Roles.User, true)]
    [TestCase(Kiosk, false)]
    [TestCase(AccountDesk, false)]
    [TestCase(Everything, false)]
    [TestCase(TestUsers.Roles.Admin, false)]
    public async Task ARoleManager_GivesOnlyWhatTheyHold(string role, bool allowed)
    {
        var added = await CreateTestUserAsync(role: OrderReader);
        var replaced = await CreateTestUserAsync(role: OrderReader);
        using var client = await OperatorAsync(RoleDesk);

        using var add = role == OrderReader ? null : await client.PostAsync($"{Roles}/{role}/users/{added}", null);
        using var replace = await client.PutAsJsonAsync($"{Users}/{replaced}/roles", new { roles = new[] { OrderReader, role } });

        foreach (var response in new[] { add, replace }.OfType<HttpResponseMessage>())
        {
            await AssertAsync(response, allowed, HttpStatusCode.NoContent, "Role.GrantNotAllowed");
        }
    }

    /// <summary>
    /// A letter that only looks different finds the same role, so it has to find the same permissions: the first letter
    /// here is the Kelvin sign, which Unicode normalization turns into a K.
    /// </summary>
    [Test]
    public async Task ARoleSpelledAnotherWay_IsStillTheSameRole()
    {
        var target = await CreateTestUserAsync();
        using var client = await OperatorAsync(RoleDesk);

        using var response = await client.PostAsync($"{Roles}/{Uri.EscapeDataString("\u212Aiosk")}/users/{target}", null);

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.GrantNotAllowed");
    }

    /// <summary>Creating an account in a role takes both permissions, and everything the role carries.</summary>
    [TestCase(FrontDesk, OrderReader, true)]
    [TestCase(FrontDesk, Kiosk, false)]
    [TestCase(AccountDesk, AccountDesk, false)]
    public async Task ANewAccount_GetsOnlyARoleItsCreatorMayGive(string creator, string role, bool allowed)
    {
        using var client = await OperatorAsync(creator);

        using var response = await client.PostAsJsonAsync(Users, new
        {
            email = $"operator-{Guid.NewGuid():N}@test.com",
            firstName = "Ada",
            lastName = "Lovelace",
            password = "Created@123456",
            roles = new[] { role }
        });

        await AssertAsync(response, allowed, HttpStatusCode.Created, "Role.GrantNotAllowed");
    }

    /// <summary>The last case holds nothing the operator lacks in either role alone, only in both together.</summary>
    [TestCase(true, TestUsers.Roles.User)]
    [TestCase(true, AccountDesk)]
    [TestCase(true, SecondAccountDesk)]
    [TestCase(false, OrderReader)]
    [TestCase(false, FrontDesk)]
    [TestCase(false, AccountDesk, OrderReader)]
    public async Task AnAccountManager_ChangesOnlyAccountsWithinTheirOwnRights(bool allowed, params string[] targetRoles)
    {
        var target = await CreateTestUserAsync(role: targetRoles[0]);
        foreach (var role in targetRoles.Skip(1))
        {
            await UserManagementHelper.AddRoleAsync(Factory.Services, target, role);
        }

        using var client = await OperatorAsync(AccountDesk);

        using var response = await client.PostAsync($"{Users}/{target}/reset-password", null);

        await AssertAsync(response, allowed, HttpStatusCode.NoContent, "User.HigherAccess");
    }

    [Test]
    public async Task AnOperator_CanChangeTheirOwnAccount()
    {
        var id = await CreateTestUserAsync(role: AccountDesk);
        using var client = Factory.CreateOperatorClient(id, permissions: Permissions[AccountDesk]);

        using var response = await client.PutAsJsonAsync($"{Users}/{id}", new { firstName = "Grace" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());
    }

    /// <summary>Deleting a role takes it from everyone who has it, whatever else they hold.</summary>
    [TestCase(Kiosk, false)]
    [TestCase(OrderReader, true)]
    public async Task ARoleManager_DeletesOnlyARoleWithinTheirOwnRights(string name, bool allowed)
    {
        using var admin = await SeededAdminAsync();
        var page = (await admin.GetFromJsonAsync<RolePage>($"{Roles}?pageSize=100"))!;
        var id = page.Items.Single(r => r.Name == name).Id;
        using var client = await OperatorAsync(RoleDesk);

        try
        {
            using var response = await client.DeleteAsync($"{Roles}/{id}");

            await AssertAsync(response, allowed, HttpStatusCode.NoContent, "Role.HigherAccess");
            using var after = await admin.GetAsync($"{Roles}/{id}");
            Assert.That(after.StatusCode, Is.EqualTo(allowed ? HttpStatusCode.NotFound : HttpStatusCode.OK));
        }
        finally
        {
            if (allowed)
            {
                (await admin.PostAsJsonAsync(Roles, new { Name = name })).EnsureSuccessStatusCode();
            }
        }
    }

    /// <summary>
    /// A role with every permission is not an administrator that has to remain, or that may replace one: whoever edits it
    /// could take the permissions away again.
    /// </summary>
    [Test]
    public async Task ARoleThatHappensToHoldEverything_DoesNotReplaceTheLastAdministrator()
    {
        using var client = await OperatorAsync(Everything);
        var admin = await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, TestUsers.Admin.Email);

        using var response = await client.DeleteAsync($"{Roles}/Admin/users/{admin}");

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Conflict, "User.LastAdministrator");
    }

    /// <summary>The lock behind the checks lasts as long as the transaction, so without one they would protect nothing.</summary>
    [Test]
    public void TheChecks_RefuseToRunOutsideATransaction()
    {
        using var scope = Factory.Services.CreateScope();
        var guard = scope.ServiceProvider.GetRequiredService<IAccountChangeGuard>();

        Assert.ThrowsAsync<InvalidOperationException>(() => guard.CheckAccountAsync("anyone"));
    }

    private static async Task AssertAsync(
        HttpResponseMessage response, bool allowed, HttpStatusCode success, string refusal)
    {
        if (allowed)
        {
            Assert.That(response.StatusCode, Is.EqualTo(success), await response.Content.ReadAsStringAsync());
        }
        else
        {
            await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, refusal);
        }
    }

    private async Task<HttpClient> OperatorAsync(string role)
        => Factory.CreateOperatorClient(await CreateTestUserAsync(role: role), permissions: Permissions[role]);

    private async Task<HttpClient> SeededAdminAsync()
        => Factory.CreateOperatorClient(
            (await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, TestUsers.Admin.Email))!,
            roles: [TestUsers.Roles.Admin]);

    private sealed record RolePage(List<RoleDto> Items);

    private sealed record RoleDto(string Id, string Name);
}

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.BuildingBlocks.Infrastructure.Auditing;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.IntegrationTests.Helpers;
using EShop.Identity.IntegrationTests.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// Changing what a role may do. The rule under test: a caller edits a role only when they hold everything it has now
/// <b>and</b> everything it would have after, by their rights in the database. Without it <c>roles.manage</c> would be a way
/// to every other permission.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class RolePermissionEditingTests : IntegrationTestBase
{
    private const string Roles = "/api/v1/roles";
    private const string Password = "Test@123456";

    /// <summary>What the operator in most tests holds.</summary>
    private static readonly string[] DeskSet = ["orders.read", "users.read", "roles.manage"];

    private HttpClient _admin = null!;

    [OneTimeSetUp]
    public async Task SignInAsAdministratorAsync()
        => _admin = Factory.CreateOperatorClient(
            (await UserManagementHelper.GetUserIdByEmailAsync(Factory.Services, TestUsers.Admin.Email))!,
            roles: [TestUsers.Roles.Admin]);

    [OneTimeTearDown]
    public void SignOut() => _admin.Dispose();

    #region What an edit does

    [Test]
    public async Task AnEdit_ReplacesTheWholeSet_AndEveryReadShowsIt()
    {
        var role = await CreateRoleAsync("orders.read", "catalog.read");

        using var response = await SaveAsync(_admin, role, "catalog.write", "catalog.read", "payments.read", "catalog.read");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        var saved = (await response.Content.ReadFromJsonAsync<Role>())!;
        string[] expected = ["catalog.read", "catalog.write", "payments.read"];
        Assert.That(saved.Permissions, Is.EqualTo(expected), "each once, in the vocabulary's order");
        Assert.That(saved.Version, Is.Not.Empty.And.Not.EqualTo(role.Version));

        var read = await ReadAsync(role.Id);
        var listed = (await ListAsync()).Single(r => r.Id == role.Id);
        foreach (var shown in new[] { read, listed })
        {
            Assert.That(shown.Permissions, Is.EqualTo(expected));
            Assert.That(shown.Version, Is.EqualTo(saved.Version), "the next edit can start from any of the three answers");
        }

        Assert.That(await StoredAsync(role.Id), Is.EquivalentTo(expected));
    }

    [Test]
    public async Task TheMembersNextToken_AndTheirProfile_CarryTheNewSet()
    {
        var role = await CreateRoleAsync("orders.read", "audit.read");
        var email = $"member-{Guid.NewGuid():N}@test.com";
        await CreateTestUserAsync(email, Password, role.Name);
        using var member = Factory.CreateClient();
        var before = await member.LoginAsync(email, Password);
        member.SetBearerToken(before.AccessToken);
        Assert.That(InToken(before.AccessToken), Is.EqualTo(new[] { "orders.read", "audit.read" }));
        Assert.That(await ProfilePermissionsAsync(member), Has.Length.EqualTo(2), "fills the profile cache");

        using var response = await SaveAsync(_admin, role, "orders.read", "orders.write");
        response.EnsureSuccessStatusCode();

        string[] expected = ["orders.read", "orders.write"];
        Assert.That(await ProfilePermissionsAsync(member), Is.EqualTo(expected), "at once, by the token they already have");
        using var refresh = await member.PostAsJsonAsync(
            "/api/v1/auth/refresh-token", new RefreshTokenRequest { RefreshToken = before.RefreshToken });
        Assert.That(InToken((await refresh.Content.ReadFromJsonAsync<RefreshTokenResponse>())!.AccessToken), Is.EqualTo(expected));
        Assert.That(InToken((await member.LoginAsync(email, Password)).AccessToken), Is.EqualTo(expected));
    }

    [Test]
    public async Task AnEmptySet_TakesEverythingAway()
    {
        var role = await CreateRoleAsync("orders.read");

        using var response = await SaveAsync(_admin, role);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(await StoredAsync(role.Id), Is.Empty);
    }

    /// <summary>It was never shown to whoever saves, and it must not start to count if the vocabulary gets that name.</summary>
    [Test]
    public async Task AStoredValueThatIsNotAPermission_IsNotShown_AndDoesNotSurviveAnEdit()
    {
        var name = NewName();
        await CustomRoles.CreateAsync(Factory.Services, name, "orders.fly", "orders.read");
        var role = await FindAsync(name);
        Assert.That(role.Permissions, Is.EqualTo(new[] { "orders.read" }));

        using var response = await SaveAsync(_admin, role, "orders.read", "audit.read");

        response.EnsureSuccessStatusCode();
        Assert.That(await StoredAsync(role.Id), Is.EquivalentTo(new[] { "orders.read", "audit.read" }));
    }

    [Test]
    public async Task TheBuiltInRoles_ShowWhatTheyReallyGrant()
    {
        var roles = await ListAsync();

        Assert.That(roles.Single(r => r.Name == "Admin").Permissions, Is.EqualTo(EShopPermissions.All));
        Assert.That(roles.Single(r => r.Name == "User").Permissions, Is.Empty);
        Assert.That(roles.Single(r => r.Name == "CatalogManager").Permissions, Is.EqualTo(new[] { "catalog.read", "catalog.write" }));
        Assert.That(roles.Select(r => r.Version), Has.All.Not.Empty);
    }

    [TestCase("CatalogManager")]
    [TestCase("OrderManager")]
    [TestCase("Support")]
    public async Task AnOperatorRole_CanBeEdited(string name)
    {
        var role = await FindAsync(name);

        using var changed = await SaveAsync(_admin, role, [.. role.Permissions, "audit.read"]);

        Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await changed.Content.ReadAsStringAsync());
        using var back = await SaveAsync(_admin, (await changed.Content.ReadFromJsonAsync<Role>())!, role.Permissions);
        back.EnsureSuccessStatusCode();
    }

    #endregion

    #region Refused for everyone

    [TestCase("permissions", "'orders.fly'", "orders.fly", "orders.read")]
    [TestCase("permissions", "'Orders.Read'", "Orders.Read")]
    [TestCase("permissions", "''", "")]
    [TestCase("permissions", "orders.read", "orders.write")]
    [TestCase("permissions", "payments.read", "payments.refund", "catalog.read")]
    [TestCase("permissions", "users.read", "roles.manage")]
    public async Task ASetThatMakesNoSense_IsRefused_ForAnEditAndForANewRole(
        string field, string mentioned, params string[] permissions)
    {
        var role = await CreateRoleAsync("audit.read");
        var name = NewName();

        using var edit = await SaveAsync(_admin, role, permissions);
        using var create = await _admin.PostAsJsonAsync(Roles, new { name, permissions });

        foreach (var response in new[] { edit, create })
        {
            await ProblemReader.AssertProblemAsync(response, HttpStatusCode.BadRequest, "ValidationError");
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(problem.RootElement.GetProperty("errors").GetProperty(field)[0].GetString(), Does.Contain(mentioned));
        }

        await AssertUnchangedAsync(role);
        Assert.That((await ListAsync()).Select(r => r.Name), Does.Not.Contain(name));
    }

    /// <summary>A request that misspells a field must not read as "take everything away" or as "overwrite whatever is there".</summary>
    [TestCase("""{"version":"VERSION"}""", "permissions")]
    [TestCase("""{"version":"VERSION","permissions":null}""", "permissions")]
    [TestCase("""{"version":"VERSION","permission":["orders.read"]}""", "permissions")]
    [TestCase("""{"permissions":["orders.read"]}""", "version")]
    [TestCase("""{"permissions":["orders.read"],"version":""}""", "version")]
    public async Task AnIncompleteRequest_IsRefused(string body, string field)
    {
        var role = await CreateRoleAsync("audit.read");
        using var content = new StringContent(
            body.Replace("VERSION", role.Version, StringComparison.Ordinal), System.Text.Encoding.UTF8, "application/json");

        using var response = await _admin.PutAsync($"{Roles}/{role.Id}/permissions", content);

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.BadRequest, "ValidationError");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _), Is.True);
        await AssertUnchangedAsync(role);
    }

    [TestCase("Admin")]
    [TestCase("User")]
    public async Task TheTwoRolesWithFixedPermissions_CannotBeEdited(string name)
    {
        var role = await FindAsync(name);

        using var response = await SaveAsync(_admin, role, "orders.read");

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Role.FixedPermissions");
        Assert.That(await StoredAsync(role.Id), Is.Empty);
    }

    [Test]
    public async Task AnUnknownRole_IsNotFound()
    {
        using var response = await SaveAsync(_admin, new Role("no-such-role", "", null, "any", []), "orders.read");

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.NotFound, "Role.NotFound");
    }

    #endregion

    #region Raising one's own rights

    /// <summary>
    /// The operator holds <see cref="DeskSet"/>. The role is somebody else's here; the next test edits the operator's own.
    /// </summary>
    [TestCase(null, new[] { "orders.read" }, new[] { "orders.read", "users.read" })]
    [TestCase(null, new[] { "orders.read" }, new string[0])]
    [TestCase(null, new string[0], new[] { "orders.read", "users.read", "roles.manage" })]
    [TestCase("Role.PermissionNotHeld", new[] { "orders.read" }, new[] { "orders.read", "orders.write" })]
    [TestCase("Role.PermissionNotHeld", new string[0], new[] { "audit.read" })]
    [TestCase("Role.HigherAccess", new[] { "orders.read", "audit.read" }, new[] { "orders.read" })]
    [TestCase("Role.HigherAccess", new[] { "audit.read" }, new string[0])]
    [TestCase("Role.HigherAccess", new[] { "audit.read" }, new[] { "audit.read" })]
    public async Task AnOperator_EditsOnlyWithinTheirOwnRights(string? refusal, string[] now, string[] after)
    {
        var role = await CreateRoleAsync(now);
        using var desk = await OperatorAsync(await CreateRoleAsync(DeskSet));

        using var response = await SaveAsync(desk, role, after);

        if (refusal is null)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            Assert.That(await StoredAsync(role.Id), Is.EquivalentTo(after));
        }
        else
        {
            await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, refusal);
            await AssertUnchangedAsync(role);
        }
    }

    [Test]
    public async Task AnOperator_CannotAddARightToTheirOwnRole_OnlyGiveSomeUp()
    {
        var own = await CreateRoleAsync(DeskSet);
        using var desk = await OperatorAsync(own);

        foreach (var wanted in EShopPermissions.All.Except(DeskSet))
        {
            string[] set = [.. DeskSet, .. EShopPermissions.MissingReads([wanted]), wanted];
            using var raised = await SaveAsync(desk, own, set);
            await ProblemReader.AssertProblemAsync(raised, HttpStatusCode.Forbidden, "Role.PermissionNotHeld");
        }

        await AssertUnchangedAsync(own);

        using var lowered = await SaveAsync(desk, own, "users.read", "roles.manage");
        Assert.That(lowered.StatusCode, Is.EqualTo(HttpStatusCode.OK), await lowered.Content.ReadAsStringAsync());

        // Their token still says orders.read, and it is not theirs any more.
        using var takenBack = await SaveAsync(desk, (await lowered.Content.ReadFromJsonAsync<Role>())!, DeskSet);
        await ProblemReader.AssertProblemAsync(takenBack, HttpStatusCode.Forbidden, "Role.PermissionNotHeld");
    }

    [TestCase(true, "orders.read")]
    [TestCase(true)]
    [TestCase(false, "orders.read", "audit.read")]
    [TestCase(false, "orders.read", "orders.write")]
    public async Task ANewRole_HoldsOnlyWhatItsCreatorDoes(bool allowed, params string[] permissions)
    {
        using var desk = await OperatorAsync(await CreateRoleAsync(DeskSet));
        var name = NewName();

        using var response = await desk.PostAsJsonAsync(Roles, new { name, permissions });

        if (allowed)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
            var created = (await response.Content.ReadFromJsonAsync<Role>())!;
            Assert.That(created.Permissions, Is.EqualTo(permissions));
            Assert.That(created, Is.EqualTo(await ReadAsync(created.Id)).Using<Role>(SameRole), "it can be edited straight away");
        }
        else
        {
            await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.PermissionNotHeld");
            Assert.That((await ListAsync()).Select(r => r.Name), Does.Not.Contain(name));
        }
    }

    /// <summary>
    /// The token of someone who has just lost their rights still opens the endpoints. It must not let them give anything
    /// out, nor empty, rename or delete roles on their way out.
    /// </summary>
    [TestCase("lost the role")]
    [TestCase("kept another role")]
    [TestCase("deactivated")]
    [TestCase("locked")]
    public async Task SomeoneWhoLostTheirRights_ChangesNoRoleWithAnOldToken(string how)
    {
        var id = await CreateTestUserAsync(role: TestUsers.Roles.Admin);
        using var client = Factory.CreateOperatorClient(id, roles: [TestUsers.Roles.Admin]);
        var target = await CreateRoleAsync("orders.read");
        using var removed = how switch
        {
            "lost the role" => await _admin.DeleteAsync($"{Roles}/Admin/users/{id}"),
            "kept another role" => await _admin.PutAsJsonAsync(
                $"/api/v1/admin/users/{id}/roles", new { roles = new[] { target.Name } }),
            "deactivated" => await _admin.PostAsync($"/api/v1/admin/users/{id}/deactivate", null),
            _ => await _admin.PostAsJsonAsync(
                $"/api/v1/admin/users/{id}/lock", new { until = DateTimeOffset.UtcNow.AddHours(1) })
        };
        removed.EnsureSuccessStatusCode();
        var name = NewName();

        using var emptied = await SaveAsync(client, target);
        using var described = await client.PutAsJsonAsync($"{Roles}/{target.Id}", new { description = "changed" });
        using var deleted = await client.DeleteAsync($"{Roles}/{target.Id}");
        using var created = await client.PostAsJsonAsync(Roles, new { name, permissions = new[] { "orders.read" } });

        await ProblemReader.AssertProblemAsync(emptied, HttpStatusCode.Forbidden, "Role.HigherAccess");
        await ProblemReader.AssertProblemAsync(described, HttpStatusCode.Forbidden, "Role.HigherAccess");
        await ProblemReader.AssertProblemAsync(deleted, HttpStatusCode.Forbidden, "Role.HigherAccess");
        await ProblemReader.AssertProblemAsync(created, HttpStatusCode.Forbidden, "Role.PermissionNotHeld");
        await AssertUnchangedAsync(target);
        Assert.That((await ListAsync()).Select(r => r.Name), Does.Not.Contain(name));
    }

    [Test]
    public async Task ARoleAboveTheCaller_KeepsItsDescriptionToo()
    {
        var role = await CreateRoleAsync("audit.read");
        using var desk = await OperatorAsync(await CreateRoleAsync(DeskSet));

        using var response = await desk.PutAsJsonAsync($"{Roles}/{role.Id}", new { description = "harmless" });

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Role.HigherAccess");
        await AssertUnchangedAsync(role);
    }

    /// <summary>
    /// No sequence of steps, not only no single one: three operators with different rights create, edit, give, take and
    /// delete roles at random. Whoever has a permission after a step that they did not have before it got it from a caller
    /// who held it. The seed is fixed, so a failure can be repeated.
    /// </summary>
    [Test]
    public async Task NoSequenceOfSteps_GivesAnyoneAPermissionItsCallerDidNotHold()
    {
        var world = await CreateWorldAsync();
        var random = new Random(20261223);
        var succeeded = new Dictionary<string, int>();
        var refused = 0;

        for (var step = 0; step < 250; step++)
        {
            var caller = random.Next(world.Operators.Count);
            var before = await world.RightsAsync();

            var (what, status) = await world.StepAsync(random, caller);

            var after = await world.RightsAsync();
            foreach (var userId in after.Keys)
            {
                var gained = after[userId].Except(before[userId]).ToList();
                Assert.That(gained, Is.SubsetOf(before[world.Operators[caller].Id]), $"step {step}: {what}");
            }

            Assert.That((int)status, Is.LessThan(500), $"step {step}: {what}");
            if ((int)status < 300)
            {
                var kind = what.Split(' ')[0];
                succeeded[kind] = succeeded.GetValueOrDefault(kind) + 1;
            }
            else if (status == HttpStatusCode.Forbidden)
            {
                refused++;
            }
        }

        // A walk in which nothing happened, or nothing was refused, would prove nothing.
        Assert.That(succeeded.Keys, Is.EquivalentTo(new[] { "create", "edit", "give", "take", "delete" }));
        Assert.That(refused, Is.GreaterThan(20));
    }

    /// <summary>
    /// The same steps, several at a time. Which caller did what cannot be told apart then, so the rule is weaker: nobody
    /// ever holds a permission that none of the three operators had at the start, although roles that carry one exist.
    /// </summary>
    [Test]
    public async Task StepsAtTheSameMoment_BringInNoPermissionFromOutside()
    {
        var world = await CreateWorldAsync();
        var random = new Random(12);
        var start = (await world.RightsAsync()).Values.SelectMany(rights => rights).ToHashSet();
        Assert.That(start, Does.Not.Contain("audit.read"));

        for (var round = 0; round < 30; round++)
        {
            var steps = Enumerable.Range(0, 6)
                .Select(i => world.StepAsync(new Random(random.Next()), i % world.Operators.Count));
            var results = await Task.WhenAll(steps);

            Assert.That(results.Select(r => (int)r.Status), Has.All.LessThan(500), string.Join("; ", results));
            Assert.That((await world.RightsAsync()).Values.SelectMany(rights => rights).Distinct(), Is.SubsetOf(start));
        }
    }

    #endregion

    #region Two at once

    /// <summary>
    /// Both editors read the role and save at the same moment. The two sets differ in every permission, so a mixture would
    /// show. The second case is a role whose row has no concurrency stamp, which the column allows.
    /// </summary>
    [Test]
    public async Task TwoEditorsAtTheSameMoment_OneWins_AndTheOtherIsTold([Values] bool stamped)
    {
        string[] first = ["orders.read", "orders.write", "audit.read"];
        string[] second = ["catalog.read", "catalog.write", "baskets.read"];

        for (var round = 0; round < 15; round++)
        {
            var role = await CreateRoleAsync("payments.read");
            if (!stamped)
            {
                await RemoveStampAsync(role.Id);
                role = await ReadAsync(role.Id);
            }

            var responses = await Task.WhenAll(SaveAsync(_admin, role, first), SaveAsync(_admin, role, second));

            var winner = responses[0].StatusCode == HttpStatusCode.OK ? 0 : 1;
            Assert.That(responses[winner].StatusCode, Is.EqualTo(HttpStatusCode.OK));
            await ProblemReader.AssertProblemAsync(responses[1 - winner], HttpStatusCode.Conflict, "Role.Changed");
            Assert.That(await StoredAsync(role.Id), Is.EquivalentTo(winner == 0 ? first : second));
        }
    }

    /// <summary>The usual case: the second editor opened the page before the first saved, and saves a minute later.</summary>
    [Test]
    public async Task AnEditBasedOnAnOlderState_IsRefused_UntilTheRoleIsReadAgain()
    {
        var opened = await CreateRoleAsync("orders.read");
        using var first = await SaveAsync(_admin, opened, "orders.read", "orders.write");
        first.EnsureSuccessStatusCode();

        using var late = await SaveAsync(_admin, opened, "orders.read", "audit.read");

        await ProblemReader.AssertProblemAsync(late, HttpStatusCode.Conflict, "Role.Changed");
        Assert.That(await StoredAsync(opened.Id), Is.EquivalentTo(new[] { "orders.read", "orders.write" }));

        using var again = await SaveAsync(_admin, await ReadAsync(opened.Id), "orders.read", "audit.read");
        Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>All of these write the role's row, and the later one used to answer 500 when it met another's change.</summary>
    [TestCase("described")]
    [TestCase("deleted")]
    public async Task AnEdit_AndAnotherChangeOfTheRole_AtTheSameMoment_BothGetAnAnswer(string other)
    {
        for (var round = 0; round < 15; round++)
        {
            var role = await CreateRoleAsync("orders.read");

            var responses = await Task.WhenAll(
                SaveAsync(_admin, role, "audit.read"),
                other == "deleted"
                    ? _admin.DeleteAsync($"{Roles}/{role.Id}")
                    : _admin.PutAsJsonAsync($"{Roles}/{role.Id}", new { description = "after" }));

            Assert.That(responses[1].StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await responses[1].Content.ReadAsStringAsync());
            Assert.That(responses[0].StatusCode, Is.AnyOf(
                HttpStatusCode.OK, other == "deleted" ? HttpStatusCode.NotFound : HttpStatusCode.Conflict));
        }
    }

    [Test]
    public async Task TwoNewRolesWithTheSameName_AtTheSameMoment_AreOneRole()
    {
        for (var round = 0; round < 10; round++)
        {
            var name = NewName();

            var responses = await Task.WhenAll(
                _admin.PostAsJsonAsync(Roles, new { name, permissions = new[] { "orders.read" } }),
                _admin.PostAsJsonAsync(Roles, new { name, permissions = new[] { "audit.read" } }));

            Assert.That(responses.Select(r => r.StatusCode),
                Is.EquivalentTo(new[] { HttpStatusCode.Created, HttpStatusCode.BadRequest }));
            Assert.That((await FindAsync(name)).Permissions, Has.Length.EqualTo(1));
        }
    }

    #endregion

    #region The audit trail

    [Test]
    public async Task TheAuditTrail_ShowsTheSetBeforeAndAfter()
    {
        var role = await CreateRoleAsync("orders.read", "audit.read");
        using var saved = await SaveAsync(_admin, role, "orders.read", "orders.write");
        saved.EnsureSuccessStatusCode();
        using var late = await SaveAsync(_admin, role);

        var rows = (await _admin.GetFromJsonAsync<AuditLogPageDto>(
            $"/api/v1/admin/audit?entityType=Role&entityId={role.Id}"))!.Items;

        var created = rows.Single(r => r.Action == "CreateRole");
        Assert.That(Set(created, "permissions"), Is.EqualTo(new[] { "orders.read", "audit.read" }));

        var change = rows.Single(r => r is { Action: "SetRolePermissions", Outcome: "Succeeded" });
        Assert.That(Set(change, "before"), Is.EqualTo(new[] { "orders.read", "audit.read" }));
        Assert.That(Set(change, "after"), Is.EqualTo(new[] { "orders.read", "orders.write" }));

        var refusal = rows.Single(r => r is { Action: "SetRolePermissions", Outcome: "Rejected" });
        Assert.That(refusal.ErrorCode, Is.EqualTo("Role.Changed"));
        Assert.That(Set(refusal, "permissions"), Is.Empty, "what was asked for");
    }

    private static string?[] Set(AuditLogEntryDto row, string property)
    {
        using var payload = JsonDocument.Parse(row.PayloadJson!);
        return payload.RootElement.GetProperty(property).EnumerateArray().Select(value => value.GetString()).ToArray();
    }

    #endregion

    private static string NewName() => $"Role_{Guid.NewGuid():N}";

    private async Task<Role> CreateRoleAsync(params string[] permissions)
    {
        using var response = await _admin.PostAsJsonAsync(Roles, new { name = NewName(), description = "before", permissions });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Role>())!;
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Role role, params string[] permissions)
        => client.PutAsJsonAsync($"{Roles}/{role.Id}/permissions", new { permissions, version = role.Version });

    private async Task<Role> ReadAsync(string id) => (await _admin.GetFromJsonAsync<Role>($"{Roles}/{id}"))!;

    private async Task<Role> FindAsync(string name) => (await ListAsync()).Single(r => r.Name == name);

    /// <summary>All pages: this fixture makes more roles than one page holds.</summary>
    private async Task<List<Role>> ListAsync()
    {
        var all = new List<Role>();
        for (var number = 1; ; number++)
        {
            var page = (await _admin.GetFromJsonAsync<RolePage>($"{Roles}?pageSize=100&pageNumber={number}"))!;
            all.AddRange(page.Items);
            if (!page.HasNextPage)
            {
                return all;
            }
        }
    }

    /// <summary>Signed in for real, so the token and the database agree on what the operator holds.</summary>
    private async Task<HttpClient> OperatorAsync(Role role)
    {
        var email = $"operator-{Guid.NewGuid():N}@test.com";
        await CreateTestUserAsync(email, Password, role.Name);
        var client = Factory.CreateClient();
        client.SetBearerToken(await client.GetAccessTokenAsync(email, Password));
        return client;
    }

    private async Task AssertUnchangedAsync(Role role)
        => Assert.That(await ReadAsync(role.Id), Is.EqualTo(role).Using<Role>(SameRole), "a refused request must change nothing");

    private static bool SameRole(Role a, Role b)
        => (a.Id, a.Name, a.Description, a.Version) == (b.Id, b.Name, b.Description, b.Version)
            && a.Permissions.SequenceEqual(b.Permissions);

    private async Task<List<string?>> StoredAsync(string roleId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return await db.RoleClaims.AsNoTracking().Where(c => c.RoleId == roleId).Select(c => c.ClaimValue).ToListAsync();
    }

    private async Task RemoveStampAsync(string roleId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.Roles.Where(r => r.Id == roleId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ConcurrencyStamp, (string?)null));
    }

    private static async Task<string[]> ProfilePermissionsAsync(HttpClient client)
        => [.. (await client.GetFromJsonAsync<UserProfileResponse>("/api/v1/account/profile"))!.Permissions];

    private static string[] InToken(string accessToken)
        => new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Claims
            .Where(claim => claim.Type == EShopPermissions.ClaimType)
            .Select(claim => claim.Value)
            .ToArray();

    /// <summary>
    /// Three operators who may all manage roles and otherwise hold different things, two customers, and a few roles to
    /// start from, one of them with a permission that none of the operators has.
    /// </summary>
    private async Task<World> CreateWorldAsync()
    {
        string[][] sets =
        [
            ["users.read", "roles.manage", "orders.read"],
            ["users.read", "roles.manage", "catalog.read", "catalog.write"],
            ["users.read", "roles.manage", "orders.read", "payments.read"]
        ];
        var operators = new List<(string Id, HttpClient Client)>();
        var roles = new List<string>();
        foreach (var set in sets)
        {
            var role = await CreateRoleAsync(set);
            var id = await CreateTestUserAsync(role: role.Name);

            // The token is one that opens every endpoint, whatever happens to the role: only the rules are left to refuse.
            operators.Add((id, Factory.CreateOperatorClient(id, permissions: ["users.read", "roles.manage"])));
            roles.Add(role.Name);
        }

        roles.Add((await CreateRoleAsync("audit.read")).Name);
        roles.Add((await CreateRoleAsync()).Name);
        string[] users = [.. operators.Select(o => o.Id), await CreateTestUserAsync(), await CreateTestUserAsync()];
        return new World(this, operators, roles, users);
    }

    private sealed class World(
        RolePermissionEditingTests test, List<(string Id, HttpClient Client)> operators, List<string> roles, string[] users)
    {
        private static readonly string[] Pool =
            ["users.read", "roles.manage", "orders.read", "catalog.read", "catalog.write", "payments.read", "audit.read"];

        public IReadOnlyList<(string Id, HttpClient Client)> Operators => operators;

        public async Task<Dictionary<string, string[]>> RightsAsync()
        {
            using var scope = test.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var rows = await db.UserRoles.AsNoTracking()
                .Where(m => users.Contains(m.UserId))
                .Join(db.RoleClaims, m => m.RoleId, c => c.RoleId, (m, c) => new { m.UserId, c.ClaimValue })
                .ToListAsync();
            return users.ToDictionary(
                id => id, id => rows.Where(r => r.UserId == id).Select(r => r.ClaimValue!).Distinct().ToArray());
        }

        public async Task<(string What, HttpStatusCode Status)> StepAsync(Random random, int caller)
        {
            var client = operators[caller].Client;
            var user = users[random.Next(users.Length)];
            string role;
            lock (roles)
            {
                role = roles[random.Next(roles.Count)];
            }

            var picked = Pool.Where(_ => random.Next(4) == 0).ToList();
            string[] set = [.. picked, .. EShopPermissions.MissingReads(picked)];

            switch (random.Next(12))
            {
                case < 2:
                {
                    var name = NewName();
                    using var response = await client.PostAsJsonAsync(Roles, new { name, permissions = set });
                    if (response.IsSuccessStatusCode)
                    {
                        lock (roles) { roles.Add(name); }
                    }

                    return ($"create by {caller}: {string.Join(",", set)}", response.StatusCode);
                }
                case < 6:
                {
                    var current = (await test.ListAsync()).SingleOrDefault(r => r.Name == role);
                    if (current is null)
                    {
                        return ("nothing", HttpStatusCode.NotFound);
                    }

                    using var response = await SaveAsync(client, current, set);
                    return ($"edit by {caller}: {role} to {string.Join(",", set)}", response.StatusCode);
                }
                case < 9:
                {
                    using var response = await client.PostAsync($"{Roles}/{role}/users/{user}", null);
                    return ($"give by {caller}: {role} to {user}", response.StatusCode);
                }
                case < 11:
                {
                    using var response = await client.DeleteAsync($"{Roles}/{role}/users/{user}");
                    return ($"take by {caller}: {role} from {user}", response.StatusCode);
                }
                default:
                {
                    var current = (await test.ListAsync()).SingleOrDefault(r => r.Name == role);

                    // The first three are the operators' own; without them the walk would soon have nobody left to act.
                    if (current is null || roles.IndexOf(role) < 3)
                    {
                        return ("nothing", HttpStatusCode.NotFound);
                    }

                    using var response = await client.DeleteAsync($"{Roles}/{current.Id}");
                    if (response.IsSuccessStatusCode)
                    {
                        lock (roles) { roles.Remove(role); }
                    }

                    return ($"delete by {caller}: {role}", response.StatusCode);
                }
            }
        }
    }

    private sealed record Role(string Id, string Name, string? Description, string Version, string[] Permissions);

    private sealed record RolePage(List<Role> Items, bool HasNextPage);
}

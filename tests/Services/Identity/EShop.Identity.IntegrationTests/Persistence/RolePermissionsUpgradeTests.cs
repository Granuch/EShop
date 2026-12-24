using System.IdentityModel.Tokens.Jwt;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Identity.IntegrationTests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace EShop.Identity.IntegrationTests.Persistence;

/// <summary>
/// What happens to a database that has been in use since before roles held permissions. The migration and the seeding run
/// by themselves when Identity starts, in production too, so both are tried here on such a database, by starting the
/// service on it.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class RolePermissionsUpgradeTests
{
    private const string BeforeThisChange = "20260922103850_AddAuditLog";
    private const string Password = "Test@123456";

    private string _connectionString = null!;

    [SetUp]
    public async Task CreateOldDatabaseAsync()
    {
        _connectionString = await PostgresTestServer.CreateEmptyDatabaseAsync();
        await using var db = Context();
        await db.GetService<IMigrator>().MigrateAsync(BeforeThisChange);

        // "support" was made by hand, in another casing. Its members must not wake up as operators.
        AddRole(db, "Admin", "boss@test.com");
        AddRole(db, "User", "customer@test.com");
        AddRole(db, "support", "helper@test.com");
        await db.SaveChangesAsync();
    }

    [TearDown]
    public void ReleaseDatabase() => PostgresTestServer.ReleaseDatabase(_connectionString);

    [Test]
    public async Task ARoleThatHappensToHaveAnOperatorsName_StaysWithoutPermissions()
    {
        var before = await StoredAsync();

        using var factory = Start();
        using var client = factory.CreateClient();
        var login = await client.LoginAsync("helper@test.com", Password);

        Assert.That(PermissionsIn(login.AccessToken), Is.Empty);
        Assert.That(login.User!.Permissions, Is.Empty);
        Assert.That(login.User.Roles, Is.EqualTo(new[] { "support" }));

        var after = await StoredAsync();
        Assert.That(after.Keys, Is.EquivalentTo(before.Keys.Concat(["CatalogManager", "OrderManager"])),
            "the two free names are created, and no second Support");
        foreach (var (role, stored) in before)
        {
            Assert.That(after[role], Is.EqualTo(stored), $"{role} is as it was");
        }

        Assert.That((await client.LoginAsync("boss@test.com", Password)).User!.Permissions, Is.EqualTo(EShopPermissions.All));
        Assert.That((await client.LoginAsync("customer@test.com", Password)).User!.Permissions, Is.Empty);
    }

    [Test]
    public async Task AnEditedRole_IsNotChangedByALaterStart()
    {
        Start().Dispose();

        await using (var db = Context())
        {
            await db.RoleClaims
                .Where(c => c.ClaimValue == "orders.write" || c.ClaimValue == "catalog.read" || c.ClaimValue == "catalog.write")
                .ExecuteDeleteAsync();
            db.RoleClaims.Add(Permission((await db.Roles.SingleAsync(r => r.Name == "OrderManager")).Id, "audit.read"));
            await db.SaveChangesAsync();
        }

        var edited = await StoredAsync();
        Assert.That(edited["CatalogManager"], Does.EndWith("[]"), "emptied, which must not read as never filled");

        Start().Dispose();

        Assert.That(await StoredAsync(), Is.EqualTo(edited));
    }

    /// <summary>Nothing in the application could have written such rows, but one would stop the service from starting.</summary>
    [Test]
    public async Task ATableEditedByHand_DoesNotStopTheMigration()
    {
        await using (var db = Context())
        {
            var id = (await db.Roles.SingleAsync(r => r.Name == "support")).Id;
            db.RoleClaims.AddRange(
                Permission(id, "orders.read"), Permission(id, "orders.read"), Permission(id, "orders.read"),
                Permission(id, "catalog.read"),
                new IdentityRoleClaim<string> { RoleId = id, ClaimType = "note", ClaimValue = "orders.read" });
            await db.SaveChangesAsync();
        }

        using var factory = Start();

        await using var after = Context();
        var kept = await after.RoleClaims
            .Where(c => after.Roles.Any(r => r.Id == c.RoleId && r.Name == "support"))
            .OrderBy(c => c.Id).Select(c => $"{c.ClaimType}={c.ClaimValue}").ToListAsync();
        Assert.That(kept, Is.EqualTo(new[] { "permission=orders.read", "permission=catalog.read", "note=orders.read" }));
    }

    [Test]
    public async Task TheDatabase_RefusesTheSamePermissionTwiceInOneRole()
    {
        using var factory = Start();
        await using var db = Context();
        var ids = await db.Roles.ToDictionaryAsync(r => r.Name!, r => r.Id);

        db.RoleClaims.Add(Permission(ids["CatalogManager"], "orders.read"));
        Assert.DoesNotThrowAsync(() => db.SaveChangesAsync(), "another role holds it already, which is fine");

        db.RoleClaims.Add(Permission(ids["OrderManager"], "orders.read"));
        var refused = Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.That(((PostgresException)refused!.InnerException!).SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));
    }

    [Test]
    public async Task TheMigration_CanBeUndoneAndRepeated_WithoutLosingAPermission()
    {
        Start().Dispose();

        var stored = await StoredAsync();
        await using var db = Context();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(BeforeThisChange);
        Assert.That(await StoredAsync(), Is.EqualTo(stored));
        await migrator.MigrateAsync();
        Assert.That(await StoredAsync(), Is.EqualTo(stored));
    }

    private IdentityDbContext Context()
        => new(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(_connectionString).Options);

    /// <summary>The service's own start: migrations first, then the roles.</summary>
    private PostgresIdentityApiFactory Start()
    {
        var factory = PostgresIdentityApiFactory.ForConnectionString(_connectionString);
        factory.CreateClient().Dispose();
        return factory;
    }

    private static void AddRole(IdentityDbContext db, string name, string memberEmail)
    {
        var role = new ApplicationRole
        {
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            Description = $"{name}, before",
            CreatedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var member = new ApplicationUser
        {
            UserName = memberEmail,
            NormalizedUserName = memberEmail.ToUpperInvariant(),
            Email = memberEmail,
            NormalizedEmail = memberEmail.ToUpperInvariant(),
            FirstName = "Old",
            LastName = "Account",
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        member.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(member, Password);

        db.Roles.Add(role);
        db.Users.Add(member);
        db.UserRoles.Add(new IdentityUserRole<string> { RoleId = role.Id, UserId = member.Id });
    }

    private static IdentityRoleClaim<string> Permission(string roleId, string permission)
        => new() { RoleId = roleId, ClaimType = EShopPermissions.ClaimType, ClaimValue = permission };

    /// <summary>Every role with its own fields, its members and its permissions.</summary>
    private async Task<Dictionary<string, string>> StoredAsync()
    {
        await using var db = Context();
        var roles = await db.Roles.AsNoTracking().ToListAsync();
        var members = await db.UserRoles.AsNoTracking().ToListAsync();
        var claims = await db.RoleClaims.AsNoTracking().OrderBy(c => c.Id).ToListAsync();

        return roles.ToDictionary(
            role => role.Name!,
            role => $"{role.Id} {role.Description} {role.CreatedAt:O} "
                + $"members [{string.Join(", ", members.Where(m => m.RoleId == role.Id).Select(m => m.UserId))}] "
                + $"permissions [{string.Join(", ", claims.Where(c => c.RoleId == role.Id).Select(c => c.ClaimValue))}]");
    }

    private static string[] PermissionsIn(string accessToken)
        => new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Claims
            .Where(claim => claim.Type == EShopPermissions.ClaimType)
            .Select(claim => claim.Value)
            .ToArray();
}

using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EShop.Identity.UnitTests.Services;

/// <summary>
/// What a role may do: everything for <c>Admin</c>, from <see cref="RolePermissionBundles"/> like in every service, and the
/// rows of <c>role_claims</c> for any other. A token carries the second part, because the services know only the first.
/// </summary>
[TestFixture]
public class RolePermissionResolverTests
{
    // ---------- from code ----------

    [Test]
    public async Task Admin_GrantsEveryPermission_InTheVocabularysOrder()
    {
        Assert.That(await StoredRoles.None().GetPermissionsAsync(["Admin"]), Is.EqualTo(EShopPermissions.All));
    }

    [Test]
    public async Task RoleNames_MatchInAnyCase_AsTheAuthorizationHandlerMatchesThem()
    {
        Assert.That(await StoredRoles.None().GetPermissionsAsync(["admin"]), Is.EqualTo(EShopPermissions.All));
    }

    [Test]
    public async Task EachPermission_IsListedOnce_WhateverGrantsIt()
    {
        var resolver = StoredRoles.With(("Desk", ["orders.read"]));

        var permissions = await resolver.GetPermissionsAsync(["Admin", "User", "ADMIN", "Desk"]);

        Assert.That(permissions, Is.EqualTo(EShopPermissions.All));
    }

    /// <summary>
    /// Whoever holds one of these can give anyone anything, so someone always has to. A stored role is not one of them
    /// even with every permission: whoever may edit it can take them away again.
    /// </summary>
    [Test]
    public async Task TheAdministratorRoles_AreThoseThatHoldEverythingByCode()
    {
        var resolver = StoredRoles.With(("Everything", [.. EShopPermissions.All]));

        Assert.That(await resolver.GetAdministratorRolesAsync(), Is.EqualTo(new[] { "Admin" }));
        Assert.That(await resolver.GetPermissionsAsync(["Everything"]), Is.EqualTo(EShopPermissions.All));
    }

    // ---------- from the database ----------

    [Test]
    public async Task AStoredRole_GrantsItsRows_AndSeveralRolesAddUp()
    {
        var resolver = StoredRoles.With(
            ("Desk", ["orders.read", "catalog.read"]), ("Shelf", ["catalog.write", "catalog.read"]), ("Other", ["audit.read"]));

        Assert.That(await resolver.GetPermissionsAsync(["Desk"]), Is.EqualTo(new[] { "catalog.read", "orders.read" }));
        Assert.That(await resolver.GetPermissionsAsync(["desk", "User", "Shelf"]),
            Is.EqualTo(new[] { "catalog.read", "catalog.write", "orders.read" }));
    }

    [Test]
    public async Task ARoleWithNoRows_OrNoSuchRole_GrantsNothing()
    {
        var resolver = StoredRoles.With(("Label", []), ("Desk", ["orders.read"]));

        Assert.That(await resolver.GetPermissionsAsync(["Label", "Nobody"]), Is.Empty);
        Assert.That(await resolver.GetPermissionsAsync([]), Is.Empty);
    }

    [TestCase("orders.fly", Description = "a permission that no longer exists, or never did")]
    [TestCase("Orders.Read", Description = "an identifier in another casing is another identifier")]
    [TestCase("")]
    public async Task AStoredValueOutsideTheVocabulary_IsIgnored(string value)
    {
        var resolver = StoredRoles.With(("Desk", [value, "catalog.read"]));

        Assert.That(await resolver.GetPermissionsAsync(["Desk"]), Is.EqualTo(new[] { "catalog.read" }));
        Assert.That(await resolver.GetTokenPermissionsAsync(["Desk"]), Is.EqualTo(new[] { "catalog.read" }));
    }

    [Test]
    public async Task ARoleClaimOfAnotherType_IsNotAPermission()
    {
        await using var context = StoredRoles.Context(("Desk", []));
        context.RoleClaims.Add(new IdentityRoleClaim<string>
        {
            RoleId = (await context.Roles.SingleAsync()).Id,
            ClaimType = "department",
            ClaimValue = "orders.read"
        });
        await context.SaveChangesAsync();

        Assert.That(await StoredRoles.Resolver(context).GetPermissionsAsync(["Desk"]), Is.Empty);
    }

    /// <summary>Every customer has this role, so a row that got into the table some other way must not open the panel to all.</summary>
    [TestCase("User")]
    [TestCase("user")]
    public async Task User_GrantsNothing_WhateverIsStoredForIt(string role)
    {
        var resolver = StoredRoles.With(("User", ["orders.read"]));

        Assert.That(await resolver.GetPermissionsAsync([role]), Is.Empty);
        Assert.That(await resolver.GetTokenPermissionsAsync([role]), Is.Empty);
    }

    // ---------- what a token has to carry ----------

    [Test]
    public async Task ATokenCarries_OnlyWhatTheServicesCannotTellFromTheRoleNames()
    {
        var resolver = StoredRoles.With(("Desk", ["orders.read", "catalog.read"]));

        Assert.That(await resolver.GetTokenPermissionsAsync(["User", "Desk"]), Is.EqualTo(new[] { "catalog.read", "orders.read" }));
        Assert.That(await resolver.GetTokenPermissionsAsync(["Admin", "Desk"]), Is.Empty);
    }

    /// <summary>Asked of a context that is already gone, which would throw on the first query.</summary>
    [Test]
    public async Task ACustomerOrAnAdministrator_CostsNoQuery()
    {
        var context = StoredRoles.Context();
        var resolver = StoredRoles.Resolver(context);
        await context.DisposeAsync();

        Assert.That(await resolver.GetTokenPermissionsAsync(["User"]), Is.Empty);
        Assert.That(await resolver.GetTokenPermissionsAsync(["Admin", "User"]), Is.Empty);
        Assert.ThrowsAsync<ObjectDisposedException>(() => resolver.GetTokenPermissionsAsync(["Desk"]));
    }

    // ---------- the starting sets ----------

    /// <summary>A write without its read locks its holder out of their own screens.</summary>
    [Test]
    public void EveryOperatorRole_StartsWithACompleteSetOfKnownPermissions()
    {
        foreach (var role in OperatorRoleDefaults.All)
        {
            Assert.That(role.Permissions, Is.SubsetOf(EShopPermissions.All).And.Unique, role.Name);
            Assert.That(EShopPermissions.MissingReads(role.Permissions), Is.Empty, role.Name);
        }
    }
}

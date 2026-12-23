using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Infrastructure.Services;

namespace EShop.Identity.UnitTests.Services;

/// <summary>
/// Frontend-contracts F-07. The permissions Identity reports must be the permissions the services
/// grant, so the resolver has to read <see cref="RolePermissionBundles"/> the way
/// <c>PermissionAuthorizationHandler</c> does: case-insensitively by role, nothing for a role with no
/// bundle.
/// </summary>
[TestFixture]
public class RolePermissionResolverTests
{
    private readonly RolePermissionResolver _resolver = new();

    [Test]
    public async Task Admin_GrantsEveryPermission_InTheVocabularysOrder()
    {
        Assert.That(await _resolver.GetPermissionsAsync(["Admin"]), Is.EqualTo(EShopPermissions.All));
    }

    [Test]
    public async Task RoleNames_MatchInAnyCase_AsTheAuthorizationHandlerMatchesThem()
    {
        Assert.That(await _resolver.GetPermissionsAsync(["admin"]), Is.EqualTo(EShopPermissions.All));
    }

    [Test]
    public async Task ARoleWithNoBundle_GrantsNothing()
    {
        Assert.That(await _resolver.GetPermissionsAsync(["User", "Customer"]), Is.Empty);
        Assert.That(await _resolver.GetPermissionsAsync([]), Is.Empty);
    }

    [Test]
    public async Task EachPermission_IsListedOnce_WhateverGrantsIt()
    {
        var permissions = await _resolver.GetPermissionsAsync(["Admin", "User", "ADMIN"]);

        Assert.That(permissions, Is.EqualTo(EShopPermissions.All));
        Assert.That(permissions, Is.Unique);
    }

    /// <summary>Whoever holds one of these can give anyone anything, so someone always has to.</summary>
    [Test]
    public async Task TheAdministratorRoles_AreThoseThatHoldEverything()
    {
        Assert.That(await _resolver.GetAdministratorRolesAsync(), Is.EqualTo(new[] { "Admin" }));
    }
}

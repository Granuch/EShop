using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// <see cref="PermissionClaimsPrincipalExtensions.HasPermission"/>, the check code uses where a policy cannot decide.
/// Its answers must be a policy's answers, so the last test compares the two for every kind of caller.
/// </summary>
[TestFixture]
public class HasPermissionTests
{
    private static ClaimsPrincipal SignedIn(params Claim[] claims)
        => new(new ClaimsIdentity(claims, authenticationType: "TestAuth"));

    private static ClaimsPrincipal Anonymous(params Claim[] claims) => new(new ClaimsIdentity(claims));

    private static Claim Role(string name) => new(ClaimTypes.Role, name);

    private static Claim Permission(string permission) => new(EShopPermissions.ClaimType, permission);

    [Test]
    public void APermissionClaim_GrantsExactlyThePermissionItNames()
    {
        var user = SignedIn(Permission(EShopPermissions.PaymentsWrite));

        Assert.That(
            EShopPermissions.All.Where(permission => user.HasPermission(permission)),
            Is.EqualTo(new[] { EShopPermissions.PaymentsWrite }),
            "a write must not bring its read along, nor a refund");
    }

    [Test]
    public void ARoleBundle_GrantsWhatItContains()
    {
        var admin = SignedIn(Role(RolePermissionBundles.AdminRole));

        Assert.That(EShopPermissions.All.Where(permission => !admin.HasPermission(permission)), Is.Empty);
    }

    [Test]
    public void ARoleUnderTheShortClaimName_GrantsTheSame()
    {
        Assert.That(SignedIn(new Claim("role", RolePermissionBundles.AdminRole)).HasPermission(EShopPermissions.OrdersRead), Is.True);
    }

    [Test]
    public void AnUnknownRole_GrantsNothing()
    {
        var user = SignedIn(Role("RegionalManager"), Role("User"));

        Assert.That(EShopPermissions.All.Where(permission => user.HasPermission(permission)), Is.Empty);
    }

    [Test]
    public void AnUnknownRole_WithPermissionClaims_HoldsThosePermissions()
    {
        // How a role that no bundle knows would have to reach a service: its permissions travel beside its name.
        var user = SignedIn(Role("RegionalManager"), Permission(EShopPermissions.OrdersRead), Permission(EShopPermissions.CatalogRead));

        Assert.That(
            EShopPermissions.All.Where(permission => user.HasPermission(permission)),
            Is.EquivalentTo(new[] { EShopPermissions.OrdersRead, EShopPermissions.CatalogRead }));
    }

    [Test]
    public void AnAnonymousCaller_HoldsNothing_WhateverItClaims()
    {
        // An identity without an authentication type is anonymous even when it carries claims.
        var anonymous = Anonymous(Role(RolePermissionBundles.AdminRole), Permission(EShopPermissions.CatalogWrite));

        Assert.Multiple(() =>
        {
            Assert.That(anonymous.HasPermission(EShopPermissions.CatalogWrite), Is.False);
            Assert.That(new ClaimsPrincipal().HasPermission(EShopPermissions.CatalogWrite), Is.False);
            Assert.That(((ClaimsPrincipal?)null).HasPermission(EShopPermissions.CatalogWrite), Is.False);
        });
    }

    [TestCase("")]
    [TestCase("  ")]
    public void ABlankPermission_IsRefused_EvenForAnAdmin(string permission)
    {
        Assert.Throws<ArgumentException>(() => SignedIn(Role(RolePermissionBundles.AdminRole)).HasPermission(permission));
    }

    [Test]
    public async Task ItAgreesWithThePolicy_ForEveryCallerAndPermission()
    {
        ClaimsPrincipal[] callers =
        [
            Anonymous(),
            Anonymous(Role(RolePermissionBundles.AdminRole)),
            SignedIn(),
            SignedIn(Role("User")),
            SignedIn(Role(RolePermissionBundles.AdminRole)),
            SignedIn(new Claim("role", RolePermissionBundles.AdminRole)),
            SignedIn(Role("RegionalManager"), Permission(EShopPermissions.OrdersWrite)),
            SignedIn(Permission(EShopPermissions.PaymentsRefund))
        ];

        foreach (var caller in callers)
        {
            foreach (var permission in EShopPermissions.All)
            {
                var context = new AuthorizationHandlerContext([new PermissionRequirement(permission)], caller, resource: null);
                await new PermissionAuthorizationHandler().HandleAsync(context);

                Assert.That(caller.HasPermission(permission), Is.EqualTo(context.HasSucceeded),
                    $"{permission} for [{string.Join(", ", caller.Claims.Select(claim => claim.Value))}]");
            }
        }
    }
}

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using EShop.BuildingBlocks.Domain;
using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Infrastructure.Configuration;
using EShop.Identity.Infrastructure.Services;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace EShop.Identity.UnitTests.Services;

/// <summary>
/// What an access token says about its owner.
///
/// <para>
/// Soft email verification: every access token carries <c>email_verified</c>, read from
/// <see cref="ApplicationUser.EmailConfirmed"/> at the moment it is issued. Basket's checkout and Ordering's
/// <c>POST /orders</c> refuse anything but <c>true</c>, so a token without the claim would lock every customer out of
/// ordering, and one that always said true would let an unconfirmed customer order.
/// </para>
///
/// <para>
/// Permissions: the services know what <c>Admin</c> may do and nothing about other roles, so a token names the permissions
/// of the others and only those.
/// </para>
///
/// <para>All of it holds for both ways of signing, so everything here runs once for each.</para>
/// </summary>
[TestFixture(SecurityAlgorithms.HmacSha256)]
[TestFixture(SecurityAlgorithms.EcdsaSha256)]
public class TokenServiceClaimsTests(string algorithm)
{
    private readonly TestJwtKeyPair _keys = new();

    [OneTimeTearDown]
    public void DisposeKeys() => _keys.Dispose();

    [TestCase(true, "true")]
    [TestCase(false, "false")]
    public async Task TheAccessToken_CarriesEmailVerified_FromTheUser(bool emailConfirmed, string expected)
    {
        var user = new ApplicationUser
        {
            Id = "user-1",
            Email = "user@test.com",
            FirstName = "Test",
            LastName = "User",
            EmailConfirmed = emailConfirmed
        };

        var token = await CreateService().GenerateAccessTokenAsync(user, CancellationToken.None);

        var claims = new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .Where(c => c.Type == EmailVerification.ClaimType)
            .ToList();
        Assert.That(claims, Has.Count.EqualTo(1));
        Assert.That(claims[0].Value, Is.EqualTo(expected));
    }

    [Test]
    public async Task TheClaim_IsAJsonBoolean_NotAString()
    {
        var user = new ApplicationUser { Id = "user-1", Email = "user@test.com", EmailConfirmed = true };

        var token = await CreateService().GenerateAccessTokenAsync(user, CancellationToken.None);

        // The OpenID Connect claim is a boolean; a client decoding the token should read true, not "true".
        var payload = new JwtSecurityTokenHandler().ReadJwtToken(token).Payload;
        Assert.That(payload[EmailVerification.ClaimType], Is.EqualTo(true));
    }

    /// <summary>Every other token must look as it did before roles were stored, so these compare the whole payload.</summary>
    [TestCase("Admin")]
    [TestCase("User")]
    [TestCase("Admin", "User")]
    [TestCase("Admin", "Desk")]
    public async Task AnAdministratorsToken_AndACustomers_CarryNoPermissions(params string[] roles)
    {
        var resolver = StoredRoles.With(
            ("Desk", ["orders.read"]), ("Admin", ["orders.read"]), ("User", ["orders.read"]));

        var claims = await ClaimsAsync(CreateService(resolver, roles));

        Assert.That(claims.Select(c => c.Type).Distinct(), Is.EquivalentTo(new[]
        {
            "sub", "email", "jti", "firstName", "lastName", "email_verified", ClaimTypes.Role, "exp", "iss", "aud"
        }));
        Assert.That(claims.Where(c => c.Type == ClaimTypes.Role).Select(c => c.Value), Is.EqualTo(roles));
    }

    [Test]
    public async Task AnyOtherRole_PutsItsStoredPermissionsIntoTheToken_EachOnce()
    {
        var resolver = StoredRoles.With(
            ("Desk", ["orders.read", "catalog.read"]), ("Shelf", ["catalog.write", "catalog.read"]));

        var claims = await ClaimsAsync(CreateService(resolver, "User", "Desk", "Shelf"));

        Assert.That(claims.Where(c => c.Type == EShopPermissions.ClaimType).Select(c => c.Value),
            Is.EqualTo(new[] { "catalog.read", "catalog.write", "orders.read" }));
    }

    private async Task<List<Claim>> ClaimsAsync(TokenService service)
    {
        var user = new ApplicationUser { Id = "user-1", Email = "user@test.com", FirstName = "Ada", LastName = "Lovelace" };
        var token = new JwtSecurityTokenHandler()
            .ReadJwtToken(await service.GenerateAccessTokenAsync(user, CancellationToken.None));

        Assert.That(token.Header.Alg, Is.EqualTo(algorithm), "otherwise the fixture tests one way of signing twice");
        return token.Claims.ToList();
    }

    private TokenService CreateService() => CreateService(StoredRoles.None(), "Customer");

    private TokenService CreateService(IRolePermissionResolver resolver, params string[] roleNames)
    {
        var settings = Options.Create(new JwtSettings
        {
            SecretKey = "THIS_IS_A_TEST_ONLY_SECRET_KEY_32_CHARS_MINIMUM",
            SigningAlgorithm = algorithm,
            PrivateKey = _keys.PrivateKey,
            Issuer = "issuer",
            Audience = "audience",
            AccessTokenExpirationMinutes = 60
        });

        var roles = new Mock<ICachedUserRolesService>();
        roles.Setup(x => x.GetRolesAsync(It.IsAny<ApplicationUser>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleNames.ToList());

        var store = new Mock<IUserStore<ApplicationUser>>();
        var userManager = new Mock<UserManager<ApplicationUser>>(
            store.Object, null!, null!, null!, null!, null!, null!, null!, null!);

        return new TokenService(
            settings,
            AccessTokenSigning.Create(settings.Value, [JwtEcdsaKeys.ReadPublic(_keys.PublicKey, "test")]),
            userManager.Object,
            Mock.Of<IRefreshTokenRepository>(),
            Mock.Of<IUnitOfWork>(),
            roles.Object,
            resolver,
            Mock.Of<IRevokedTokenCache>());
    }
}

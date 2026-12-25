using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.Identity.Infrastructure.Configuration;
using EShop.Identity.Infrastructure.Services;
using EShop.Tests.Shared;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EShop.Identity.UnitTests.Services;

/// <summary>What new access tokens are signed with, and which settings Identity refuses to start with.</summary>
[TestFixture]
public class AccessTokenSigningTests
{
    private readonly TestJwtKeyPair _keys = new();
    private readonly TestJwtKeyPair _otherKeys = new();

    [OneTimeTearDown]
    public void DisposeKeys()
    {
        _keys.Dispose();
        _otherKeys.Dispose();
    }

    [Test]
    public void TokensAreSignedWithThePrivateKey_AndNameIt()
    {
        var signing = AccessTokenSigning.Create(With(_keys.PrivateKey), [Public(_otherKeys), Public(_keys)]);

        Assert.That(Header(signing), Is.EqualTo($$"""{"alg":"ES256","kid":"{{_keys.KeyId}}","typ":"JWT"}"""));
    }

    [TestCase("")]
    [TestCase("  ")]
    public void WithoutAPrivateKey_IdentityRefuses(string privateKey)
        => AssertRefused(With(privateKey), "JwtSettings:PrivateKey is not configured");

    [Test]
    public void AMalformedPrivateKey_IsRefused()
        => AssertRefused(With("#{JWT_PRIVATE_KEY}#"), "JwtSettings:PrivateKey is not a PRIVATE KEY");

    [Test]
    public void APrivateKeyWhosePublicHalfNobodyHas_IsRefused()
        => AssertRefused(With(_otherKeys.PrivateKey), "is not in JwtSettings:PublicKeys");

    /// <summary>One key object serves every request at once.</summary>
    [Test]
    public async Task ManyTokensAtOnce_AreAllValid()
    {
        var signing = AccessTokenSigning.Create(With(_keys.PrivateKey), [Public(_keys)]);
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false, IssuerSigningKey = Public(_keys)
        };
        var handler = new JsonWebTokenHandler();

        var results = await Task.WhenAll(Enumerable.Range(0, 2000).Select(number => Task.Run(() =>
            handler.ValidateTokenAsync(handler.CreateToken($$"""{"n":{{number}}}""", signing.Credentials), parameters))));

        Assert.That(results.Where(result => !result.IsValid).Select(result => result.Exception), Is.Empty);
    }

    private void AssertRefused(JwtSettings settings, string expected)
        => Assert.That(() => AccessTokenSigning.Create(settings, [Public(_keys)]),
            Throws.InvalidOperationException.With.Message.Contains(expected));

    private static JwtSettings With(string privateKey) => new() { PrivateKey = privateKey };

    private static ECDsaSecurityKey Public(TestJwtKeyPair keys) => JwtEcdsaKeys.ReadPublic(keys.PublicKey, "test");

    private static string Header(AccessTokenSigning signing)
        => Base64UrlEncoder.Decode(new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(
            new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(signingCredentials: signing.Credentials)).Split('.')[0]);
}

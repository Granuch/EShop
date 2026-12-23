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
    private const string Secret = "THIS_IS_A_TEST_ONLY_SECRET_KEY_32_CHARS_MINIMUM";

    private readonly TestJwtKeyPair _keys = new();
    private readonly TestJwtKeyPair _otherKeys = new();

    [OneTimeTearDown]
    public void DisposeKeys()
    {
        _keys.Dispose();
        _otherKeys.Dispose();
    }

    /// <summary>A deploy of this version without any new setting has to change nothing.</summary>
    [Test]
    public void WithNoNewSettings_TokensAreSignedAsBefore()
    {
        var signing = AccessTokenSigning.Create(new JwtSettings { SecretKey = Secret }, []);

        Assert.That(Header(signing), Is.EqualTo("""{"alg":"HS256","typ":"JWT"}"""));
    }

    /// <summary>The state between the first release and the switch: the keys are there and nothing signs with them.</summary>
    [Test]
    public void APrivateKeyAlone_DoesNotSwitchTheSigning()
    {
        var signing = AccessTokenSigning.Create(
            new JwtSettings { SecretKey = Secret, PrivateKey = _keys.PrivateKey }, [Public(_keys)]);

        Assert.That(signing.Credentials.Algorithm, Is.EqualTo(SecurityAlgorithms.HmacSha256));
    }

    [Test]
    public void Es256_SignsWithThePrivateKey_AndNamesIt()
    {
        var signing = AccessTokenSigning.Create(Es256(_keys.PrivateKey), [Public(_otherKeys), Public(_keys)]);

        Assert.That(Header(signing), Is.EqualTo($$"""{"alg":"ES256","kid":"{{_keys.KeyId}}","typ":"JWT"}"""));
    }

    [TestCase("")]
    [TestCase("  ")]
    public void Es256_WithoutAPrivateKey_IsRefused(string privateKey)
        => AssertRefused(Es256(privateKey), "JwtSettings:PrivateKey is not configured");

    [TestCase(SecurityAlgorithms.HmacSha256)]
    [TestCase(SecurityAlgorithms.EcdsaSha256)]
    public void AMalformedPrivateKey_IsRefused_InUseOrNot(string algorithm)
        => AssertRefused(
            new JwtSettings { SecretKey = Secret, SigningAlgorithm = algorithm, PrivateKey = "#{JWT_PRIVATE_KEY}#" },
            "JwtSettings:PrivateKey is not a PRIVATE KEY");

    [Test]
    public void Es256_WhosePublicKeyNobodyHas_IsRefused()
        => AssertRefused(Es256(_otherKeys.PrivateKey), "is not in JwtSettings:PublicKeys");

    [TestCase("")]
    [TestCase("es256")]
    [TestCase("RS256")]
    [TestCase("none")]
    public void AnUnknownAlgorithm_IsRefused(string algorithm)
        => AssertRefused(
            new JwtSettings { SecretKey = Secret, SigningAlgorithm = algorithm, PrivateKey = _keys.PrivateKey },
            "JwtSettings:SigningAlgorithm must be HS256 or ES256");

    /// <summary>One key object serves every request at once.</summary>
    [Test]
    public async Task ManyTokensAtOnce_AreAllValid()
    {
        var signing = AccessTokenSigning.Create(Es256(_keys.PrivateKey), [Public(_keys)]);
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

    private static JwtSettings Es256(string privateKey)
        => new() { SecretKey = Secret, SigningAlgorithm = SecurityAlgorithms.EcdsaSha256, PrivateKey = privateKey };

    private static ECDsaSecurityKey Public(TestJwtKeyPair keys) => JwtEcdsaKeys.ReadPublic(keys.PublicKey, "test");

    private static string Header(AccessTokenSigning signing)
        => Base64UrlEncoder.Decode(new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(
            new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(signingCredentials: signing.Credentials)).Split('.')[0]);
}

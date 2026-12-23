using System.Security.Cryptography;
using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.Tests.Shared;
using Microsoft.IdentityModel.Tokens;

namespace EShop.BuildingBlocks.UnitTests.Authentication;

/// <summary>Which values are taken for a key, and what is said about the rest.</summary>
[TestFixture]
public class JwtEcdsaKeysTests
{
    private const string Setting = "JwtSettings:SomeKey";

    private readonly TestJwtKeyPair _keys = new();

    [OneTimeTearDown]
    public void DisposeKeys() => _keys.Dispose();

    [Test]
    public void BothHalves_InEitherForm_HaveTheSameId()
    {
        var read = new[]
        {
            JwtEcdsaKeys.ReadPublic(_keys.PublicKey, Setting),
            JwtEcdsaKeys.ReadPublic(_keys.PublicKeyPem, Setting),
            JwtEcdsaKeys.ReadPublic($"\n{_keys.PublicKeyPem.ReplaceLineEndings("\r\n")}\r\n", Setting),
            JwtEcdsaKeys.ReadPrivate(_keys.PrivateKey, Setting),
            JwtEcdsaKeys.ReadPrivate(_keys.PrivateKeyPem, Setting)
        };

        Assert.That(read.Select(key => key.KeyId), Is.All.EqualTo(_keys.KeyId));
    }

    [Test]
    public void ThePublicHalf_CannotSign()
    {
        Assert.Multiple(() =>
        {
            Assert.That(JwtEcdsaKeys.ReadPublic(_keys.PublicKey, Setting).PrivateKeyStatus, Is.Not.EqualTo(PrivateKeyStatus.Exists));
            Assert.Catch<CryptographicException>(() => JwtEcdsaKeys.ReadPublic(_keys.PublicKey, Setting).ECDsa.SignHash(new byte[32]));
        });
    }

    /// <summary>The list of public keys is not kept as a secret, so a private one in it has to stop the start.</summary>
    [Test]
    public void APrivateKey_IsRefusedAsAPublicOne()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => JwtEcdsaKeys.ReadPublic(_keys.PrivateKey, Setting));
            Assert.That(() => JwtEcdsaKeys.ReadPublic(_keys.PrivateKeyPem, Setting),
                Throws.InvalidOperationException.With.Message.EqualTo($"{Setting} must hold a PUBLIC KEY, but it holds a block marked PRIVATE KEY."));
        });
    }

    [Test]
    public void APublicKey_IsRefusedAsAPrivateOne()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => JwtEcdsaKeys.ReadPrivate(_keys.PublicKey, Setting));
            Assert.Throws<InvalidOperationException>(() => JwtEcdsaKeys.ReadPrivate(_keys.PublicKeyPem, Setting));
        });
    }

    [Test]
    public void AnythingElse_IsRefused_NamingTheSettingAndNotTheValue()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var secp256K1 = ECDsa.Create(ECCurve.CreateFromValue("1.3.132.0.10"));
        using var rsa = RSA.Create(2048);
        using var pair = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var refused = new Dictionary<string, string>
        {
            ["a placeholder"] = "#{JWT_PRIVATE_KEY}#",
            ["a random secret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            ["half a key"] = _keys.PrivateKey[..80],
            ["a key with something after it"] = Convert.ToBase64String([.. pair.ExportPkcs8PrivateKey(), 0]),
            ["two blocks"] = $"{_keys.PrivateKeyPem}\n{pair.ExportPkcs8PrivateKeyPem()}",
            ["a block without its end"] = _keys.PrivateKeyPem[..100],
            ["an encrypted key"] = pair.ExportEncryptedPkcs8PrivateKeyPem(
                "password", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)),
            ["the older EC format"] = pair.ExportECPrivateKeyPem(),
            ["another size of curve"] = p384.ExportPkcs8PrivateKeyPem(),
            ["another curve of the same size"] = secp256K1.ExportPkcs8PrivateKeyPem(),
            ["an RSA key"] = rsa.ExportPkcs8PrivateKeyPem()
        };

        Assert.Multiple(() =>
        {
            foreach (var (what, value) in refused)
            {
                var thrown = Assert.Throws<InvalidOperationException>(() => JwtEcdsaKeys.ReadPrivate(value, Setting), what);

                Assert.That(thrown?.Message, Does.StartWith(Setting), what);
                Assert.That(thrown?.ToString(), Does.Not.Contain(value[..Math.Min(value.Length, 60)]), what);
            }
        });
    }

    [Test]
    public void AnotherCurveOfTheSameSize_IsRefusedAsAPublicKeyToo()
    {
        using var secp256K1 = ECDsa.Create(ECCurve.CreateFromValue("1.3.132.0.10"));

        Assert.Throws<InvalidOperationException>(() => JwtEcdsaKeys.ReadPublic(secp256K1.ExportSubjectPublicKeyInfoPem(), Setting));
    }
}

using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace EShop.Tests.Shared;

/// <summary>
/// A P-256 key pair for signing and checking ES256 access tokens, made anew in every run: no private key is stored in
/// the repository, one for tests included.
/// </summary>
internal sealed class TestJwtKeyPair : IDisposable
{
    /// <summary>
    /// The pair a suite's ordinary hosts are given and <c>TestAccessToken</c> signs with. One per test run, never disposed.
    /// </summary>
    public static TestJwtKeyPair Shared { get; } = new();

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>What <c>JwtSettings:PrivateKey</c> takes on one line.</summary>
    public string PrivateKey => Convert.ToBase64String(_key.ExportPkcs8PrivateKey());

    public string PrivateKeyPem => _key.ExportPkcs8PrivateKeyPem();

    /// <summary>What an entry of <c>JwtSettings:PublicKeys</c> takes on one line.</summary>
    public string PublicKey => Convert.ToBase64String(PublicKeyBytes);

    public string PublicKeyPem => _key.ExportSubjectPublicKeyInfoPem();

    public byte[] PublicKeyBytes => _key.ExportSubjectPublicKeyInfo();

    /// <summary>
    /// The id a token names this key by. Put together by hand from RFC 7638: tokens in use carry it, so an id that
    /// came out differently after an update would refuse them all.
    /// </summary>
    public string KeyId
    {
        get
        {
            var point = _key.ExportParameters(false).Q;
            var json = $$"""{"crv":"P-256","kty":"EC","x":"{{Base64UrlEncoder.Encode(point.X)}}","y":"{{Base64UrlEncoder.Encode(point.Y)}}"}""";
            return Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
    }

    /// <summary>For a token the library writes: it puts the key's id into the header, as Identity's tokens have it.</summary>
    public SigningCredentials SigningCredentials
        => new(new ECDsaSecurityKey(_key) { KeyId = KeyId }, SecurityAlgorithms.EcdsaSha256);

    public byte[] Sign(byte[] content, HashAlgorithmName hash) => _key.SignData(content, hash);

    public void Dispose() => _key.Dispose();
}

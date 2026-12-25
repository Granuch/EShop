using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework.Constraints;

namespace EShop.Tests.Shared;

/// <summary>
/// What the gateway and every service answer to a good access token and to each kind of bad one, through the component's
/// own <c>Program.cs</c>. Linked into all seven integration suites, because each component validates tokens itself: one
/// that stopped calling the shared <c>AddEShopJwtAuthentication</c>, or loosened it, is seen only by its own host.
///
/// <para>
/// <b>Each bad token differs from the good one in one thing</b>, and both are sent to the same endpoint. The good one
/// passing is what shows that the 401 is about that one thing.
/// </para>
///
/// <para>
/// Tokens are put together by hand here. The library refuses to write some of the bad ones, and the format of the good
/// one stays fixed: it is what Identity has been issuing, so a change that would refuse tokens already in use fails.
/// </para>
///
/// <para>
/// <b>The host knows two public keys</b>, as it does while one key replaces another. It is also still given the secret
/// that all components once shared, which must mean nothing any more.
/// </para>
/// </summary>
[TestFixture]
[Category("Integration")]
public abstract class AccessTokenValidationContract
{
    /// <summary>
    /// What <c>JwtSettings:SecretKey</c> used to hold. 72 bytes, because HS512 needs 64: under a shorter key such a token
    /// is refused for the key's size, whether or not the algorithm is pinned.
    /// </summary>
    private const string OldSharedSecret = "SigningMaterialOfTheTokenValidationContractLongEnoughForHS512AsWell12345";

    private const string Issuer = "EShop.TokenContract.Issuer";
    private const string Audience = "EShop.TokenContract.Audience";

    /// <summary>The subject of every token here, for a path that contains the caller's id.</summary>
    protected const string Subject = "token-contract-user";

    private readonly TestJwtKeyPair _keys = new();
    private readonly TestJwtKeyPair _nextKeys = new();
    private readonly TestJwtKeyPair _foreignKeys = new();

    private WebApplicationFactory<Program> _suiteFactory = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    /// <summary>The suite's ordinary host. The token settings are replaced with the contract's.</summary>
    protected abstract WebApplicationFactory<Program> CreateFactory();

    /// <summary>A GET endpoint that needs a token and that an administrator may read.</summary>
    protected abstract string ProtectedPath { get; }

    /// <summary>What <see cref="ProtectedPath"/> answers to an administrator.</summary>
    protected virtual IResolveConstraint Accepted => Is.EqualTo(HttpStatusCode.OK);

    [OneTimeSetUp]
    public void StartHost()
    {
        _suiteFactory = CreateFactory();
        _factory = _suiteFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("JwtSettings:SecretKey", OldSharedSecret);
            builder.UseSetting("JwtSettings:PrivateKey", _keys.PrivateKey); // read by Identity alone
            builder.UseSetting("JwtSettings:PublicKeys:0", _keys.PublicKey);
            builder.UseSetting("JwtSettings:PublicKeys:1", _nextKeys.PublicKeyPem);
            builder.UseSetting("JwtSettings:Issuer", Issuer);
            builder.UseSetting("JwtSettings:Audience", Audience);
        });
        _client = _factory.CreateClient();
    }

    [OneTimeTearDown]
    public void StopHost()
    {
        _client?.Dispose();
        _factory?.Dispose();
        _suiteFactory?.Dispose();
        _keys.Dispose();
        _nextKeys.Dispose();
        _foreignKeys.Dispose();
    }

    [Test]
    public async Task AValidToken_IsAccepted()
    {
        using var response = await SendAsync(Es256Token(_keys));

        Assert.That(response.StatusCode, Accepted);
    }

    [Test]
    public async Task NoToken_IsRefused()
    {
        using var response = await _client.GetAsync(ProtectedPath);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public Task AnExpiredToken_IsRefused_WithNoClockSkew()
        // Half a minute, not an hour: the library forgives five minutes unless it is told not to.
        => AssertRefused(Es256Token(_keys, expiresIn: TimeSpan.FromSeconds(-30)));

    [Test]
    public Task AnUnsignedToken_IsRefused()
        => AssertRefused(Token("none", keyId: null, _ => []));

    [Test]
    public Task AnUnsignedToken_NamingAKnownKey_IsRefused()
        => AssertRefused(Token("none", _keys.KeyId, _ => []));

    [Test]
    public async Task AToken_WhoseSignatureWasRemoved_IsRefused()
    {
        var token = Es256Token(_keys);

        await AssertRefused(token[..(token.LastIndexOf('.') + 1)]);
    }

    /// <summary>
    /// How every token was signed before the key pair. Whoever once read the secret from any component could still make
    /// themselves an administrator if one of them accepted this.
    /// </summary>
    [Test]
    public Task AToken_SignedWithTheOldSharedSecret_IsRefused(
        [Values(SecurityAlgorithms.HmacSha256, SecurityAlgorithms.HmacSha384, SecurityAlgorithms.HmacSha512)] string algorithm,
        [Values] bool namingAKnownKey)
    {
        var secret = Encoding.UTF8.GetBytes(OldSharedSecret);

        return AssertRefused(Token(algorithm, namingAKnownKey ? _keys.KeyId : null, content => algorithm switch
        {
            SecurityAlgorithms.HmacSha256 => HMACSHA256.HashData(secret, content),
            SecurityAlgorithms.HmacSha384 => HMACSHA384.HashData(secret, content),
            _ => HMACSHA512.HashData(secret, content)
        }));
    }

    [Test]
    public Task AToken_ForAnotherAudience_IsRefused()
        => AssertRefused(Es256Token(_keys, audience: "EShop.SomeoneElse"));

    [Test]
    public Task AToken_FromAnotherIssuer_IsRefused()
        => AssertRefused(Es256Token(_keys, issuer: "EShop.SomeoneElse"));

    /// <summary>While a key is being replaced, tokens of the old one and of the new one are in use together.</summary>
    [Test]
    public async Task ATokenSignedWithTheSecondOfTwoKeys_IsAccepted()
    {
        using var response = await SendAsync(Es256Token(_nextKeys));

        Assert.That(response.StatusCode, Accepted);
    }

    [Test]
    public Task AnEs256Token_SignedWithAForeignKey_IsRefused()
        => AssertRefused(Es256Token(_foreignKeys));

    [Test]
    public Task AnEs256Token_SignedWithAForeignKey_ButNamingAKnownOne_IsRefused()
        => AssertRefused(Es256TokenNaming(_keys.KeyId, _foreignKeys));

    [Test]
    public Task AnEs256Token_NamingTheOtherKnownKey_IsRefused()
        => AssertRefused(Es256TokenNaming(_nextKeys.KeyId, _keys));

    [Test]
    public Task AnEs256Token_NamingNoKey_IsRefused()
        => AssertRefused(Es256TokenNaming(null, _keys));

    [Test]
    public Task AnEs256Token_WithAnotherHash_IsRefused()
        => AssertRefused(Token(SecurityAlgorithms.EcdsaSha384, _keys.KeyId, content => _keys.Sign(content, HashAlgorithmName.SHA384)));

    [Test]
    public async Task AnEs256Token_WhoseContentWasChanged_IsRefused()
    {
        // The content of one valid token under the signature of another.
        var signature = Es256Token(_keys).Split('.')[2];
        var content = Es256Token(_keys).Split('.')[..2];

        await AssertRefused($"{string.Join('.', content)}.{signature}");
    }

    /// <summary>
    /// The classic attack on a check with a public key: the key is known to everybody, so a check that
    /// used it as the secret of an HS256 token would accept anybody's token.
    /// </summary>
    [Test]
    public async Task AnHs256Token_SignedWithThePublicKeyAsItsSecret_IsRefused(
        [Values("base64", "PEM", "bytes")] string form, [Values] bool namingTheKey)
    {
        var secret = form switch
        {
            "base64" => Encoding.UTF8.GetBytes(_keys.PublicKey),
            "PEM" => Encoding.UTF8.GetBytes(_keys.PublicKeyPem),
            _ => _keys.PublicKeyBytes
        };

        await AssertRefused(Token(SecurityAlgorithms.HmacSha256, namingTheKey ? _keys.KeyId : null,
            content => HMACSHA256.HashData(secret, content)));
    }

    /// <summary>
    /// A component that started anyway would report healthy and refuse everybody. A private key counts as malformed here:
    /// the setting is not a secret.
    /// </summary>
    [Test]
    public void APublicKeyThatIsNotOne_StopsTheHost([Values("#{JWT_PUBLIC_KEY}#", "private")] string value)
    {
        using var suiteFactory = CreateFactory();
        using var factory = suiteFactory.WithWebHostBuilder(builder =>
            builder.UseSetting("JwtSettings:PublicKeys:0", value == "private" ? _keys.PrivateKey : value));

        var failure = Assert.Catch(() => factory.CreateClient().Dispose());

        Assert.That(failure!.ToString(), Does.Contain("JwtSettings:PublicKeys:0 is not a PUBLIC KEY"));
    }

    /// <summary>In Testing, the most lenient environment, so this holds in all of them.</summary>
    [Test]
    public void NoPublicKey_StopsTheHost()
    {
        using var suiteFactory = CreateFactory();
        using var factory = suiteFactory.WithWebHostBuilder(builder => builder.UseSetting("JwtSettings:PublicKeys:0", ""));

        var failure = Assert.Catch(() => factory.CreateClient().Dispose());

        Assert.That(failure!.ToString(), Does.Contain("JwtSettings:PublicKeys is not configured"));
    }

    private async Task AssertRefused(string token)
    {
        using var response = await SendAsync(token);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Headers.WwwAuthenticate.ToString(), Does.Contain("invalid_token"),
                "the token was read and refused, rather than never looked at");
        });
    }

    private async Task<HttpResponseMessage> SendAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProtectedPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    /// <summary>An ES256 token as Identity issues it, naming the key it is signed with.</summary>
    private static string Es256Token(
        TestJwtKeyPair keys, string issuer = Issuer, string audience = Audience, TimeSpan? expiresIn = null)
        => Token(SecurityAlgorithms.EcdsaSha256, keys.KeyId, content => keys.Sign(content, HashAlgorithmName.SHA256),
            issuer, audience, expiresIn);

    /// <summary>The same, naming another key or none.</summary>
    private static string Es256TokenNaming(string? keyId, TestJwtKeyPair keys)
        => Token(SecurityAlgorithms.EcdsaSha256, keyId, content => keys.Sign(content, HashAlgorithmName.SHA256));

    /// <summary>An administrator's token with the given header and signature.</summary>
    private static string Token(
        string algorithm,
        string? keyId,
        Func<byte[], byte[]> sign,
        string issuer = Issuer,
        string audience = Audience,
        TimeSpan? expiresIn = null)
    {
        var header = new Dictionary<string, object> { ["alg"] = algorithm };
        if (keyId is not null)
        {
            header["kid"] = keyId;
        }

        header["typ"] = "JWT";
        var payload = new Dictionary<string, object>
        {
            ["sub"] = Subject,
            ["jti"] = Guid.NewGuid().ToString(),
            ["email"] = "token-contract@eshop.test",
            ["email_verified"] = true,
            ["http://schemas.microsoft.com/ws/2008/06/identity/claims/role"] = "Admin",
            ["exp"] = DateTimeOffset.UtcNow.Add(expiresIn ?? TimeSpan.FromMinutes(5)).ToUnixTimeSeconds(),
            ["iss"] = issuer,
            ["aud"] = audience
        };

        var content = $"{Encode(header)}.{Encode(payload)}";

        return $"{content}.{Base64UrlEncoder.Encode(sign(Encoding.ASCII.GetBytes(content)))}";
    }

    private static string Encode(Dictionary<string, object> part)
        => Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(part));
}

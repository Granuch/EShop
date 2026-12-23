using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace EShop.BuildingBlocks.UnitTests.Authentication;

/// <summary>
/// What <see cref="EShopJwtAuthentication"/> configures. What a component then answers to a token is
/// <c>AccessTokenValidationContract</c>, run through each component's own <c>Program.cs</c>.
/// </summary>
[TestFixture]
public class EShopJwtAuthenticationTests
{
    private const string RealKey = "k7Qp2vXw9sLm4tRz8bNc6yHd3fJg5aUe1oWi0";

    /// <summary>The state a component is in until the owner gives it a public key.</summary>
    [Test]
    public void WithoutAPublicKey_OnlyHs256IsAccepted()
    {
        var parameters = Parameters();

        Assert.Multiple(() =>
        {
            Assert.That(parameters.ValidAlgorithms, Is.EqualTo(new[] { SecurityAlgorithms.HmacSha256 }));
            Assert.That(KeysFor(parameters, SecurityAlgorithms.HmacSha256), Has.Length.EqualTo(1).And.All.InstanceOf<SymmetricSecurityKey>());
            Assert.That(KeysFor(parameters, SecurityAlgorithms.EcdsaSha256), Is.Empty);
            Assert.That(parameters.RequireSignedTokens, Is.True);
        });
    }

    [Test]
    public void EachAlgorithm_IsCheckedOnlyWithItsOwnKindOfKey()
    {
        using var first = new TestJwtKeyPair();
        using var second = new TestJwtKeyPair();

        var parameters = Parameters(first.PublicKey, second.PublicKey);

        Assert.Multiple(() =>
        {
            Assert.That(parameters.ValidAlgorithms, Is.EqualTo(new[] { SecurityAlgorithms.HmacSha256, SecurityAlgorithms.EcdsaSha256 }));

            // Whatever key an HS256 token names, the only candidate is the secret.
            Assert.That(KeysFor(parameters, SecurityAlgorithms.HmacSha256, first.KeyId), Has.Length.EqualTo(1).And.All.InstanceOf<SymmetricSecurityKey>());

            Assert.That(KeysFor(parameters, SecurityAlgorithms.EcdsaSha256, first.KeyId).Select(key => key.KeyId), Is.EqualTo(new[] { first.KeyId }));
            Assert.That(KeysFor(parameters, SecurityAlgorithms.EcdsaSha256, second.KeyId).Select(key => key.KeyId), Is.EqualTo(new[] { second.KeyId }));
            Assert.That(KeysFor(parameters, SecurityAlgorithms.EcdsaSha256), Is.Empty, "a token that names no key");
            Assert.That(KeysFor(parameters, SecurityAlgorithms.HmacSha512), Is.Empty, "an algorithm nobody signs with");

            // Set directly, a key would be tried for every algorithm.
            Assert.That(parameters.IssuerSigningKey, Is.Null);
            Assert.That(parameters.IssuerSigningKeys, Is.Null.Or.Empty);
        });
    }

    /// <summary>An environment file passes an unset variable on as an empty entry.</summary>
    [TestCase("")]
    [TestCase("  ")]
    public void AnEmptyPublicKey_CountsAsNone(string entry)
        => Assert.That(Parameters(entry).ValidAlgorithms, Is.EqualTo(new[] { SecurityAlgorithms.HmacSha256 }));

    [Test]
    public void APublicKeyThatCannotBeRead_StopsTheCall_NamingItsEntry()
    {
        using var keys = new TestJwtKeyPair();

        var thrown = Assert.Throws<InvalidOperationException>(() => Configure(publicKeys: [keys.PublicKey, "not a key"]));

        Assert.That(thrown!.Message, Does.Contain("JwtSettings:PublicKeys:1"));
    }

    /// <summary>Without the index the configuration has no list, and the key would be ignored without a word.</summary>
    [Test]
    public void APublicKeyGivenWithoutAnIndex_StopsTheCall()
    {
        using var keys = new TestJwtKeyPair();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["JwtSettings:PublicKeys"] = keys.PublicKey })
            .Build();

        var thrown = Assert.Throws<InvalidOperationException>(() => EShopJwtAuthentication.ReadPublicKeys(configuration));

        Assert.That(thrown!.Message, Does.Contain("JwtSettings__PublicKeys__0"));
    }

    [Test]
    public void AnEmptyJsonList_IsNoKeys()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream("""{ "JwtSettings": { "PublicKeys": [] } }"""u8.ToArray()))
            .Build();

        Assert.That(EShopJwtAuthentication.ReadPublicKeys(configuration), Is.Empty);
    }

    /// <summary>
    /// <c>AddIdentity</c> sets the two schemes one by one, so a call that set only <c>DefaultScheme</c> would leave
    /// Identity authenticating by cookie, and every token there refused.
    /// </summary>
    [Test]
    public void Bearer_ReplacesSchemesSetEarlier()
    {
        var options = Configure(before: services => services.AddAuthentication(o =>
        {
            o.DefaultAuthenticateScheme = "cookie";
            o.DefaultChallengeScheme = "cookie";
        })).GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Multiple(() =>
        {
            Assert.That(options.DefaultAuthenticateScheme, Is.EqualTo(JwtBearerDefaults.AuthenticationScheme));
            Assert.That(options.DefaultChallengeScheme, Is.EqualTo(JwtBearerDefaults.AuthenticationScheme));
        });
    }

    [TestCase(null, "not configured")]
    [TestCase("short", "at least 32 characters")]
    [TestCase("CHANGE_ME_jwt_secret_key_32_chars_min", "placeholder pattern")]
    public void AKeyTheGuardRefuses_StopsTheCall(string? key, string expected)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => Configure(key));

        Assert.That(thrown!.Message, Does.Contain(expected));
    }

    private static TokenValidationParameters Parameters(params string[] publicKeys)
        => Configure(publicKeys: publicKeys).GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

    /// <summary>The keys that would be tried on a token with this header.</summary>
    private static SecurityKey[] KeysFor(TokenValidationParameters parameters, string algorithm, string? keyId = null)
    {
        var token = new JsonWebToken($$"""{"alg":"{{algorithm}}","typ":"JWT"}""", "{}");
        return parameters.IssuerSigningKeyResolver(string.Empty, token, keyId, parameters).ToArray();
    }

    private static ServiceProvider Configure(
        string? key = RealKey, Action<IServiceCollection>? before = null, string[]? publicKeys = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:SecretKey"] = key,
                ["JwtSettings:Issuer"] = "EShop.Identity",
                ["JwtSettings:Audience"] = "EShop.Services"
            })
            .AddInMemoryCollection((publicKeys ?? [])
                .Select((publicKey, index) => KeyValuePair.Create($"JwtSettings:PublicKeys:{index}", (string?)publicKey)))
            .Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(x => x.EnvironmentName).Returns("Production");

        var services = new ServiceCollection();
        services.AddLogging();
        before?.Invoke(services);
        services.AddEShopJwtAuthentication(configuration, environment.Object);
        return services.BuildServiceProvider();
    }
}

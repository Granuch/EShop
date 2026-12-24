using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Identity.IntegrationTests.Helpers;
using EShop.Identity.IntegrationTests.Models;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.JsonWebTokens;

namespace EShop.Identity.IntegrationTests.Auth;

/// <summary>
/// Identity moves from the shared secret to the key pair by one setting, and back by the same one, while people are
/// signed in. Each host here is Identity after one more release, all on one database.
/// </summary>
[TestFixture]
[Category("Integration")]
public class SigningSwitchTests
{
    private const string ProtectedPath = "/api/v1/account/profile";

    private readonly TestJwtKeyPair _keys = new();
    private PostgresIdentityApiFactory _factory = null!;

    [OneTimeSetUp]
    public async Task CreateDatabase()
    {
        _factory = await PostgresIdentityApiFactory.CreateAsync();
        await _factory.InitializeDatabaseAsync();
    }

    [OneTimeTearDown]
    public void Dispose()
    {
        _factory?.Dispose();
        _keys.Dispose();
    }

    [Test]
    public async Task ASession_SurvivesTheSwitch_AndTheWayBack()
    {
        using var before = Release(signingAlgorithm: null);
        using var after = Release("ES256");
        using var beforeClient = before.CreateClient();
        using var afterClient = after.CreateClient();

        var login = await beforeClient.LoginAsync("admin@test.com", "Admin@123456");
        var switched = await RefreshAsync(afterClient, login.RefreshToken);
        var back = await RefreshAsync(beforeClient, switched.RefreshToken);

        Assert.Multiple(() =>
        {
            Assert.That(Header(login.AccessToken), Is.EqualTo(("HS256", "")));
            Assert.That(Header(switched.AccessToken), Is.EqualTo(("ES256", _keys.KeyId)));
            Assert.That(Header(back.AccessToken), Is.EqualTo(("HS256", "")));
        });

        // During a release both versions run, so each has to take the tokens of the other.
        foreach (var client in new[] { beforeClient, afterClient })
        {
            foreach (var token in new[] { login.AccessToken, switched.AccessToken, back.AccessToken })
            {
                Assert.That(await StatusAsync(client, token), Is.EqualTo(HttpStatusCode.OK), Header(token).ToString());
            }
        }
    }

    /// <summary>Identity on the first release: the keys are delivered, and signing is as it was unless told otherwise.</summary>
    private WebApplicationFactory<Program> Release(string? signingAlgorithm)
        => _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("JwtSettings:PublicKeys:0", _keys.PublicKey);
            builder.UseSetting("JwtSettings:PrivateKey", _keys.PrivateKey);

            if (signingAlgorithm is not null)
            {
                builder.UseSetting("JwtSettings:SigningAlgorithm", signingAlgorithm);
            }
        });

    private static async Task<RefreshTokenResponse> RefreshAsync(HttpClient client, string refreshToken)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/refresh-token", new RefreshTokenRequest { RefreshToken = refreshToken });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return (await response.Content.ReadFromJsonAsync<RefreshTokenResponse>())!;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProtectedPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static (string Algorithm, string KeyId) Header(string token)
    {
        var read = new JsonWebToken(token);
        return (read.Alg, read.Kid);
    }
}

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
/// One key pair replaces another while people are signed in. Each host here is Identity after one more release, all on
/// one database; both know both public keys, as the release before the change sees to.
/// </summary>
[TestFixture]
[Category("Integration")]
public class SigningKeyChangeTests
{
    private const string ProtectedPath = "/api/v1/account/profile";

    private readonly TestJwtKeyPair _oldKeys = new();
    private readonly TestJwtKeyPair _newKeys = new();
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
        _oldKeys.Dispose();
        _newKeys.Dispose();
    }

    [Test]
    public async Task ASession_SurvivesTheChange_AndTheWayBack()
    {
        using var before = Release(_oldKeys);
        using var after = Release(_newKeys);
        using var beforeClient = before.CreateClient();
        using var afterClient = after.CreateClient();

        var login = await beforeClient.LoginAsync("admin@test.com", "Admin@123456");
        var switched = await RefreshAsync(afterClient, login.RefreshToken);
        var back = await RefreshAsync(beforeClient, switched.RefreshToken);

        Assert.Multiple(() =>
        {
            Assert.That(Header(login.AccessToken), Is.EqualTo(("ES256", _oldKeys.KeyId)));
            Assert.That(Header(switched.AccessToken), Is.EqualTo(("ES256", _newKeys.KeyId)));
            Assert.That(Header(back.AccessToken), Is.EqualTo(("ES256", _oldKeys.KeyId)));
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

    /// <summary>Identity signing with this pair.</summary>
    private WebApplicationFactory<Program> Release(TestJwtKeyPair signingKeys)
        => _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("JwtSettings:PublicKeys:0", _oldKeys.PublicKey);
            builder.UseSetting("JwtSettings:PublicKeys:1", _newKeys.PublicKey);
            builder.UseSetting("JwtSettings:PrivateKey", signingKeys.PrivateKey);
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

using System.Net;
using System.Net.Http.Json;
using EShop.Identity.Domain.Security;
using EShop.Identity.IntegrationTests.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using IdentityDbContext = EShop.Identity.Infrastructure.Data.IdentityDbContext;

namespace EShop.Identity.IntegrationTests.Auth;

/// <summary>
/// Integration tests for Token Refresh and Revocation endpoints.
///
/// Runs on real PostgreSQL: rotation and revocation go through
/// <c>RefreshTokenRepository.RevokeTokenByHashAtomicallyAsync</c>, whose atomicity comes from a
/// server-side UPDATE's WHERE clause. That used to be forked so tests ran a tracked read-modify
/// loop instead — meaning the exact guarantee these tests exist to check was never actually
/// exercised. The fork is gone, so InMemory can no longer run these at all.
/// </summary>
[TestFixture]
public class TokenTests : PostgresIntegrationTestBase
{
    private const string LoginEndpoint = "/api/v1/auth/login";
    private const string RefreshEndpoint = "/api/v1/auth/refresh-token";
    private const string RevokeEndpoint = "/api/v1/auth/revoke-token";

    private async Task<LoginResponse> LoginAsAdminAsync()
    {
        var loginRequest = new LoginRequest
        {
            Email = "admin@test.com",
            Password = "Admin@123456"
        };

        var response = await Client.PostAsJsonAsync(LoginEndpoint, loginRequest);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    [Test]
    public async Task RefreshToken_WithValidToken_ShouldReturnNewTokens()
    {
        // Arrange
        var loginResult = await LoginAsAdminAsync();
        var request = new RefreshTokenRequest
        {
            RefreshToken = loginResult.RefreshToken
        };

        // Act
        var response = await Client.PostAsJsonAsync(RefreshEndpoint, request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        
        var result = await response.Content.ReadFromJsonAsync<RefreshTokenResponse>();
        result.Should().NotBeNull();
        result!.AccessToken.Should().NotBeNullOrEmpty();
        result.RefreshToken.Should().NotBeNullOrEmpty();
        result.ExpiresIn.Should().BeGreaterThan(0);
        
        // New refresh token should be different (rotation)
        result.RefreshToken.Should().NotBe(loginResult.RefreshToken);
    }

    [Test]
    public async Task RefreshToken_WithInvalidToken_ShouldReturnUnauthorized()
    {
        // Arrange
        var request = new RefreshTokenRequest
        {
            RefreshToken = "invalid-refresh-token"
        };

        // Act
        var response = await Client.PostAsJsonAsync(RefreshEndpoint, request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task RefreshToken_WithEmptyToken_ShouldReturnBadRequest()
    {
        // Arrange
        var request = new RefreshTokenRequest
        {
            RefreshToken = ""
        };

        // Act
        var response = await Client.PostAsJsonAsync(RefreshEndpoint, request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task RefreshToken_WithRevokedToken_ShouldReturnUnauthorized()
    {
        // Arrange
        var loginResult = await LoginAsAdminAsync();
        
        // First, revoke the token
        var revokeRequest = new RevokeTokenRequest
        {
            RefreshToken = loginResult.RefreshToken
        };
        await Client.PostAsJsonAsync(RevokeEndpoint, revokeRequest);

        // Try to refresh with revoked token
        var refreshRequest = new RefreshTokenRequest
        {
            RefreshToken = loginResult.RefreshToken
        };

        // Act
        var response = await Client.PostAsJsonAsync(RefreshEndpoint, refreshRequest);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task RefreshToken_OldTokenIsDead_OnceItsReplacementHasBeenUsed()
    {
        var original = (await LoginAsAdminAsync()).RefreshToken;
        var replacement = await RefreshAsync(original);
        await RefreshAsync(replacement);

        (await StatusOfRefreshAsync(original)).Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// The reply to a refresh can be lost after it is committed: the gateway gives up on a slow answer, or the connection
    /// breaks. The client then holds only the old token, and used to be signed out.
    /// </summary>
    [Test]
    public async Task RefreshToken_WhoseReplyWasLost_CanBeUsedAgain()
    {
        var original = (await LoginAsAdminAsync()).RefreshToken;
        await RefreshAsync(original); // the reply the client never saw

        var second = await RefreshAsync(original);

        second.Should().NotBe(original);
        (await StatusOfRefreshAsync(second)).Should().Be(HttpStatusCode.OK, "the session goes on from the new token");
        (await StatusOfRefreshAsync(original)).Should().Be(HttpStatusCode.Unauthorized, "the client has moved on");
    }

    /// <summary>Two requests that asked at once each got a token. Neither may lose the session because of the other.</summary>
    [Test]
    public async Task RefreshToken_UsedTwice_LeavesBothRepliesUsable()
    {
        var original = (await LoginAsAdminAsync()).RefreshToken;
        var first = await RefreshAsync(original);
        var second = await RefreshAsync(original);

        (await StatusOfRefreshAsync(first)).Should().Be(HttpStatusCode.OK);
        (await StatusOfRefreshAsync(second)).Should().Be(HttpStatusCode.OK);
    }

    /// <summary>Signing out ends the session at once: the token that was replaced a moment ago must not bring it back.</summary>
    [Test]
    public async Task RefreshToken_ReplacedJustBeforeASignOut_DoesNotBringTheSessionBack()
    {
        var original = (await LoginAsAdminAsync()).RefreshToken;
        var replacement = await RefreshAsync(original);
        await Client.PostAsJsonAsync(RevokeEndpoint, new RevokeTokenRequest { RefreshToken = replacement });

        (await StatusOfRefreshAsync(original)).Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>A minute after the refresh the old token is worth nothing, even if its replacement was never used.</summary>
    [Test]
    public async Task RefreshToken_ReplacedLongerAgo_IsDead()
    {
        var original = (await LoginAsAdminAsync()).RefreshToken;
        await RefreshAsync(original);

        var hash = RefreshTokenHasher.Hash(original);
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().RefreshTokens
                .Where(token => token.TokenHash == hash)
                .ExecuteUpdateAsync(set => set.SetProperty(token => token.RevokedAt, DateTime.UtcNow.AddSeconds(-61)));
        }

        (await StatusOfRefreshAsync(original)).Should().Be(HttpStatusCode.Unauthorized);
    }

    private async Task<string> RefreshAsync(string refreshToken)
    {
        var response = await Client.PostAsJsonAsync(RefreshEndpoint, new RefreshTokenRequest { RefreshToken = refreshToken });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<RefreshTokenResponse>())!.RefreshToken;
    }

    private async Task<HttpStatusCode> StatusOfRefreshAsync(string refreshToken)
        => (await Client.PostAsJsonAsync(RefreshEndpoint, new RefreshTokenRequest { RefreshToken = refreshToken })).StatusCode;

    [Test]
    public async Task RevokeToken_WithValidToken_ShouldSucceed()
    {
        // Arrange
        var loginResult = await LoginAsAdminAsync();
        var request = new RevokeTokenRequest
        {
            RefreshToken = loginResult.RefreshToken
        };

        // Act
        var response = await Client.PostAsJsonAsync(RevokeEndpoint, request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task RevokeToken_WithInvalidToken_ShouldStillSucceed()
    {
        // Arrange - Revoking non-existent token should not fail
        var request = new RevokeTokenRequest
        {
            RefreshToken = "non-existent-token"
        };

        // Act
        var response = await Client.PostAsJsonAsync(RevokeEndpoint, request);

        // Assert - Should succeed (idempotent)
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task RevokeToken_WithEmptyToken_ShouldReturnBadRequest()
    {
        // Arrange
        var request = new RevokeTokenRequest
        {
            RefreshToken = ""
        };

        // Act
        var response = await Client.PostAsJsonAsync(RevokeEndpoint, request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task RefreshToken_MultipleRefreshes_ShouldAllSucceed()
    {
        // Arrange
        var loginResult = await LoginAsAdminAsync();
        var currentRefreshToken = loginResult.RefreshToken;

        // Act - Perform multiple refreshes in sequence
        for (int i = 0; i < 3; i++)
        {
            var request = new RefreshTokenRequest
            {
                RefreshToken = currentRefreshToken
            };

            var response = await Client.PostAsJsonAsync(RefreshEndpoint, request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var result = await response.Content.ReadFromJsonAsync<RefreshTokenResponse>();
            result.Should().NotBeNull();
            result!.RefreshToken.Should().NotBe(currentRefreshToken);
            
            // Update for next iteration
            currentRefreshToken = result.RefreshToken;
        }

        // Assert - Final token should still be valid
        var finalRequest = new RefreshTokenRequest
        {
            RefreshToken = currentRefreshToken
        };
        var finalResponse = await Client.PostAsJsonAsync(RefreshEndpoint, finalRequest);
        finalResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

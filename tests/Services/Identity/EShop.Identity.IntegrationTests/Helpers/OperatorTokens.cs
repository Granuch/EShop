using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Helpers;

/// <summary>
/// Signs in an account that exists with exactly the permissions a test names, whatever its roles hold: the caller whose
/// token is older than the last change to their rights. The endpoint policies read the token, so it gets such a caller as
/// far as the handler, which is where the rules about other accounts live.
/// </summary>
internal static class OperatorTokens
{
    public static HttpClient CreateOperatorClient(
        this IdentityApiFactory factory,
        string userId,
        IEnumerable<string>? roles = null,
        IEnumerable<string>? permissions = null)
    {
        var settings = factory.Services.GetRequiredService<IConfiguration>().GetSection("JwtSettings");
        var client = factory.CreateClient();
        client.SetBearerToken(TestAccessToken.Create(
            new TestTokenSettings(settings["SecretKey"]!, settings["Issuer"]!, settings["Audience"]!),
            userId,
            roles,
            permissions));
        return client;
    }
}

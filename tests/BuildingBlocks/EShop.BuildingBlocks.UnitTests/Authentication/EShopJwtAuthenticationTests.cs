using EShop.BuildingBlocks.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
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

    [Test]
    public void OnlyTheAlgorithmOfTheKey_IsAccepted()
    {
        var parameters = Configure().GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;

        Assert.Multiple(() =>
        {
            Assert.That(parameters.ValidAlgorithms, Is.EqualTo(new[] { SecurityAlgorithms.HmacSha256 }));
            Assert.That(parameters.IssuerSigningKey, Is.InstanceOf<SymmetricSecurityKey>());
            Assert.That(parameters.RequireSignedTokens, Is.True);
        });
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

    private static ServiceProvider Configure(string? key = RealKey, Action<IServiceCollection>? before = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:SecretKey"] = key,
                ["JwtSettings:Issuer"] = "EShop.Identity",
                ["JwtSettings:Audience"] = "EShop.Services"
            })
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

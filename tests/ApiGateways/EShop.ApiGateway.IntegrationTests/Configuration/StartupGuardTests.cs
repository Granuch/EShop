using EShop.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace EShop.ApiGateway.IntegrationTests.Configuration;

/// <summary>
/// docker-ci DC-36. The gateway was the one component that made neither of the two checks its services make: that the key
/// it checks tokens with is one, and that its CORS origins are real. <c>CorsOriginGuard</c> acts only outside Development
/// and Testing, and every other host in this suite runs as Testing, so these tests boot <c>Program.cs</c> as
/// <b>Production</b> (the pattern of Ordering's <c>StartupGuardTests</c>).
///
/// <para><b>How "stopped by the guard" is told apart from "failed for another reason".</b> The guards run while
/// <c>Program.cs</c> composes the host. The factory's test-services callback runs only when <c>Program.cs</c>
/// reaches <c>builder.Build()</c>, after them, and <see cref="ProductionHostFactory.ReachedBuild"/> records that. A
/// refused host never reaches it; the clean-configuration control does. Without that control, a host failing
/// early for an unrelated reason would look exactly like a working guard.</para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class StartupGuardTests
{
    private static string RealKey => TestJwtKeyPair.Shared.PublicKey;
    private const string RealOrigin = "https://shop.eshop-real.test";

    [TestCase("#{JWT_PUBLIC_KEY}#")]
    [TestCase("CHANGE_ME_jwt_public_key")]
    [TestCase("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE")] // cut off
    public void InProduction_TheHostRefusesToStart_WithAPublicKeyThatIsNotOne(string key)
    {
        var (failure, reachedBuild) = StartInProduction(key, RealOrigin);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.False, "the guard runs while the host is composed, before it is built");
            Assert.That(Messages(failure), Has.Some.Contains("JwtSettings:PublicKeys:0 is not a PUBLIC KEY"));
        });
    }

    [Test]
    public void InProduction_TheHostRefusesToStart_WithoutAPublicKey()
    {
        var (failure, reachedBuild) = StartInProduction(string.Empty, RealOrigin);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.False);
            Assert.That(Messages(failure), Has.Some.Contains("JwtSettings:PublicKeys is not configured"));
        });
    }

    [Test]
    public void InProduction_TheHostRefusesToStart_WithAPlaceholderCorsOrigin()
    {
        var (failure, reachedBuild) = StartInProduction(RealKey, "https://your-production-frontend.com");

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.False);
            Assert.That(Messages(failure), Has.Some.Contains("Cors:AllowedOrigins contains the placeholder origin"));
        });
    }

    [Test]
    public void InProduction_ACleanConfiguration_GetsPastBothGuards()
    {
        var (failure, reachedBuild) = StartInProduction(RealKey, RealOrigin);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.True,
                "a real key and a real origin must pass both guards, or the refusals above prove nothing");
            Assert.That(Messages(failure), Has.None.Contains("JwtSettings:PublicKeys"));
            Assert.That(Messages(failure), Has.None.Contains("Cors:AllowedOrigins"));
        });
    }

    private static (Exception? Failure, bool ReachedBuild) StartInProduction(string jwtKey, string origin)
    {
        using var factory = new ProductionHostFactory(jwtKey, origin);
        Exception? failure = null;

        try
        {
            factory.CreateClient().Dispose();
        }
        catch (Exception ex)
        {
            // Only the guards' messages matter; a host that gets past them may still fail for reasons of its own.
            failure = ex;
        }

        return (failure, factory.ReachedBuild);
    }

    private static IEnumerable<string> Messages(Exception? e)
    {
        for (var current = e; current is not null; current = current.InnerException)
        {
            yield return current.Message;

            if (current is AggregateException aggregate)
            {
                foreach (var message in aggregate.InnerExceptions.SelectMany(Messages))
                {
                    yield return message;
                }
            }
        }
    }

    private sealed class ProductionHostFactory(string jwtKey, string origin) : WebApplicationFactory<Program>
    {
        public bool ReachedBuild { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            // UseSetting, not ConfigureAppConfiguration: Program.cs reads both values while composing the host.
            builder.UseSetting("JwtSettings:PublicKeys:0", jwtKey);
            builder.UseSetting("JwtSettings:Issuer", "EShop.Identity");
            builder.UseSetting("JwtSettings:Audience", "EShop.Services");
            builder.UseSetting("Cors:AllowedOrigins:0", origin);

            // Runs when Program.cs calls builder.Build(), i.e. only once both guards have passed.
            builder.ConfigureTestServices(_ => ReachedBuild = true);
        }
    }
}

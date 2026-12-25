using EShop.Catalog.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Catalog.IntegrationTests.Configuration;

/// <summary>
/// A host without a usable public key must not start: it would report healthy and refuse every token. These run
/// <c>Program.cs</c> as <b>Production</b>, as Ordering's do.
///
/// <para><b>How "stopped by the check" is told apart from "failed for another reason".</b> The check runs while
/// <c>Program.cs</c> composes the host; the factory's <c>ConfigureServices</c> callback runs only when it reaches
/// <c>builder.Build()</c>, after it. A refused host never gets there. The control with a real key does.</para>
///
/// <para>Nothing is contacted: the other settings only have to be present, because <c>Program.cs</c> requires them
/// outside Development before it reaches the check.</para>
/// </summary>
[TestFixture]
[Category("Integration")]
public class StartupGuardTests
{
    private static string RealKey => TestJwtKeyPair.Shared.PublicKey;

    [TestCase("#{JWT_PUBLIC_KEY}#")]
    [TestCase("CHANGE_ME_jwt_public_key")]
    [TestCase("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE")] // cut off
    public void InProduction_TheHostRefusesToStart_WithAPublicKeyThatIsNotOne(string key)
        => AssertRefused(key, "JwtSettings:PublicKeys:0 is not a PUBLIC KEY");

    [Test]
    public void InProduction_TheHostRefusesToStart_WithoutAPublicKey()
        => AssertRefused(string.Empty, "JwtSettings:PublicKeys is not configured");

    [Test]
    public void InProduction_ARealPublicKey_GetsPastTheCheck()
    {
        var (messages, reachedBuild) = StartInProduction(RealKey);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.True,
                "a real key must pass the check, or the refusals above prove nothing: " + string.Join(" | ", messages));
            Assert.That(messages, Has.None.Contains("JwtSettings:PublicKeys"));
        });
    }

    private static void AssertRefused(string key, string expectedMessage)
    {
        var (messages, reachedBuild) = StartInProduction(key);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.False, "the check runs while the host is composed, before it is built");
            Assert.That(messages, Has.Some.Contains(expectedMessage));
        });
    }

    private static (IReadOnlyList<string> Messages, bool ReachedBuild) StartInProduction(string jwtKey)
    {
        using var factory = new ProductionHostFactory(jwtKey);

        try
        {
            factory.CreateClient().Dispose();
            return ([], factory.ReachedBuild);
        }
        catch (Exception ex)
        {
            // Only the check's message matters; a host that gets past it may still fail for reasons of its own.
            return (Messages(ex).ToList(), factory.ReachedBuild);
        }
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

    private sealed class ProductionHostFactory(string jwtKey) : CatalogApiFactory
    {
        public bool ReachedBuild { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.UseEnvironment("Production");
            builder.UseSetting("JwtSettings:PublicKeys:0", jwtKey);
            builder.UseSetting("JwtSettings:Issuer", "EShop.Identity");
            builder.UseSetting("JwtSettings:Audience", "EShop.Services");
            builder.UseSetting("Cors:AllowedOrigins:0", "https://shop.eshop-real.test");

            // Required outside Development before Program.cs reaches the check; never contacted. Redis stays empty, which
            // Catalog allows.
            builder.UseSetting("ConnectionStrings:CatalogDb", "Host=catalog-db.invalid;Database=catalog;Username=u;Password=p");
            builder.UseSetting("RabbitMQ:Host", "rabbitmq.invalid");
            builder.UseSetting("RabbitMQ:Username", "u");
            builder.UseSetting("RabbitMQ:Password", "p");
            // Should a host ever get as far as starting, do not wait for a broker that does not exist.
            builder.UseSetting("RabbitMQ:WaitUntilStarted", "false");
        }

        protected override void ConfigureTestServices(IServiceCollection services) => ReachedBuild = true;
    }
}

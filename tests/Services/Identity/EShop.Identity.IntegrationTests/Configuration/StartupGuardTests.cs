using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace EShop.Identity.IntegrationTests.Configuration;

/// <summary>
/// The JWT key check acts only outside Development and Testing, and every other host in this suite runs as Testing, so
/// no other test could see it go. These run <c>Program.cs</c> as <b>Production</b>, as Ordering's do.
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
    private const string RealKey = "k7Qp2vXw9sLm4tRz8bNc6yHd3fJg5aUe1oWi0";

    [TestCase("#{JWT_SECRET_KEY}#-and-enough-padding-to-pass")]
    [TestCase("CHANGE_ME_jwt_secret_key_of_at_least_32_chars")]
    [TestCase("LOCAL_jwt_secret_key_of_at_least_32_characters")]
    [TestCase("REPLACE_WITH_a_real_jwt_secret_of_32_chars")]
    [TestCase("YOUR_JWT_SECRET_GOES_HERE_at_least_32_chars")]
    [TestCase("some-TestKey-jwt-secret-of-at-least-32-chars")]
    [TestCase("a-placeholder-jwt-secret-of-at-least-32-chars")]
    public void InProduction_TheHostRefusesToStart_WithAPlaceholderJwtKey(string key)
        => AssertRefused(key, "JWT SecretKey contains placeholder pattern");

    [Test]
    public void InProduction_TheHostRefusesToStart_WithAJwtKeyShorterThan32Characters()
        => AssertRefused(RealKey[..31], "at least 32 characters");

    [Test]
    public void InProduction_TheHostRefusesToStart_WithoutAJwtKey()
        => AssertRefused(string.Empty, "JWT SecretKey is not configured");

    [Test]
    public void InProduction_ARealJwtKey_GetsPastTheCheck()
    {
        var (messages, reachedBuild) = StartInProduction(RealKey);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.True,
                "a real key must pass the check, or the refusals above prove nothing: " + string.Join(" | ", messages));
            Assert.That(messages, Has.None.Contains("JWT SecretKey"));
        });
    }

    /// <summary>
    /// The settings Identity signs with are read while the host is composed as well. A host that found out at the first
    /// sign-in would have replaced a working one by then.
    /// </summary>
    [Test]
    public void InProduction_TheHostRefusesToStart_WhenItCannotSignAsItIsTold()
    {
        using var keys = new TestJwtKeyPair();

        Assert.Multiple(() =>
        {
            AssertRefused(RealKey, "JwtSettings:PrivateKey is not configured",
                ("SigningAlgorithm", "ES256"), ("PublicKeys:0", keys.PublicKey));
            AssertRefused(RealKey, "JwtSettings:PrivateKey is not a PRIVATE KEY",
                ("PrivateKey", "#{JWT_PRIVATE_KEY}#"));
            AssertRefused(RealKey, "is not in JwtSettings:PublicKeys",
                ("SigningAlgorithm", "ES256"), ("PrivateKey", keys.PrivateKey));
            AssertRefused(RealKey, "JwtSettings:SigningAlgorithm must be HS256 or ES256",
                ("SigningAlgorithm", "RS256"));
        });
    }

    [Test]
    public void InProduction_AKeyPair_GetsPastTheCheck()
    {
        using var keys = new TestJwtKeyPair();

        var (messages, reachedBuild) = StartInProduction(RealKey,
            ("SigningAlgorithm", "ES256"), ("PrivateKey", keys.PrivateKeyPem), ("PublicKeys:0", keys.PublicKeyPem));

        Assert.That(reachedBuild, Is.True, string.Join(" | ", messages));
    }

    private static void AssertRefused(string key, string expectedMessage, params (string Name, string Value)[] jwtSettings)
    {
        var (messages, reachedBuild) = StartInProduction(key, jwtSettings);

        Assert.Multiple(() =>
        {
            Assert.That(reachedBuild, Is.False, "the check runs while the host is composed, before it is built");
            Assert.That(messages, Has.Some.Contains(expectedMessage));
        });
    }

    private static (IReadOnlyList<string> Messages, bool ReachedBuild) StartInProduction(
        string jwtKey, params (string Name, string Value)[] jwtSettings)
    {
        using var factory = new ProductionHostFactory(jwtKey, jwtSettings);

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

    private sealed class ProductionHostFactory(string jwtKey, (string Name, string Value)[] jwtSettings) : IdentityApiFactory
    {
        public bool ReachedBuild { get; private set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.UseEnvironment("Production");
            builder.UseSetting("JwtSettings:SecretKey", jwtKey);
            builder.UseSetting("JwtSettings:Issuer", "EShop.Identity");
            builder.UseSetting("JwtSettings:Audience", "EShop.Services");
            foreach (var (name, value) in jwtSettings)
            {
                builder.UseSetting($"JwtSettings:{name}", value);
            }

            builder.UseSetting("Cors:AllowedOrigins:0", "https://shop.eshop-real.test");

            // Required outside Development before Program.cs reaches the check; never contacted.
            builder.UseSetting("ConnectionStrings:IdentityDb", "Host=identity-db.invalid;Database=identity;Username=u;Password=p");
            builder.UseSetting("ConnectionStrings:Redis", "redis.invalid:6379,abortConnect=false");
            builder.UseSetting("InternalServiceAuth:ApiKey", "m4Rt8xQz2LwN6vKp9sJd3fHb7gYc1eUa");
            builder.UseSetting("RabbitMQ:Host", "rabbitmq.invalid");
            builder.UseSetting("RabbitMQ:Username", "u");
            builder.UseSetting("RabbitMQ:Password", "p");
            // Should a host ever get as far as starting, do not wait for a broker that does not exist.
            builder.UseSetting("RabbitMQ:WaitUntilStarted", "false");
        }

        protected override void ConfigureTestServices(IServiceCollection services) => ReachedBuild = true;
    }
}

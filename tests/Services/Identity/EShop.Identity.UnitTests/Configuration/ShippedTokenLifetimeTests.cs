using System.Text.Json;
using EShop.Identity.Infrastructure.Configuration;

namespace EShop.Identity.UnitTests.Configuration;

/// <summary>
/// How long an access token lives, in every place that sets it. The services check a token on their own and never ask
/// Identity, so this is also how long a role that was taken away keeps working. Compose and Kubernetes pass the setting
/// explicitly, so changing the code or <c>appsettings.json</c> alone would change nothing in a running stack.
/// </summary>
[TestFixture]
public class ShippedTokenLifetimeTests
{
    private const int Minutes = 15;

    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Test]
    public void TheCodeDefault()
        => Assert.That(new JwtSettings().AccessTokenExpirationMinutes, Is.EqualTo(Minutes));

    [TestCase("appsettings.json")]
    [TestCase("appsettings.Development.json")]
    [TestCase("appsettings.Production.json")]
    [TestCase("appsettings.Testing.json")]
    public void TheServiceSettings(string file)
    {
        var path = Path.Combine(RepositoryRoot, "src", "Services", "Identity", "EShop.Identity.API", file);
        using var settings = JsonDocument.Parse(
            File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        Assert.That(
            settings.RootElement.GetProperty("JwtSettings").GetProperty("AccessTokenExpirationMinutes").GetInt32(),
            Is.EqualTo(Minutes));
    }

    [TestCase("docker-compose.yml", "JwtSettings__AccessTokenExpirationMinutes: ${JWT_ACCESS_TOKEN_EXPIRATION:-15}")]
    [TestCase(".env.example", "JWT_ACCESS_TOKEN_EXPIRATION=15")]
    [TestCase("deploy/base/apps/kustomization.yaml", "- JwtSettings__AccessTokenExpirationMinutes=15")]
    public void TheDeploymentSettings(string file, string line)
        => Assert.That(File.ReadAllLines(Path.Combine(RepositoryRoot, file)).Select(l => l.Trim()), Has.One.EqualTo(line));

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EShop.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("EShop.slnx not found above the test directory.");
    }
}

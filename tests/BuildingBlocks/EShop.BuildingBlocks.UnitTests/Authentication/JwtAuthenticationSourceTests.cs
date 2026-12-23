using System.Text.RegularExpressions;

namespace EShop.BuildingBlocks.UnitTests.Authentication;

/// <summary>
/// Token validation used to be written out in seven <c>Program.cs</c> files, and a rule added to one of them, such as
/// the pinned algorithm, did not reach the others. This reads the source and fails when a second copy appears.
/// </summary>
[TestFixture]
public class JwtAuthenticationSourceTests
{
    private const string TheSharedOne = "src/BuildingBlocks/EShop.BuildingBlocks.Infrastructure/Authentication/EShopJwtAuthentication.cs";

    private static readonly Regex OwnSetup =
        new(@"\bAddJwtBearer\s*\(|\bnew\s+TokenValidationParameters\b|\bTokenValidationParameters\s*=(?!=)");

    [Test]
    public void OnlyTheSharedMethod_SetsUpTokenValidation()
        => Assert.That(SourceFiles().Where(file => OwnSetup.IsMatch(file.Text)).Select(file => file.Path),
            Is.EqualTo(new[] { TheSharedOne }),
            "call AddEShopJwtAuthentication instead; a component's own setup misses whatever is added there next");

    [Test]
    public void EveryComponent_CallsTheSharedMethod()
    {
        var entryPoints = SourceFiles().Where(file => file.Path.EndsWith("/Program.cs", StringComparison.Ordinal)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(entryPoints, Has.Count.EqualTo(7), "the gateway and six services");
            Assert.That(entryPoints.Where(file => !file.Text.Contains(".AddEShopJwtAuthentication(")).Select(file => file.Path), Is.Empty);
        });
    }

    private static IEnumerable<(string Path, string Text)> SourceFiles()
    {
        var root = RepositoryRoot();

        return Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path: Path.GetRelativePath(root, path).Replace('\\', '/'), Full: path))
            .Where(file => !file.Path.Contains("/bin/") && !file.Path.Contains("/obj/"))
            .Select(file => (file.Path, File.ReadAllText(file.Full)));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EShop.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("EShop.slnx not found above the test directory.");
    }
}

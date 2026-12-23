using System.Text.RegularExpressions;
using EShop.BuildingBlocks.Infrastructure.Authorization;

namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// The admin panel has its own copy of the vocabulary (<c>ui/lib/admin/permissions.ts</c>), because no endpoint returns
/// it. A permission missing there would be a box the role editor never shows, and a role that holds it could not be
/// edited; a wrong read rule would let an operator tick a set that Identity refuses. The panel has no tests of its own,
/// so this one reads the file.
/// </summary>
[TestFixture]
public partial class AdminPanelPermissionsTests
{
    private static readonly Lazy<string> Source =
        new(() => File.ReadAllText(Path.Combine(RepositoryRoot(), "ui", "lib", "admin", "permissions.ts")));

    [Test]
    public void ThePanel_KnowsEveryPermission_InTheOrderOfTheVocabulary()
    {
        Assert.That(Names(Declaration("PERMISSIONS")), Is.EqualTo(EShopPermissions.All));
    }

    [Test]
    public void TheRoleEditor_ShowsEveryPermission_ExactlyOnce()
    {
        var shown = GroupItem().Matches(Declaration("PERMISSION_GROUPS")).Select(match => match.Groups[1].Value);

        Assert.That(shown, Is.EquivalentTo(EShopPermissions.All));
    }

    [Test]
    public void TheRoleEditor_TicksTheReads_ThatIdentityAsksFor()
    {
        var rules = ReadRule().Matches(Declaration("REQUIRED_READ"))
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);

        Assert.That(rules, Is.EquivalentTo(EShopPermissions.RequiredRead));
    }

    /// <summary>The value of one exported constant: from its <c>=</c> to the line that closes it.</summary>
    private static string Declaration(string name)
    {
        var match = Regex.Match(
            Source.Value, $@"^export const {name}\b[^=]*=(.*?)^[\]}}];", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.That(match.Success, Is.True, $"{name} was not found in ui/lib/admin/permissions.ts");

        return match.Groups[1].Value;
    }

    private static IEnumerable<string> Names(string declaration) =>
        Name().Matches(declaration).Select(match => match.Groups[1].Value);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EShop.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"EShop.slnx was not found above {AppContext.BaseDirectory}");
    }

    [GeneratedRegex("\"([a-z]+\\.[a-z]+)\"")]
    private static partial Regex Name();

    [GeneratedRegex("permission: \"([^\"]+)\"")]
    private static partial Regex GroupItem();

    [GeneratedRegex("\"([^\"]+)\": \"([^\"]+)\"")]
    private static partial Regex ReadRule();
}

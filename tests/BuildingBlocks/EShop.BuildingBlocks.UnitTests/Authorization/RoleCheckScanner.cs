using System.Text.Json;
using System.Text.RegularExpressions;
using EShop.BuildingBlocks.Infrastructure.Authorization;

namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>A place in <c>src</c> that decides something by role.</summary>
/// <param name="File">Path from the repository root, with forward slashes.</param>
/// <param name="Line">One-based line, for the reader; not part of the comparison, because any edit above moves it.</param>
/// <param name="Code">The line itself, without comments and with whitespace collapsed.</param>
internal sealed record RoleCheck(string File, int Line, string Code);

/// <summary>
/// Finds role checks in source text. It looks for the ways one can be written, not for the ways it is written today:
/// every authorization API that takes a role, whatever its argument; every read of a role claim; every string equal to
/// the name of a role that carries permissions from the start, which covers a policy named after it; every use of
/// Identity's constants for those names; every policy that admits "or an admin"; and every <c>IsAdmin</c>-style member.
///
/// <para>
/// It works on text rather than on endpoint metadata because half of the checks are not on an endpoint: they sit in a
/// handler, a resolver or a command, where a running host does not show them. It guards against habit and oversight,
/// not against someone hiding a check on purpose, for instance by assembling a role name from pieces.
/// </para>
///
/// <para>
/// <b>What it cannot see</b> is a new endpoint inside a group or controller whose one listed line already covers it. The
/// services' own integration suites do: each lists its endpoints with the policy they carry and fails on one more.
/// </para>
/// </summary>
internal static class RoleCheckScanner
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    /// <summary>Searched in code only, so a comment or a log message cannot match.</summary>
    private static readonly Regex[] CodePatterns =
    [
        // The APIs that take a role. The name alone is enough: whatever the argument is, this is a role check.
        new(@"\bRequireRole\b", Options),
        new(@"\bIsInRole(Async)?\b", Options),
        new(@"\bRolesAuthorizationRequirement\b", Options),

        // Authorization data built by hand or by a subclass, where Roles can be set out of sight of [Authorize(...)].
        new(@"\b(AuthorizeAttribute|IAuthorizeData)\b", Options),

        // Reading or renaming the role claim, also through an alias or a static import of ClaimTypes.
        new(@"\bClaimTypes\s*\.\s*Role\b", Options),
        new(@"\b(Default)?RoleClaimType\b", Options),
        new(@"\busing\s+(static\s+|\w+\s*=\s*)[\w.:]*\bClaimTypes\b", Options),

        // The administrator role by its constant, and any role by Identity's.
        new(@"\bAdminRole\b", Options),
        new(@"\bBuiltInRoles\b", Options),

        // IsAdmin(), isAdmin, RequesterIsAdmin: a role check's result, kept under a role's name.
        new(@"\b\w*[iI]sAdmin\w*", Options),

        // A policy whose rule is "the owner, or an admin", named by its requirement's constant.
        new(@"\b\w*OrAdmin\w*\s*\.\s*PolicyName\b", Options)
    ];

    private static readonly Regex AuthorizeUsage = new(@"\bAuthorize\s*\(", Options);
    private static readonly Regex RolesAssignment = new(@"\bRoles\s*=(?!=)", Options);
    private static readonly Regex OrAdminPolicy = new(@"^\w*OrAdmin\w*$", Options);
    private static readonly Regex RoleClaimName = new(@"^(role|https?://\S+/claims/role)$", Options);

    private static readonly Regex AnyRoleClaimName = new("^roles?$", Options | RegexOptions.IgnoreCase);

    /// <summary>The text before a literal that is an argument naming a claim type, or is compared with something.</summary>
    private static readonly Regex ClaimLookup = new(@"(\b(FindFirst|FindFirstValue|FindAll|HasClaim|RequireClaim|Claim|Equals)\s*\(|[=!]=)\s*$", Options);

    /// <summary>Every role check in the <c>.cs</c> files and settings of <c>src</c>, and the files that were read.</summary>
    public static (IReadOnlyList<RoleCheck> Checks, IReadOnlyList<string> FilesRead) ScanSource(string repositoryRoot)
    {
        var checks = new List<RoleCheck>();
        var filesRead = new List<string>();

        foreach (var path in Directory.EnumerateFiles(Path.Combine(repositoryRoot, "src"), "*", SearchOption.AllDirectories)
                     .Order(StringComparer.Ordinal))
        {
            var file = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
            if (file.Contains("/bin/", StringComparison.OrdinalIgnoreCase) || file.Contains("/obj/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".cs":
                    checks.AddRange(ScanCode(file, File.ReadAllText(path)));
                    filesRead.Add(file);
                    break;
                case ".json":
                    checks.AddRange(ScanSettings(file, File.ReadAllText(path)));
                    filesRead.Add(file);
                    break;
            }
        }

        return (checks, filesRead);
    }

    /// <summary>The role checks in one C# file, one per line of code however many patterns that line matches.</summary>
    public static IReadOnlyList<RoleCheck> ScanCode(string file, string text)
    {
        CSharpSourceText source;
        try
        {
            source = new CSharpSourceText(text);
        }
        catch (FormatException exception)
        {
            throw new FormatException($"{file} could not be read as C#, so its role checks are unknown. {exception.Message}", exception);
        }

        var offsets = CodePatterns.SelectMany(pattern => pattern.Matches(source.Code).Select(match => match.Index))
            .Concat(AuthorizeUsage.Matches(source.Code)
                .Where(match => RolesAssignment.IsMatch(ArgumentsAt(source.Code, match.Index + match.Length - 1)))
                .Select(match => match.Index))
            .Concat(source.Literals.Where(literal => NamesARole(source.Code, literal)).Select(literal => literal.Start));

        return offsets
            .GroupBy(source.LineOf)
            .OrderBy(line => line.Key)
            .Select(line => new RoleCheck(file, line.Key, source.LineText(line.First())))
            .ToList();
    }

    /// <summary>The settings in one JSON file whose value is a role or an "or admin" policy, such as a gateway route's.</summary>
    public static IReadOnlyList<RoleCheck> ScanSettings(string file, string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        return Values(document.RootElement, path: "")
            .Where(setting => IsKnownRole(setting.Value) || OrAdminPolicy.IsMatch(setting.Value))
            .Select(setting => new RoleCheck(file, 0, $"{setting.Path} = {setting.Value}"))
            .ToList();
    }

    private static bool NamesARole(string code, CSharpSourceText.Literal literal)
        => IsKnownRole(literal.Value)
           || OrAdminPolicy.IsMatch(literal.Value)
           || RoleClaimName.IsMatch(literal.Value)
           // "roles" is also a table and "Role" an audited entity, so these count only where a claim type is looked up
           // or compared. Looking one up ignores case, so the casing says nothing there.
           || (AnyRoleClaimName.IsMatch(literal.Value) && ClaimLookup.IsMatch(code[..literal.Start]));

    /// <summary>
    /// The roles with a bundle, read from the bundles, and the ones that Identity creates with stored permissions. The
    /// second list is written out because this project does not reference Identity; Identity's own tests compare the two.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownRoles =
        [.. RolePermissionBundles.KnownRoles, "CatalogManager", "OrderManager", "Support"];

    private static bool IsKnownRole(string value) => KnownRoles.Contains(value, StringComparer.OrdinalIgnoreCase);

    /// <summary>The text between the parenthesis at <paramref name="open"/> and the one that closes it.</summary>
    private static string ArgumentsAt(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            depth += code[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return code[open..i];
            }
        }

        return code[open..];
    }

    private static IEnumerable<(string Path, string Value)> Values(JsonElement element, string path)
        => element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject()
                .SelectMany(property => Values(property.Value, path.Length == 0 ? property.Name : $"{path}:{property.Name}")),
            JsonValueKind.Array => element.EnumerateArray().SelectMany((item, index) => Values(item, $"{path}:{index}")),
            JsonValueKind.String => [(path, element.GetString()!)],
            _ => []
        };
}

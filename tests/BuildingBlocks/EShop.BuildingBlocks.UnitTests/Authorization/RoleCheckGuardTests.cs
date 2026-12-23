using EShop.BuildingBlocks.Infrastructure.Authorization;

namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// Keeps role checks from coming back: every access decision asks for a permission (ADR-008). A new check by role
/// compiles, works for every administrator and passes every test that signs in as one; what it does is refuse an operator
/// who holds the right permission. Nothing else notices, so this reads the source and compares it with <see cref="RoleCheckBaseline"/>.
/// </summary>
[TestFixture]
public class RoleCheckGuardTests
{
    private static readonly Lazy<(IReadOnlyList<RoleCheck> Checks, IReadOnlyList<string> FilesRead)> Source =
        new(() => RoleCheckScanner.ScanSource(RepositoryRoot()));

    // ---------- the source against the list ----------

    [Test]
    public void TheSource_ContainsNoRoleCheck_ThatIsNotListed()
    {
        Assert.That(Unlisted(Source.Value.Checks, Listed()), Is.Empty,
            "an access decision asks for a permission, not a role: RequireAuthorization(EShopPermissions.X) on an endpoint, "
            + "user.HasPermission(EShopPermissions.X) in code. Only a line that names a role without deciding access by it "
            + "belongs in RoleCheckBaseline.Permitted; Remaining stays empty");
    }

    [Test]
    public void TheList_NamesNoRoleCheck_ThatIsGone()
    {
        // Without this a removed check would leave a free place for a new one just like it.
        Assert.That(Stale(Source.Value.Checks, Listed()), Is.Empty,
            "these checks are no longer in src; delete them from RoleCheckBaseline");
    }

    [Test]
    public void EveryProject_IsRead()
    {
        // The two tests above say nothing about a project the scan never opened, and with a list this short
        // they would hardly notice that it opened none.
        var root = RepositoryRoot();
        var unread = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(project => Path.GetRelativePath(root, Path.GetDirectoryName(project)!).Replace('\\', '/') + "/")
            .Where(project => !Source.Value.FilesRead.Any(file => file.StartsWith(project, StringComparison.Ordinal) && file.EndsWith(".cs")))
            .ToList();

        Assert.That(Source.Value.FilesRead, Is.Not.Empty);
        Assert.That(unread, Is.Empty);
    }

    // ---------- the scanner finds every way to write one ----------

    [TestCase("""app.MapGet("/x", H).RequireAuthorization("Admin");""", TestName = "Finds_APolicyNamedAfterTheRole")]
    [TestCase("""app.MapGet("/x", H).RequireAuthorization(policy => policy.RequireRole("Auditor"));""", TestName = "Finds_RequireRole_WithAnyRole")]
    [TestCase("""options.AddPolicy("Staff", policy => policy.RequireRole(roles));""", TestName = "Finds_RequireRole_WithAVariable")]
    [TestCase("""options.AddPolicy("Staff", p => p.Requirements.Add(new RolesAuthorizationRequirement(names)));""", TestName = "Finds_TheRequirementItself")]
    [TestCase("""if (user.IsInRole(name)) return;""", TestName = "Finds_IsInRole_WithAVariable")]
    [TestCase("""if (user.IsInRole ( "Support" )) return;""", TestName = "Finds_IsInRole_WithSpaces")]
    [TestCase("""Func<string, bool> check = user.IsInRole;""", TestName = "Finds_IsInRole_AsAMethodGroup")]
    [TestCase("""if (await userManager.IsInRoleAsync(user, name)) return;""", TestName = "Finds_IsInRoleAsync")]
    [TestCase("""[Authorize(Roles = "Support")] class C;""", TestName = "Finds_AuthorizeRoles")]
    [TestCase("""[Authorize(Roles = Names.Staff)] class C;""", TestName = "Finds_AuthorizeRoles_FromAConstant")]
    [TestCase("""[Authorize(Policy = nameof(P), AuthenticationSchemes = "Bearer", Roles = X)] class C;""", TestName = "Finds_AuthorizeRoles_AfterOtherArguments")]
    [TestCase("[Authorize(\n    Policy = P,\n    Roles = X)]\nclass C;", TestName = "Finds_AuthorizeRoles_OverSeveralLines")]
    [TestCase("""[ApiController, Authorize(Roles = X)] class C;""", TestName = "Finds_AuthorizeRoles_BesideAnotherAttribute")]
    [TestCase("""[Authorize("Admin")] class C;""", TestName = "Finds_AuthorizeByTheRolesPolicy")]
    [TestCase("""var data = new AuthorizeAttribute { Roles = X };""", TestName = "Finds_AnAuthorizeAttributeBuiltByHand")]
    [TestCase("""class StaffOnly : AuthorizeAttribute { public StaffOnly() { Roles = X; } }""", TestName = "Finds_ASubclassOfAuthorize")]
    [TestCase("""if (user.HasClaim(ClaimTypes.Role, x)) return;""", TestName = "Finds_ReadingTheRoleClaim")]
    [TestCase("""policy.RequireClaim("role", x);""", TestName = "Finds_TheShortRoleClaim")]
    [TestCase("""if (claim.Type == "roles") return;""", TestName = "Finds_ThePluralRoleClaim")]
    [TestCase("""if (user.HasClaim("Role", x)) return;""", TestName = "Finds_TheRoleClaimInAnyCase")]
    [TestCase("""policy.RequireClaim("http://schemas.microsoft.com/ws/2008/06/identity/claims/role", x);""", TestName = "Finds_TheRoleClaimUri")]
    [TestCase("""user.HasClaim(identity.RoleClaimType, x);""", TestName = "Finds_TheIdentitysRoleClaimType")]
    [TestCase("""using static System.Security.Claims.ClaimTypes;""", TestName = "Finds_AStaticImportOfClaimTypes")]
    [TestCase("""using C = System.Security.Claims.ClaimTypes;""", TestName = "Finds_AnAliasOfClaimTypes")]
    [TestCase("""if (roles.Contains("Admin")) return;""", TestName = "Finds_TheRoleNameInAnyComparison")]
    [TestCase("""if (role.Equals("admin", StringComparison.OrdinalIgnoreCase)) return;""", TestName = "Finds_TheRoleNameInAnyCase")]
    [TestCase("""const string Name = @"Admin";""", TestName = "Finds_TheRoleNameInAVerbatimString")]
    [TestCase("const string Name = \"\"\"Admin\"\"\";", TestName = "Finds_TheRoleNameInARawString")]
    [TestCase("""if (roles.Contains(RolePermissionBundles.AdminRole)) return;""", TestName = "Finds_TheRoleConstant")]
    [TestCase("""if (roles.Contains(BuiltInRoles.Support)) return;""", TestName = "Finds_IdentitysRoleConstants")]
    [TestCase("""if (role == "OrderManager") return;""", TestName = "Finds_AnOperatorRolesName")]
    [TestCase("""public static bool IsAdmin(this ClaimsPrincipal user) => Check(user);""", TestName = "Finds_AnIsAdminHelper")]
    [TestCase("""if (!request.RequesterIsAdmin) return;""", TestName = "Finds_AnIsAdminFlag")]
    [TestCase("""app.MapGet("/x", H).RequireAuthorization("OrderOwnerOrAdmin");""", TestName = "Finds_AnOwnerOrAdminPolicy")]
    [TestCase("""app.MapGet("/x", H).RequireAuthorization(OwnerOrAdminReadRequirement.PolicyName);""", TestName = "Finds_AnOwnerOrAdminPolicy_ByItsConstant")]
    [TestCase("""logger.LogInformation($"caller {(user.IsInRole(name) ? 1 : 0)}");""", TestName = "Finds_ACheckInsideAnInterpolatedString")]
    [TestCase("""var url = "https://x"; if (user.IsInRole(name)) return;""", TestName = "Finds_ACheckAfterAStringThatLooksLikeAComment")]
    [TestCase("""var quote = '"'; if (user.IsInRole(name)) return; // "end""", TestName = "Finds_ACheckAfterAQuoteCharacter")]
    [TestCase("#if DEBUG\nif (user.IsInRole(name)) return;\n#endif", TestName = "Finds_ACheckUnderAConditionalSymbol")]
    public void TheScanner_Finds(string code)
    {
        Assert.That(RoleCheckScanner.ScanCode("File.cs", code), Has.Count.EqualTo(1));
    }

    [TestCase("""app.MapGet("/x", H).RequireAuthorization(EShopPermissions.CatalogWrite);""", TestName = "Ignores_APermissionPolicy")]
    [TestCase("""if (user.HasPermission(EShopPermissions.OrdersRead)) return;""", TestName = "Ignores_HasPermission")]
    [TestCase("""[Authorize(Policy = EShopPermissions.UsersRead)] class C;""", TestName = "Ignores_AuthorizeByPolicy")]
    [TestCase("""[Authorize] class C { object M() => new Dto { Roles = names }; }""", TestName = "Ignores_ARolesPropertyOfSomethingElse")]
    [TestCase("""// user.IsInRole("Admin")""", TestName = "Ignores_ALineComment")]
    [TestCase("""/// <c>RequireRole("Admin")</c>, which this replaces""", TestName = "Ignores_ADocumentationComment")]
    [TestCase("/* user.IsInRole(\"Admin\")\n   user.IsAdmin() */ var x = 1;", TestName = "Ignores_ABlockComment")]
    [TestCase("#region user.IsInRole isn't here\n#endregion", TestName = "Ignores_ADirective")]
    [TestCase("""logger.LogWarning("IsAdmin was refused by RequireRole");""", TestName = "Ignores_ProseInAString")]
    [TestCase("""var tag = "AdminArea"; var path = "/api/v1/admin/users";""", TestName = "Ignores_WordsThatOnlyContainTheRole")]
    [TestCase("""entity.ToTable("roles");""", TestName = "Ignores_TheRolesTable")]
    [TestCase("""string AuditEntityType => "Role";""", TestName = "Ignores_TheRoleEntityInTheAuditTrail")]
    public void TheScanner_Ignores(string code)
    {
        Assert.That(RoleCheckScanner.ScanCode("File.cs", code), Is.Empty);
    }

    [Test]
    public void EveryRoleThatStartsWithPermissions_IsARoleNameToTheScanner()
    {
        Assert.That(RoleCheckScanner.KnownRoles, Is.SupersetOf(RolePermissionBundles.KnownRoles));
        foreach (var role in RoleCheckScanner.KnownRoles)
        {
            Assert.That(RoleCheckScanner.ScanCode("File.cs", $"Require(\"{role}\");"), Has.Count.EqualTo(1), role);
        }
    }

    [Test]
    public void ASettingThatNamesTheRole_IsFound()
    {
        const string settings = """
            { "Routes": { "x": { "AuthorizationPolicy": "Admin" }, "y": { "AuthorizationPolicy": "AdminArea" } } }
            """;

        Assert.That(RoleCheckScanner.ScanSettings("appsettings.json", settings).Select(check => check.Code),
            Is.EqualTo(new[] { "Routes:x:AuthorizationPolicy = Admin" }));
    }

    [TestCase("var x = \"never closed;\nvar y = 1;")]
    [TestCase("/* never closed")]
    [TestCase("var x = $\"{user.IsInRole(name)")]
    public void SourceTheScannerCannotFollow_FailsInsteadOfPassing(string code)
    {
        Assert.Throws<FormatException>(() => RoleCheckScanner.ScanCode("File.cs", code));
    }

    // ---------- the comparison ----------

    [Test]
    public void ACheckAddedAnywhere_IsReported_AndSoIsOneRemoved()
    {
        var known = new RoleCheck("src/A.cs", 10, """.RequireAuthorization("Admin")""");
        var listed = RoleCheckBaseline.Parse(RoleCheckBaseline.Format([known]));

        Assert.Multiple(() =>
        {
            Assert.That(Unlisted([known], listed), Is.Empty);
            Assert.That(Stale([known], listed), Is.Empty);

            Assert.That(Unlisted([known with { Line = 99 }], listed), Is.Empty, "moving a check is not adding one");
            Assert.That(Unlisted([known, known with { Line = 20 }], listed), Has.Count.EqualTo(1), "a second copy in the same file");
            Assert.That(Unlisted([known, known with { File = "src/B.cs" }], listed), Has.Count.EqualTo(1), "the same line in another file");
            Assert.That(Unlisted([known, known with { Code = "user.IsInRole(x)" }], listed), Has.Count.EqualTo(1), "another check in the same file");

            Assert.That(Stale([], listed), Has.Count.EqualTo(1));
        });
    }

    // ---------- helpers ----------

    private static Dictionary<(string File, string Code), int> Listed()
        => RoleCheckBaseline.Parse(RoleCheckBaseline.Remaining)
            .Concat(RoleCheckBaseline.Parse(RoleCheckBaseline.Permitted))
            .ToDictionary(line => line.Key, line => line.Value);

    /// <summary>The checks beyond the listed number, with every line they could be: identical lines cannot be told apart.</summary>
    private static List<string> Unlisted(
        IEnumerable<RoleCheck> found, IReadOnlyDictionary<(string File, string Code), int> listed)
        => found
            .GroupBy(check => (check.File, check.Code))
            .Where(group => group.Count() > listed.GetValueOrDefault(group.Key))
            .Select(group => $"{group.Key.File}:{string.Join(',', group.Select(check => check.Line))} "
                + $"has {group.Count()} of '{group.Key.Code}', {listed.GetValueOrDefault(group.Key)} listed")
            .ToList();

    private static List<string> Stale(
        IEnumerable<RoleCheck> found, IReadOnlyDictionary<(string File, string Code), int> listed)
    {
        var counts = found.GroupBy(check => (check.File, check.Code)).ToDictionary(group => group.Key, group => group.Count());

        return listed
            .Where(line => counts.GetValueOrDefault(line.Key) < line.Value)
            .Select(line => $"{line.Key.File} has {counts.GetValueOrDefault(line.Key)} of '{line.Key.Code}', {line.Value} listed")
            .ToList();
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

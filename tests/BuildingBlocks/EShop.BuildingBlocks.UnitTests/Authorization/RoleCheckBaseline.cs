namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// The role checks <c>src</c> is known to contain, compared exactly by <see cref="RoleCheckGuardTests"/>.
///
/// <para>
/// Each file is followed by its lines, indented, as <c>count x code</c>. A line is written without comments and with
/// whitespace collapsed, which is also how a failing test prints it.
/// </para>
/// </summary>
internal static class RoleCheckBaseline
{
    /// <summary>
    /// Access decisions still made by role. <b>Empty since 2026-12-23, and it stays empty</b>: every administrative
    /// decision asks for a permission, so a check that appears here in a failing test has to ask for one too.
    /// </summary>
    public const string Remaining = "";

    /// <summary>
    /// Role vocabulary that is not an access decision and stays: the two places a role becomes permissions, the token's
    /// own role claims, and Identity managing the roles themselves: their names, their starting permissions, which of them
    /// cannot be deleted and which have permissions that cannot be changed.
    /// </summary>
    public const string Permitted = """
        src/BuildingBlocks/EShop.BuildingBlocks.Infrastructure/Authorization/PermissionClaimsPrincipalExtensions.cs
          1 x => user.FindAll(ClaimTypes.Role)
          1 x .Concat(user.FindAll("role"))
        src/BuildingBlocks/EShop.BuildingBlocks.Infrastructure/Authorization/RolePermissionBundles.cs
          1 x public const string AdminRole = "Admin";
          1 x [AdminRole] = EShopPermissions.All.ToHashSet(StringComparer.Ordinal)
        src/Services/Identity/EShop.Identity.API/Infrastructure/HealthChecks/IdentityHealthChecks.cs
          1 x var adminRoleExists = await _roleManager.RoleExistsAsync("Admin");
        src/Services/Identity/EShop.Identity.API/Program.cs
          1 x options.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
        src/Services/Identity/EShop.Identity.Application/Roles/Commands/DeleteRole/DeleteRoleCommandHandler.cs
          1 x if (BuiltInRoles.Contains(role.Name))
        src/Services/Identity/EShop.Identity.Application/Roles/Commands/SetRolePermissions/SetRolePermissionsCommand.cs
          1 x if (BuiltInRoles.HasFixedPermissions(role.Name))
        src/Services/Identity/EShop.Identity.Domain/Security/BuiltInRoles.cs
          1 x public static class BuiltInRoles
          1 x public const string Admin = "Admin";
          1 x public const string CatalogManager = "CatalogManager";
          1 x public const string OrderManager = "OrderManager";
          1 x public const string Support = "Support";
        src/Services/Identity/EShop.Identity.Infrastructure/Data/OperatorRoleDefaults.cs
          1 x new(BuiltInRoles.CatalogManager,
          1 x new(BuiltInRoles.OrderManager,
          1 x new(BuiltInRoles.Support,
        src/Services/Identity/EShop.Identity.Infrastructure/Data/SeedData.cs
          1 x var roles = new[] { BuiltInRoles.Admin, BuiltInRoles.User };
          1 x FirstName = "Admin",
          1 x await userManager.AddToRoleAsync(adminUser, BuiltInRoles.Admin);
        src/Services/Identity/EShop.Identity.Infrastructure/Services/RolePermissionResolver.cs
          1 x .Where(role => !BuiltInRoles.HasFixedPermissions(role))
          1 x || (stored.Contains(permission) && !BuiltInRoles.HasFixedPermissions(role)))
        src/Services/Identity/EShop.Identity.Infrastructure/Services/TokenService.cs
          1 x claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        """;

    /// <summary>Reads a list above into the number of times each line of each file is expected.</summary>
    public static IReadOnlyDictionary<(string File, string Code), int> Parse(string list)
    {
        var expected = new Dictionary<(string File, string Code), int>();
        string? file = null;

        foreach (var line in list.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0))
        {
            if (!char.IsWhiteSpace(line[0]))
            {
                file = line;
                continue;
            }

            var parts = line.Trim().Split(" x ", 2);
            if (file is null || parts.Length != 2 || !int.TryParse(parts[0], out var count) || count < 1)
            {
                throw new FormatException($"'{line}' is not 'count x code' under a file name.");
            }

            expected.Add((file, parts[1]), count);
        }

        return expected;
    }

    /// <summary>The same format, from checks that were found; a failing test prints it ready to compare.</summary>
    public static string Format(IEnumerable<RoleCheck> checks)
        => string.Join('\n', checks
            .GroupBy(check => check.File)
            .SelectMany(file => file
                .GroupBy(check => check.Code)
                .Select(line => $"  {line.Count()} x {line.Key}")
                .Prepend(file.Key)));
}

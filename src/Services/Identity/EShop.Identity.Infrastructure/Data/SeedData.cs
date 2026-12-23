using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Serilog;

namespace EShop.Identity.Infrastructure.Data;

/// <summary>
/// Seeds default roles and admin user
/// </summary>
public static class SeedData
{
    public static async Task SeedRolesAsync(
        IdentityDbContext dbContext,
        RoleManager<ApplicationRole> roleManager,
        ILogger? logger = null)
    {
        var roles = new[] { BuiltInRoles.Admin, BuiltInRoles.User };
        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                var applicationRole = new ApplicationRole
                {
                    Name = role,
                    Description = $"{role} role for the application",
                    CreatedAt = DateTime.UtcNow
                };

                var result = await roleManager.CreateAsync(applicationRole);
                if (result.Succeeded)
                {
                    logger?.Information("Created role: {Role}", role);
                }
            }
        }

        await SeedOperatorRolesAsync(dbContext, roleManager, logger);
    }

    /// <summary>
    /// Creates each operator role that does not exist, with the permissions of <see cref="OperatorRoleDefaults"/>.
    ///
    /// <para>
    /// <b>A role that is already there is left exactly as it is, permissions included.</b> Usually an administrator has
    /// edited it since. It can also be a role somebody made for their own purpose before the operator roles existed, and
    /// its members must not gain access because its name happens to match.
    /// </para>
    ///
    /// <para>
    /// The role and its permissions go in with one save. Two would leave a role without permissions if the service
    /// stopped in between, and the next start could not tell it from one that was emptied on purpose.
    /// </para>
    /// </summary>
    private static async Task SeedOperatorRolesAsync(
        IdentityDbContext dbContext,
        RoleManager<ApplicationRole> roleManager,
        ILogger? logger)
    {
        foreach (var (name, description, permissions) in OperatorRoleDefaults.All)
        {
            if (await roleManager.FindByNameAsync(name) is { } existing)
            {
                if (!await dbContext.RoleClaims.AnyAsync(
                    claim => claim.RoleId == existing.Id && claim.ClaimType == EShopPermissions.ClaimType))
                {
                    // A warning, because Production does not log anything below it, and this is where it matters.
                    logger?.Warning(
                        "Role {Role} already exists and holds no permission. It is left as it is", existing.Name);
                }

                continue;
            }

            var role = new ApplicationRole
            {
                Name = name,
                NormalizedName = roleManager.NormalizeKey(name),
                Description = description,
                ConcurrencyStamp = Guid.NewGuid().ToString(),
                CreatedAt = DateTime.UtcNow
            };

            dbContext.Roles.Add(role);
            dbContext.RoleClaims.AddRange(permissions.Select(permission => new IdentityRoleClaim<string>
            {
                RoleId = role.Id,
                ClaimType = EShopPermissions.ClaimType,
                ClaimValue = permission
            }));
            await dbContext.SaveChangesAsync();

            logger?.Information("Created role: {Role} with {Permissions}", name, string.Join(", ", permissions));
        }
    }

    public static async Task SeedRolesAndAdminAsync(
        IdentityDbContext dbContext,
        RoleManager<ApplicationRole> roleManager,
        UserManager<ApplicationUser> userManager,
        IConfiguration configuration,
        ILogger? logger = null)
    {
        await SeedRolesAsync(dbContext, roleManager, logger);

        var adminEmail = configuration["Identity:SeedAdminEmail"] ?? "admin@eshop.com";
        var adminPassword = configuration["Identity:SeedAdminPassword"];

        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            logger?.Warning(
                "Identity:SeedAdminPassword is not configured. Skipping admin user seed. " +
                "Set this value in environment variables or user-secrets.");
            return;
        }

        var adminUser = await userManager.FindByEmailAsync(adminEmail);

        if (adminUser == null)
        {
            adminUser = new ApplicationUser
            {
                UserName = adminEmail,
                Email = adminEmail,
                FirstName = "Admin",
                LastName = "User",
                EmailConfirmed = true,
                CreatedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(adminUser, adminPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(adminUser, BuiltInRoles.Admin);
                logger?.Information("Created admin user with configured email");
            }
            else
            {
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                logger?.Error("Failed to create admin user: {Errors}", errors);
            }
        }
    }
}

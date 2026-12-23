using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EShop.Identity.UnitTests.Services;

/// <summary>The real <see cref="RolePermissionResolver"/> over an in-memory database with the roles a test names.</summary>
internal static class StoredRoles
{
    /// <summary>No stored role at all. <c>Admin</c> still holds everything, because that is code.</summary>
    public static RolePermissionResolver None() => With();

    public static RolePermissionResolver With(params (string Role, string[] Permissions)[] roles)
        => Resolver(Context(roles));

    public static RolePermissionResolver Resolver(IdentityDbContext context) => new(context, new UpperInvariantLookupNormalizer());

    public static IdentityDbContext Context(params (string Role, string[] Permissions)[] roles)
    {
        var context = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase($"stored-roles-{Guid.NewGuid()}")
            .Options);

        foreach (var (name, permissions) in roles)
        {
            var role = new ApplicationRole { Name = name, NormalizedName = name.ToUpperInvariant() };
            context.Roles.Add(role);
            context.RoleClaims.AddRange(permissions.Select(permission => new IdentityRoleClaim<string>
            {
                RoleId = role.Id,
                ClaimType = EShopPermissions.ClaimType,
                ClaimValue = permission
            }));
        }

        context.SaveChanges();
        return context;
    }
}

using Microsoft.EntityFrameworkCore;
using EShop.Identity.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using EShop.BuildingBlocks.Infrastructure.Data;
using EShop.BuildingBlocks.Application.Abstractions;
using MediatR;

namespace EShop.Identity.Infrastructure.Data;

/// <summary>
/// DbContext for Identity service
/// Inherits from BaseIdentityDbContext to get UnitOfWork, domain events, outbox, and audit field support
/// </summary>
public class IdentityDbContext : BaseIdentityDbContext<ApplicationUser, ApplicationRole, string>
{
    public DbSet<RefreshTokenEntity> RefreshTokens => Set<RefreshTokenEntity>();

    public IdentityDbContext(DbContextOptions<IdentityDbContext> options) : base(options)
    {
    }

    public IdentityDbContext(DbContextOptions<IdentityDbContext> options, IMediator mediator) : base(options, mediator)
    {
    }

    public IdentityDbContext(
        DbContextOptions<IdentityDbContext> options, 
        IMediator mediator,
        ICurrentUserContext currentUserContext) : base(options, mediator, currentUserContext)
    {
    }

    /// <summary>
    /// Enable outbox for Identity service to support integration event publishing
    /// via the outbox pattern for reliable cross-service communication.
    /// </summary>
    protected override bool UseOutbox => true;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Configure ApplicationUser entity
        builder.Entity<ApplicationUser>(entity =>
        {
            entity.ToTable("users");
            entity.Property(u => u.FirstName).HasMaxLength(50).IsRequired();
            entity.Property(u => u.LastName).HasMaxLength(50).IsRequired();
            entity.Property(u => u.ProfilePictureUrl).HasMaxLength(500);
            entity.Property(u => u.GoogleId).HasMaxLength(100);
            entity.Property(u => u.GitHubId).HasMaxLength(100);
            entity.Property(u => u.TwoFactorSecret).HasMaxLength(200);
            entity.Property(u => u.LastLoginIp).HasMaxLength(50);

            entity.HasIndex(u => u.GoogleId).IsUnique().HasFilter("\"GoogleId\" IS NOT NULL");
            entity.HasIndex(u => u.GitHubId).IsUnique().HasFilter("\"GitHubId\" IS NOT NULL");

            // M10 (Admin panel S6). The admin user list defaults to CreatedAt-descending and the
            // stats tile counts by CreatedAt within a window, so that column carries both reads.
            // (IsDeleted, IsActive) is composite and leads with IsDeleted because the global query
            // filter puts a predicate on it in EVERY query — it is the one column always in the
            // WHERE clause, the same reasoning that made Status the leading column in Catalog's
            // M2/M3. Neither is unique and neither changes a column, so this is purely additive.
            entity.HasIndex(u => u.CreatedAt, "IX_users_CreatedAt");
            entity.HasIndex(u => new { u.IsDeleted, u.IsActive }, "IX_users_IsDeleted_IsActive");

            // Soft delete is enforced here rather than re-checked by hand in every handler.
            // Without it, `IsDeleted` was advisory: six handlers tested it and five did not, so
            // whether a deleted account could act depended on which code path it reached.
            // The filter applies to UserManager too, since UserStore queries this DbSet — so a
            // soft-deleted user is simply not found, and handlers return their not-found answer.
            // Note it hides *deleted* users only: a deactivated-but-not-deleted account is still
            // found and still gets the explicit Auth.AccountDisabled response, which is why the
            // handlers' `!user.IsActive` checks stay.
            // Use IgnoreQueryFilters() for an admin/audit query that must see deleted rows.
            entity.HasQueryFilter(u => !u.IsDeleted);
        });

        // Configure ApplicationRole entity
        builder.Entity<ApplicationRole>(entity =>
        {
            entity.ToTable("roles");
            entity.Property(r => r.Description).HasMaxLength(250);
        });

        // Configure RefreshToken entity
        builder.Entity<RefreshTokenEntity>(entity =>
        {
            entity.ToTable("refresh_tokens");
            entity.HasKey(t => t.Id);
            // Fixed-width: the hash is always a 64-character lowercase hex SHA-256 digest, so
            // char(64) is exact rather than a guess, and it keeps the unique index compact.
            entity.Property(t => t.TokenHash)
                .HasColumnType("char(64)")
                .IsRequired();
            entity.Property(t => t.UserId).IsRequired();
            entity.Property(t => t.CreatedByIp).HasMaxLength(50);
            entity.Property(t => t.RevokedByIp).HasMaxLength(50);
            entity.Property(t => t.ReplacedByTokenHash).HasColumnType("char(64)");
            entity.Property(t => t.RevokeReason).HasMaxLength(250);

            // Optimistic concurrency token for token rotation race condition protection
            entity.Property(t => t.Version).IsRowVersion();

            entity.HasIndex(t => t.TokenHash).IsUnique();
            entity.HasIndex(t => t.UserId);
            entity.HasIndex(t => new { t.UserId, t.ExpiresAt });

            entity.HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Rename Identity tables
        builder.Entity<IdentityUserRole<string>>().ToTable("user_roles");
        builder.Entity<IdentityUserClaim<string>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<string>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<string>>().ToTable("user_tokens");
        builder.Entity<IdentityRoleClaim<string>>(entity =>
        {
            // What a role may do: one row per permission (RolePermissionResolver).
            entity.ToTable("role_claims");
            entity.HasIndex(claim => new { claim.RoleId, claim.ClaimType, claim.ClaimValue }).IsUnique();
        });
    }
}

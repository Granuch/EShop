using EShop.BuildingBlocks.Application.Abstractions;
using EShop.BuildingBlocks.Application.Caching;
using EShop.BuildingBlocks.Domain;
using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.BuildingBlocks.Infrastructure.BackgroundServices;
using EShop.BuildingBlocks.Infrastructure.Behaviors;
using EShop.BuildingBlocks.Infrastructure.Caching;
using EShop.BuildingBlocks.Infrastructure.Extensions;
using EShop.BuildingBlocks.Infrastructure.HealthChecks;
using EShop.BuildingBlocks.Infrastructure.Services;
using EShop.Identity.Application.Security;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Domain.Security;
using EShop.Identity.Infrastructure.Configuration;
using EShop.Identity.Infrastructure.Data;
using EShop.Identity.Infrastructure.QueryServices;
using EShop.Identity.Infrastructure.Repositories;
using EShop.Identity.Infrastructure.Services;
using EShop.Identity.Infrastructure.Security;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EShop.Identity.Infrastructure.Extensions;

/// <summary>
/// Extension methods for adding infrastructure services
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIdentityInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool useInMemoryDatabase = false,
        string? inMemoryDatabaseName = null,
        bool suppressPendingModelChangesWarning = false)
    {
        // Add ICurrentUserContext for audit field population
        services.TryAddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddScoped<ICurrentUserContext, HttpCurrentUserContext>();

        // CachingBehavior only — it must be in Infrastructure for the IDistributedCache wiring, and
        // its position inside the transaction is immaterial because queries are not transactional.
        // CacheInvalidationBehavior and ICacheInvalidationContext moved to
        // AddEShopCacheInvalidation() in Program.cs: registered here, after AddIdentityApplication,
        // the behavior sat inside TransactionBehavior and drained keys before the write committed.
        // (Note ICacheInvalidationContext was once missing here entirely — it is an optional
        // constructor dependency, so it bound to null and every runtime-discovered invalidation key
        // silently became a no-op. The shared registration removes that failure mode for good.)
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(CachingBehavior<,>));

        // Add DbContext
        if (useInMemoryDatabase)
        {
            var dbName = inMemoryDatabaseName ?? $"IdentityTestDb_{Guid.NewGuid()}";
            services.AddDbContext<IdentityDbContext>(options =>
                options.UseInMemoryDatabase(dbName));
        }
        else
        {
            services.AddDbContext<IdentityDbContext>(options =>
            {
                options.UseNpgsql(configuration.GetConnectionString("IdentityDb"));

                if (suppressPendingModelChangesWarning)
                {
                    options.ConfigureWarnings(warnings =>
                        warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
                }
            });
        }

        var requireConfirmedEmailOverride = configuration.GetValue<bool?>("Identity:RequireConfirmedEmail");

        // Add ASP.NET Core Identity
        services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
        {
            // Password requirements
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireNonAlphanumeric = true;
            options.Password.RequiredLength = 8;

            // User requirements
            options.User.RequireUniqueEmail = true;

            // Sign-in requirements. Soft email verification: an unconfirmed address may sign in in every environment,
            // and a confirmed one is needed only to place an order (the access token's email_verified claim, checked
            // by Basket's checkout and Ordering's POST /orders). Identity:RequireConfirmedEmail=true restores strict
            // mode, where login answers 403 Auth.EmailNotConfirmed; compose passes IDENTITY_REQUIRE_CONFIRMED_EMAIL.
            options.SignIn.RequireConfirmedEmail = requireConfirmedEmailOverride ?? false;

            // Lockout settings
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.AllowedForNewUsers = true;
        })
        .AddEntityFrameworkStores<IdentityDbContext>()
        .AddDefaultTokenProviders();

        // Configure JWT settings
        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));

        // Configure brute-force protection settings
        services.Configure<BruteForceProtectionSettings>(
            configuration.GetSection(BruteForceProtectionSettings.SectionName));

        // Add repositories
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();

        // Read-side projections for the admin user screens (Admin panel S6). Separate from
        // IUserRepository on purpose: that is the write-side boundary and returns tracked
        // ApplicationUser aggregates, while this only ever projects into records.
        services.AddScoped<IAdminUserQueryService, AdminUserQueryService>();

        // Register IUnitOfWork (implemented by IdentityDbContext)
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<IdentityDbContext>());

        // Register DbContext base type for OutboxProcessorService
        services.AddScoped<DbContext>(provider => provider.GetRequiredService<IdentityDbContext>());

        // Register Outbox Processor background service
        services.AddSingleton(new OutboxProcessorOptions
        {
            BatchSize = 20,
            PollingIntervalMs = 1000,
            MaxRetries = 5,
            ErrorRetryDelayMs = 5000
        });
        services.AddHostedService<OutboxProcessorService>();

        // Register Outbox Cleanup background service
        services.AddSingleton(new OutboxCleanupOptions
        {
            RetentionDays = 7,
            CleanupIntervalHours = 6
        });
        services.AddHostedService<OutboxCleanupService>();

        // Register Outbox health check for dead-letter and depth monitoring
        services.AddSingleton(new OutboxHealthCheckOptions
        {
            DeadLetterWarningThreshold = 10,
            PendingWarningThreshold = 100
        });
        services.AddHealthChecks()
            .AddCheck<OutboxHealthCheck>(
                "outbox",
                tags: ["ready", "outbox"]);

        // Add services
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<ITokenCleanupService, TokenCleanupService>();

        // Add cached services for performance optimization
        services.AddScoped<ICachedUserRolesService, CachedUserRolesService>();
        services.AddSingleton<IRevokedTokenCache, RevokedTokenCache>();
        services.AddScoped<IRolePermissionResolver, RolePermissionResolver>();

        // Add security services
        services.AddScoped<IAccountChangeGuard, AccountChangeGuard>();
        services.AddSingleton<IPermissionVocabulary, PermissionVocabulary>();
        services.AddScoped<ILoginAttemptTracker, LoginAttemptTracker>();
        services.AddScoped<IEmailConfirmationResendThrottle, EmailConfirmationResendThrottle>();

        return services;
    }

    /// <summary>
    /// Adds the key new access tokens are signed with, read here and now: call it while composing the host, so that a
    /// missing or malformed key stops the start.
    /// </summary>
    /// <exception cref="InvalidOperationException">The signing settings cannot be used; the message names which.</exception>
    public static IServiceCollection AddAccessTokenSigning(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>() ?? new JwtSettings();

        return services.AddSingleton(
            AccessTokenSigning.Create(settings, EShopJwtAuthentication.ReadPublicKeys(configuration)));
    }

    /// <summary>
    /// Adds MassTransit with RabbitMQ transport for the Identity service.
    /// </summary>
    public static IServiceCollection AddIdentityMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        // No consumers (D6, Catalog audit Stage 7). ProductCreatedConsumer was a log-and-return stub,
        // the copy-paste twin of Catalog's deleted UserRegisteredConsumer, and it still cost a
        // processed_messages write per product created. The bus itself stays — Identity publishes
        // UserRegistered and PasswordResetRequested through the outbox.
        services.AddMessaging<IdentityDbContext>(configuration, "identity", isDevelopment);

        return services;
    }
}

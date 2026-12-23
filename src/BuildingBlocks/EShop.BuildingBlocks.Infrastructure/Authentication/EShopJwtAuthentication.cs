using System.Text;
using EShop.BuildingBlocks.Infrastructure.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace EShop.BuildingBlocks.Infrastructure.Authentication;

/// <summary>
/// How the gateway and every service check an access token. Each of them validates tokens itself, in memory, on every
/// request; nobody asks Identity.
///
/// <para>
/// <b>Why it is shared.</b> The same setup used to be written out in seven <c>Program.cs</c> files, and only Identity's
/// pinned the algorithm. A rule that has to hold wherever a token is accepted belongs in one place:
/// <c>JwtAuthenticationSourceTests</c> fails when a component builds its own again.
/// </para>
/// </summary>
public static class EShopJwtAuthentication
{
    /// <summary>The configuration section holding <c>SecretKey</c>, <c>Issuer</c> and <c>Audience</c>.</summary>
    public const string SectionName = "JwtSettings";

    /// <summary>
    /// Makes JWT bearer the scheme that authenticates and challenges, validating against <see cref="SectionName"/>.
    ///
    /// <para>
    /// Call it while composing the host: the key goes through <see cref="JwtSecretGuard"/> here, so a missing, short or
    /// placeholder key stops the host before it is built. In Identity, call it after <c>AddIdentity</c>, which sets both
    /// default schemes to its own cookie.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The signing key is one <see cref="JwtSecretGuard"/> refuses.</exception>
    public static IServiceCollection AddEShopJwtAuthentication(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = configuration.GetSection(SectionName);
        var secretKey = JwtSecretGuard.Validate(settings["SecretKey"], environment);
        var issuer = settings["Issuer"];
        var audience = settings["Audience"];

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
                options.TokenValidationParameters = CreateValidationParameters(secretKey, issuer, audience));

        return services;
    }

    private static TokenValidationParameters CreateValidationParameters(string secretKey, string? issuer, string? audience)
        => new()
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            ClockSkew = TimeSpan.Zero,

            // The key and the only algorithm it may be used with. Without ValidAlgorithms the handler accepts any
            // algorithm the key can satisfy, which is what algorithm confusion attacks build on. A key of another kind
            // is added here together with its own algorithm, never by widening the list for this one.
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],

            // Already the default; stated so that refusing an unsigned token does not rest on it.
            RequireSignedTokens = true
        };
}

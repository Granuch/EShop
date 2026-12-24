using System.Text;
using EShop.BuildingBlocks.Infrastructure.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EShop.BuildingBlocks.Infrastructure.Authentication;

/// <summary>
/// How the gateway and every service check an access token. Each of them validates tokens itself, in memory, on every
/// request; nobody asks Identity.
///
/// <para>
/// <b>Two kinds of token are accepted.</b> HS256, signed with the secret that every component holds, and ES256, signed
/// with a private key that only Identity holds and checked with one of the configured public keys. Which of the two
/// Identity issues is its own setting, so every component can learn the new kind before the first such token exists.
/// Without a public key only HS256 is accepted.
/// </para>
///
/// <para>
/// <b>Why it is shared.</b> The same setup used to be written out in seven <c>Program.cs</c> files, and only Identity's
/// pinned the algorithm. A rule that has to hold wherever a token is accepted belongs in one place:
/// <c>JwtAuthenticationSourceTests</c> fails when a component builds its own again.
/// </para>
/// </summary>
public static class EShopJwtAuthentication
{
    /// <summary>
    /// The configuration section holding <c>SecretKey</c>, <c>PublicKeys</c>, <c>Issuer</c> and <c>Audience</c>.
    /// </summary>
    public const string SectionName = "JwtSettings";

    /// <summary>The list of public keys: <c>JwtSettings__PublicKeys__0</c> and so on as environment variables.</summary>
    public const string PublicKeysSetting = $"{SectionName}:PublicKeys";

    /// <summary>
    /// Makes JWT bearer the scheme that authenticates and challenges, validating against <see cref="SectionName"/>.
    ///
    /// <para>
    /// Call it while composing the host: the secret goes through <see cref="JwtSecretGuard"/> here and the public keys
    /// are read, so a missing, short or placeholder secret, or a public key that is not one, stops the host before it is
    /// built. In Identity, call it after <c>AddIdentity</c>, which sets both default schemes to its own cookie.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The secret is one <see cref="JwtSecretGuard"/> refuses, or a public key cannot be read.
    /// </exception>
    public static IServiceCollection AddEShopJwtAuthentication(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = configuration.GetSection(SectionName);
        var secretKey = JwtSecretGuard.Validate(settings["SecretKey"], environment);
        var publicKeys = ReadPublicKeys(configuration);
        var issuer = settings["Issuer"];
        var audience = settings["Audience"];

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
                options.TokenValidationParameters = CreateValidationParameters(secretKey, publicKeys, issuer, audience));

        return services;
    }

    /// <summary>
    /// The public keys an ES256 token may be signed for, each with its id. An empty entry is skipped: that is how an
    /// environment file passes on a variable nobody has set.
    /// </summary>
    /// <exception cref="InvalidOperationException">An entry is not a public P-256 key, or the setting is not a list.</exception>
    public static IReadOnlyList<ECDsaSecurityKey> ReadPublicKeys(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var list = configuration.GetSection(PublicKeysSetting);

        if (!string.IsNullOrWhiteSpace(list.Value))
        {
            // Without the index the value would be ignored, and the host would start and refuse every new token.
            throw new InvalidOperationException(
                $"{PublicKeysSetting} is a list. Give each key its own entry: {PublicKeysSetting}:0, or {SectionName}__PublicKeys__0 as an environment variable.");
        }

        return list.GetChildren()
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
            .Select(entry => JwtEcdsaKeys.ReadPublic(entry.Value!, entry.Path))
            .ToList();
    }

    private static TokenValidationParameters CreateValidationParameters(
        string secretKey, IReadOnlyList<ECDsaSecurityKey> publicKeys, string? issuer, string? audience)
    {
        var secret = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));

        return new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            ClockSkew = TimeSpan.Zero,

            // Only the algorithms there is a key for. Without this list the handler accepts any algorithm a key can
            // satisfy, which is what algorithm confusion attacks build on.
            ValidAlgorithms = publicKeys.Count == 0
                ? [SecurityAlgorithms.HmacSha256]
                : [SecurityAlgorithms.HmacSha256, SecurityAlgorithms.EcdsaSha256],

            // The algorithm picks the kind of key, so neither is ever tried with the other's: a public key, which is no
            // secret, can never serve as the secret of an HS256 token. An ES256 token must also name its key.
            IssuerSigningKeyResolver = (_, token, keyId, _) => (token as JsonWebToken)?.Alg switch
            {
                SecurityAlgorithms.HmacSha256 => [secret],
                SecurityAlgorithms.EcdsaSha256 => publicKeys.Where(key => key.KeyId == keyId),
                _ => []
            },

            // Already the default; stated so that refusing an unsigned token does not rest on it.
            RequireSignedTokens = true
        };
    }
}

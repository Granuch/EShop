using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EShop.BuildingBlocks.Infrastructure.Authentication;

/// <summary>
/// How the gateway and every service check an access token. Each of them validates tokens itself, in memory, on every
/// request; nobody asks Identity.
///
/// <para>
/// <b>One kind of token is accepted:</b> ES256, signed with a private key that only Identity holds and checked with one
/// of the configured public keys. No component holds anything a token could be made with, except Identity.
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
    /// The configuration section holding <c>PublicKeys</c>, <c>Issuer</c> and <c>Audience</c>.
    /// </summary>
    public const string SectionName = "JwtSettings";

    /// <summary>The list of public keys: <c>JwtSettings__PublicKeys__0</c> and so on as environment variables.</summary>
    public const string PublicKeysSetting = $"{SectionName}:PublicKeys";

    /// <summary>
    /// Makes JWT bearer the scheme that authenticates and challenges, validating against <see cref="SectionName"/>.
    ///
    /// <para>
    /// Call it while composing the host: the public keys are read here, so having none, or one that is not a key, stops
    /// the host before it is built, in every environment. In Identity, call it after <c>AddIdentity</c>, which sets both
    /// default schemes to its own cookie.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no public key, or one cannot be read.</exception>
    public static IServiceCollection AddEShopJwtAuthentication(
        this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = configuration.GetSection(SectionName);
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
                options.TokenValidationParameters = CreateValidationParameters(publicKeys, issuer, audience));

        return services;
    }

    /// <summary>
    /// The public keys a token may be signed for, each with its id. An empty entry is skipped: that is how an environment
    /// file passes on a variable nobody has set.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The list holds no key, an entry is not a public P-256 key, or the setting is not a list.
    /// </exception>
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

        var keys = list.GetChildren()
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
            .Select(entry => JwtEcdsaKeys.ReadPublic(entry.Value!, entry.Path))
            .ToList();

        // Such a host would report healthy and answer 401 to everyone.
        return keys.Count > 0
            ? keys
            : throw new InvalidOperationException(
                $"{PublicKeysSetting} is not configured. Set {PublicKeysSetting}:0 ({SectionName}__PublicKeys__0 as an environment variable) to the public half of the key pair Identity signs access tokens with.");
    }

    private static TokenValidationParameters CreateValidationParameters(
        IReadOnlyList<ECDsaSecurityKey> publicKeys, string? issuer, string? audience)
        => new()
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            ClockSkew = TimeSpan.Zero,

            // Without this list the handler accepts any algorithm a key can satisfy, which is what algorithm confusion
            // attacks build on.
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],

            // A token must name its key, and only that one is tried. Another algorithm gets no key at all: a public key,
            // which is no secret, can never serve as the secret of an HS256 token.
            IssuerSigningKeyResolver = (_, token, keyId, _) =>
                (token as JsonWebToken)?.Alg == SecurityAlgorithms.EcdsaSha256
                    ? publicKeys.Where(key => key.KeyId == keyId)
                    : [],

            // Already the default; stated so that refusing an unsigned token does not rest on it.
            RequireSignedTokens = true
        };
}

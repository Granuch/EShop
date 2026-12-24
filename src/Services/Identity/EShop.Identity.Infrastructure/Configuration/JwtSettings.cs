namespace EShop.Identity.Infrastructure.Configuration;

/// <summary>
/// JWT configuration settings
/// </summary>
public class JwtSettings
{
    public const string SectionName = "JwtSettings";

    public string SecretKey { get; set; } = string.Empty;

    /// <summary>
    /// How new access tokens are signed: <c>HS256</c> with <see cref="SecretKey"/>, or <c>ES256</c> with
    /// <see cref="PrivateKey"/>. Every component accepts both, as long as it has the public key.
    /// </summary>
    public string SigningAlgorithm { get; set; } = "HS256";

    /// <summary>
    /// The private half of the ES256 key pair (<c>JwtEcdsaKeys</c> has the format). Needed only for <c>ES256</c>, and
    /// only here: no other component may hold it.
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int AccessTokenExpirationMinutes { get; set; } = 15;
    public int RefreshTokenExpirationDays { get; set; } = 7;
}

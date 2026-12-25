namespace EShop.Identity.Infrastructure.Configuration;

/// <summary>
/// JWT configuration settings
/// </summary>
public class JwtSettings
{
    public const string SectionName = "JwtSettings";

    /// <summary>
    /// The private half of the key pair, which new access tokens are signed with (<c>JwtEcdsaKeys</c> has the format).
    /// Only Identity may hold it.
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public int AccessTokenExpirationMinutes { get; set; } = 15;
    public int RefreshTokenExpirationDays { get; set; } = 7;
}

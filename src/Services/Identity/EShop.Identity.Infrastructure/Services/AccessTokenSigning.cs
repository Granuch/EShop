using System.Text;
using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.Identity.Infrastructure.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace EShop.Identity.Infrastructure.Services;

/// <summary>
/// The key and algorithm new access tokens are signed with, chosen by <see cref="JwtSettings.SigningAlgorithm"/>. Made
/// once, while the host is composed, so a key that cannot be used stops the start and not the first sign-in.
/// </summary>
public sealed class AccessTokenSigning
{
    private const string PrivateKeySetting = $"{JwtSettings.SectionName}:{nameof(JwtSettings.PrivateKey)}";
    private const string AlgorithmSetting = $"{JwtSettings.SectionName}:{nameof(JwtSettings.SigningAlgorithm)}";

    private AccessTokenSigning(SigningCredentials credentials) => Credentials = credentials;

    public SigningCredentials Credentials { get; }

    /// <param name="settings">Identity's token settings.</param>
    /// <param name="publicKeys">The keys Identity itself accepts, from the same list the other components are given.</param>
    /// <exception cref="InvalidOperationException">
    /// The algorithm is unknown, the private key is missing or cannot be read, or nobody would accept what it signs.
    /// </exception>
    public static AccessTokenSigning Create(JwtSettings settings, IReadOnlyCollection<SecurityKey> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(publicKeys);

        // Read whenever it is set, so that a broken key shows when it is delivered and not when it is switched on.
        var privateKey = string.IsNullOrWhiteSpace(settings.PrivateKey)
            ? null
            : JwtEcdsaKeys.ReadPrivate(settings.PrivateKey, PrivateKeySetting);

        return settings.SigningAlgorithm switch
        {
            SecurityAlgorithms.HmacSha256 => new AccessTokenSigning(new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SecretKey)), SecurityAlgorithms.HmacSha256)),

            SecurityAlgorithms.EcdsaSha256 when privateKey is null => throw new InvalidOperationException(
                $"{AlgorithmSetting} is ES256, but {PrivateKeySetting} is not configured."),

            // The token would be refused everywhere, Identity included, and every signed-in user with it.
            SecurityAlgorithms.EcdsaSha256 when publicKeys.All(key => key.KeyId != privateKey.KeyId) =>
                throw new InvalidOperationException(
                    $"The public half of {PrivateKeySetting} (key id {privateKey.KeyId}) is not in {EShopJwtAuthentication.PublicKeysSetting}. Add it there, in every component, before signing with it."),

            SecurityAlgorithms.EcdsaSha256 =>
                new AccessTokenSigning(new SigningCredentials(privateKey, SecurityAlgorithms.EcdsaSha256)),

            var unknown => throw new InvalidOperationException(
                $"{AlgorithmSetting} must be HS256 or ES256, not '{unknown}'.")
        };
    }
}

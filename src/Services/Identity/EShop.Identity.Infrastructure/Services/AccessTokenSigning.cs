using EShop.BuildingBlocks.Infrastructure.Authentication;
using EShop.Identity.Infrastructure.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace EShop.Identity.Infrastructure.Services;

/// <summary>
/// The private key new access tokens are signed with, by ES256. Read once, while the host is composed, so a key that
/// cannot be used stops the start and not the first sign-in.
/// </summary>
public sealed class AccessTokenSigning
{
    private const string PrivateKeySetting = $"{JwtSettings.SectionName}:{nameof(JwtSettings.PrivateKey)}";

    private AccessTokenSigning(SigningCredentials credentials) => Credentials = credentials;

    public SigningCredentials Credentials { get; }

    /// <param name="settings">Identity's token settings.</param>
    /// <param name="publicKeys">The keys Identity itself accepts, from the same list the other components are given.</param>
    /// <exception cref="InvalidOperationException">
    /// The private key is missing or cannot be read, or nobody would accept what it signs.
    /// </exception>
    public static AccessTokenSigning Create(JwtSettings settings, IReadOnlyCollection<SecurityKey> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(publicKeys);

        if (string.IsNullOrWhiteSpace(settings.PrivateKey))
        {
            throw new InvalidOperationException(
                $"{PrivateKeySetting} is not configured. Identity signs every access token with it.");
        }

        var privateKey = JwtEcdsaKeys.ReadPrivate(settings.PrivateKey, PrivateKeySetting);

        // The token would be refused everywhere, Identity included, and every signed-in user with it.
        if (publicKeys.All(key => key.KeyId != privateKey.KeyId))
        {
            throw new InvalidOperationException(
                $"The public half of {PrivateKeySetting} (key id {privateKey.KeyId}) is not in {EShopJwtAuthentication.PublicKeysSetting}. Add it there, in every component, before signing with it.");
        }

        return new AccessTokenSigning(new SigningCredentials(privateKey, SecurityAlgorithms.EcdsaSha256));
    }
}

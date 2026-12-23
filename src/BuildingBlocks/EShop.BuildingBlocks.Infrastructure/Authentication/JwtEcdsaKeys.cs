using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace EShop.BuildingBlocks.Infrastructure.Authentication;

/// <summary>
/// Reads the key pair of an ES256 access token from configuration: the public half, which every component checks tokens
/// with, and the private half, which only Identity has.
///
/// <para>
/// <b>What a value may look like.</b> A PEM block, as <c>openssl</c> writes it, or the base64 text between its two
/// marker lines, which fits on one line of an environment file. The public key is a <c>PUBLIC KEY</c>
/// (SubjectPublicKeyInfo), the private key a <c>PRIVATE KEY</c> (PKCS#8, not encrypted). Anything else is refused, a
/// private key in the place of a public one above all: that setting is not treated as a secret.
/// </para>
///
/// <para>
/// <b>The key id is not configured.</b> It is the key's RFC 7638 thumbprint, so both halves lead to the same one, and a
/// token cannot name a key by an id that somebody forgot to change.
/// </para>
///
/// <para>The messages name the setting and never repeat its value.</para>
/// </summary>
public static class JwtEcdsaKeys
{
    /// <summary>
    /// How the public half of every P-256 key begins; the point follows. Comparing it tells P-256 from the other 256-bit
    /// curves, which the key size does not.
    /// </summary>
    private static readonly byte[] P256Prefix =
        Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D030107034200");

    /// <summary>Reads the public key that <paramref name="setting"/> holds.</summary>
    /// <exception cref="InvalidOperationException">The value is not a public P-256 key.</exception>
    public static ECDsaSecurityKey ReadPublic(string value, string setting)
        => Read(value, setting, "PUBLIC KEY", "openssl pkey -in private.pem -pubout",
            (key, der) => { key.ImportSubjectPublicKeyInfo(der, out var read); return read; });

    /// <summary>Reads the private key that <paramref name="setting"/> holds.</summary>
    /// <exception cref="InvalidOperationException">The value is not an unencrypted private P-256 key.</exception>
    public static ECDsaSecurityKey ReadPrivate(string value, string setting)
        => Read(value, setting, "PRIVATE KEY", "openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256",
            (key, der) => { key.ImportPkcs8PrivateKey(der, out var read); return read; });

    private static ECDsaSecurityKey Read(
        string value, string setting, string label, string command, Func<ECDsa, byte[], int> import)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var ecdsa = ECDsa.Create();
        byte[] der = [];

        try
        {
            der = Decode(value.Trim(), setting, label);

            if (import(ecdsa, der) != der.Length || !ecdsa.ExportSubjectPublicKeyInfo().AsSpan().StartsWith(P256Prefix))
            {
                throw new CryptographicException("not one key on the P-256 curve");
            }
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            ecdsa.Dispose();
            throw new InvalidOperationException(
                $"{setting} is not a {label} on the P-256 curve. Set it to the PEM block that '{command}' prints, or to the base64 text inside that block.", e);
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(der);
        }

        var key = new ECDsaSecurityKey(ecdsa);
        key.KeyId = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
        return key;
    }

    private static byte[] Decode(string text, string setting, string label)
    {
        if (!text.StartsWith("-----", StringComparison.Ordinal))
        {
            return Convert.FromBase64String(text);
        }

        if (!PemEncoding.TryFind(text, out var pem) || pem.Location.GetOffsetAndLength(text.Length) != (0, text.Length))
        {
            throw new FormatException("not exactly one PEM block");
        }

        var found = text[pem.Label];
        return found == label
            ? Convert.FromBase64String(text[pem.Base64Data])
            : throw new InvalidOperationException($"{setting} must hold a {label}, but it holds a block marked {found}.");
    }
}

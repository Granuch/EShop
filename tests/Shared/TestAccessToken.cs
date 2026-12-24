using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace EShop.Tests.Shared;

/// <summary>The token settings a test host was started with; a token must carry the same ones to be accepted.</summary>
internal sealed record TestTokenSettings(string SecretKey, string Issuer, string Audience);

/// <summary>
/// Issues access tokens for tests, signed the way Identity signs them. Linked into every integration suite whose
/// callers do not come from a real login, so the claims a caller is made of, and the signing, are written once.
///
/// <para>
/// <b>Roles and permissions are independent on purpose.</b> A caller may carry <c>permission</c> claims with no role,
/// or with a role name that has no entry in <see cref="RolePermissionBundles"/>, which is how a role composed outside
/// the code would reach a service. A suite that signs in only as <c>Admin</c> cannot tell a permission check from a
/// role check: both let that caller through.
/// </para>
/// </summary>
internal static class TestAccessToken
{
    /// <param name="settings">What the host under test validates against.</param>
    /// <param name="subject">The user id, written as both <c>sub</c> and <see cref="ClaimTypes.NameIdentifier"/>.</param>
    /// <param name="roles">Role names; they do not have to exist anywhere.</param>
    /// <param name="permissions">Values for direct <c>permission</c> claims, one claim each.</param>
    /// <param name="extraClaims">Anything else the test needs, such as an email or <c>email_verified</c>.</param>
    public static string Create(
        TestTokenSettings settings,
        string subject,
        IEnumerable<string>? roles = null,
        IEnumerable<string>? permissions = null,
        IEnumerable<Claim>? extraClaims = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject),
            new(ClaimTypes.NameIdentifier, subject),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        claims.AddRange((roles ?? []).Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange((permissions ?? []).Select(permission => new Claim(EShopPermissions.ClaimType, permission)));
        claims.AddRange(extraClaims ?? []);

        var token = new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SecretKey)),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

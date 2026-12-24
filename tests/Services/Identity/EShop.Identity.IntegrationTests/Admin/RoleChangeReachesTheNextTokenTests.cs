using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using EShop.Identity.IntegrationTests.Fixtures;
using EShop.Identity.IntegrationTests.Helpers;
using EShop.Identity.IntegrationTests.Infrastructure;
using EShop.Identity.IntegrationTests.Models;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// Every way to take a role away reaches the member's next token and their profile, <b>even when they sign in while the
/// change is being made</b>. <see cref="LoginDuringRoleChangeApiFactory"/> puts such a sign-in right after the cached roles
/// are removed, which is where it used to bring the old roles back for five minutes.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class RoleChangeReachesTheNextTokenTests : AuthenticatedIntegrationTestBase
{
    private const string Password = "Test@123456";

    protected override async Task<IdentityApiFactory> CreateFactoryAsync()
        => await LoginDuringRoleChangeApiFactory.CreateAsync();

    [TestCase("role deleted")]
    [TestCase("removed from the role")]
    [TestCase("roles replaced")]
    public async Task ARoleTakenAway_IsNotInTheNextToken(string how)
    {
        var name = $"Temp_{Guid.NewGuid():N}";
        using var created = await Client.PostAsJsonAsync("/api/v1/roles", new { Name = name });
        var role = (await created.Content.ReadFromJsonAsync<RoleDto>())!;
        var email = $"{name}@test.com";
        var userId = await CreateTestUserAsync(email, Password, name);

        using var member = Factory.CreateClient();
        var before = await member.LoginAsync(email, Password);
        member.SetBearerToken(before.AccessToken);
        Assert.That(RolesInToken(before.AccessToken), Is.EqualTo(new[] { name }), "fills the roles cache");
        Assert.That((await ProfileAsync(member)).Roles, Is.EqualTo(new[] { name }), "fills the profile cache");

        using var response = how switch
        {
            "role deleted" => await Client.DeleteAsync($"/api/v1/roles/{role.Id}"),
            "removed from the role" => await Client.DeleteAsync($"/api/v1/roles/{name}/users/{userId}"),
            _ => await Client.PutAsJsonAsync($"/api/v1/admin/users/{userId}/roles", new { roles = Array.Empty<string>() })
        };
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());

        Assert.That(RolesInToken((await member.LoginAsync(email, Password)).AccessToken), Is.Empty);
        Assert.That((await ProfileAsync(member)).Roles, Is.Empty);
    }

    [TestCase("added to the role")]
    [TestCase("roles replaced")]
    public async Task ARoleGiven_IsInTheNextToken(string how)
    {
        var name = $"Temp_{Guid.NewGuid():N}";
        using var created = await Client.PostAsJsonAsync("/api/v1/roles", new { Name = name });
        created.EnsureSuccessStatusCode();
        var email = $"{name}@test.com";
        var userId = await CreateTestUserAsync(email, Password);
        using var member = Factory.CreateClient();
        await member.LoginAsync(email, Password);

        using var response = how == "added to the role"
            ? await Client.PostAsync($"/api/v1/roles/{name}/users/{userId}", null)
            : await Client.PutAsJsonAsync($"/api/v1/admin/users/{userId}/roles", new { roles = new[] { name, "User" } });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent), await response.Content.ReadAsStringAsync());

        Assert.That(RolesInToken((await member.LoginAsync(email, Password)).AccessToken), Is.EquivalentTo(new[] { name, "User" }));
    }

    private static async Task<UserProfileResponse> ProfileAsync(HttpClient client)
        => (await client.GetFromJsonAsync<UserProfileResponse>("/api/v1/account/profile"))!;

    /// <summary>The token's claims: the login response lists roles read past the cache, so it cannot show this.</summary>
    private static string[] RolesInToken(string accessToken)
        => new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Claims
            .Where(c => c.Type is ClaimTypes.Role or "role")
            .Select(c => c.Value)
            .ToArray();

    private sealed record RoleDto(string Id, string Name);
}

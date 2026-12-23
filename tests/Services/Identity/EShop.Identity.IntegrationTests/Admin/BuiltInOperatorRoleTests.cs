using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Domain.Security;
using EShop.Identity.IntegrationTests.Helpers;
using EShop.Identity.IntegrationTests.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using HttpMethodMetadata = Microsoft.AspNetCore.Routing.HttpMethodMetadata;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// The operator roles that exist from the first start, each signed in for real. What a role may do has to be the same in
/// every place that tells: the stored rows, the token the services authorize against, the login response and the profile
/// the panel shows its sections by.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Postgres")]
public class BuiltInOperatorRoleTests : IntegrationTestBase
{
    private const string Password = "Test@123456";

    /// <summary>Written out rather than read from <c>OperatorRoleDefaults</c>, so a change there has to be made here too.</summary>
    private static readonly Dictionary<string, string[]> Expected = new()
    {
        ["CatalogManager"] = ["catalog.read", "catalog.write"],
        ["OrderManager"] =
            ["catalog.read", "orders.read", "orders.write", "payments.read", "users.read", "notifications.read"],
        ["Support"] =
            ["catalog.read", "orders.read", "payments.read", "users.read", "notifications.read", "baskets.read"]
    };

    private static IEnumerable<string> OperatorRoles => Expected.Keys;

    [Test]
    public void TheListAbove_NamesEveryOperatorRole()
    {
        // The same three names are written out in the building blocks' RoleCheckScanner, which cannot reference Identity.
        Assert.That(BuiltInRoles.Operators, Is.EquivalentTo(Expected.Keys));
    }

    [TestCaseSource(nameof(OperatorRoles))]
    public async Task AnOperator_HoldsTheSameRights_InTheToken_TheLoginAnswerAndTheProfile(string role)
    {
        using var client = Factory.CreateClient();
        var login = await SignInAsync(client, role);

        Assert.That(InToken(login.AccessToken, EShopPermissions.ClaimType), Is.EqualTo(Expected[role]));
        Assert.That(InToken(login.AccessToken, ClaimTypes.Role), Is.EqualTo(new[] { role }));
        Assert.That(login.User!.Permissions, Is.EqualTo(Expected[role]));

        client.SetBearerToken(login.AccessToken);
        var profile = await client.GetFromJsonAsync<UserProfileResponse>("/api/v1/account/profile");
        Assert.That(profile!.Permissions, Is.EqualTo(Expected[role]));
    }

    [TestCaseSource(nameof(OperatorRoles))]
    public async Task ARefreshedToken_CarriesThePermissionsToo(string role)
    {
        using var client = Factory.CreateClient();
        var login = await SignInAsync(client, role);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/refresh-token", new RefreshTokenRequest { RefreshToken = login.RefreshToken });
        var refreshed = await response.Content.ReadFromJsonAsync<RefreshTokenResponse>();

        Assert.That(InToken(refreshed!.AccessToken, EShopPermissions.ClaimType), Is.EqualTo(Expected[role]));
    }

    [TestCase(TestUsers.Admin.Email, TestUsers.Admin.Password)]
    [TestCase(TestUsers.RegularUser.Email, TestUsers.RegularUser.Password)]
    public async Task AnAdministratorsToken_AndACustomers_CarryNoPermission(string email, string password)
    {
        using var client = Factory.CreateClient();

        var token = await client.GetAccessTokenAsync(email, password);

        Assert.That(InToken(token, EShopPermissions.ClaimType), Is.Empty);
    }

    /// <summary>
    /// The policies are the ones every service and the gateway register, and the token goes through the same check as in
    /// all of them, so this is each service's answer for an endpoint that asks for the permission.
    /// </summary>
    [TestCaseSource(nameof(OperatorRoles))]
    public async Task TheSharedPolicies_AdmitTheToken_ExactlyWhereTheRoleAllows(string role)
    {
        using var client = Factory.CreateClient();
        var login = await SignInAsync(client, role);

        using var scope = Factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        var checkedToken = await options.TokenHandlers.Single()
            .ValidateTokenAsync(login.AccessToken, options.TokenValidationParameters);
        Assert.That(checkedToken.IsValid, Is.True, checkedToken.Exception?.Message);

        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var caller = new ClaimsPrincipal(checkedToken.ClaimsIdentity);
        var admitted = new List<string>();
        foreach (var policy in EShopPermissions.All.Append(AdminAreaRequirement.PolicyName))
        {
            if ((await authorization.AuthorizeAsync(caller, policy)).Succeeded)
            {
                admitted.Add(policy);
            }
        }

        Assert.That(admitted, Is.EqualTo(Expected[role].Append(AdminAreaRequirement.PolicyName)));
    }

    /// <summary>
    /// Every endpoint of this service that asks for permissions, over HTTP. The names in the paths match nothing, so a
    /// request that is let through ends in "not found" or "invalid" and changes nothing.
    /// </summary>
    [TestCaseSource(nameof(OperatorRoles))]
    public async Task EveryAdminEndpointHere_AnswersAsTheRolesSetSays(string role)
    {
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.SetBearerToken((await SignInAsync(client, role)).AccessToken);

        var endpoints = AdminEndpoints().ToList();
        Assert.That(endpoints, Has.Count.GreaterThan(20));

        var wrong = new List<string>();
        var letThrough = 0;
        foreach (var (method, path, permissions) in endpoints)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method is "POST" or "PUT")
            {
                request.Content = JsonContent.Create(new { });
            }

            using var response = await client.SendAsync(request);

            var refused = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized;
            var expected = permissions.Except(Expected[role]).Any();
            letThrough += refused ? 0 : 1;
            if (refused != expected || (int)response.StatusCode >= 500)
            {
                wrong.Add($"{method} {path} needs {string.Join(" and ", permissions)}, answered {(int)response.StatusCode}");
            }
        }

        Assert.That(wrong, Is.Empty);
        Assert.That(letThrough > 0, Is.EqualTo(Expected[role].Contains("users.read")));
    }

    [TestCase("CatalogManager")]
    [TestCase("OrderManager")]
    [TestCase("Support")]
    [TestCase("User")]
    public async Task ABuiltInRole_CannotBeDeleted(string name)
    {
        using var admin = Factory.CreateClient();
        admin.SetBearerToken(await admin.GetAccessTokenAsync(TestUsers.Admin.Email, TestUsers.Admin.Password));
        var roles = await admin.GetFromJsonAsync<RolePage>("/api/v1/roles?pageSize=100");
        var id = roles!.Items.Single(role => role.Name == name).Id;

        using var response = await admin.DeleteAsync($"/api/v1/roles/{id}");

        await ProblemReader.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Role.CannotDelete");
        using var after = await admin.GetAsync($"/api/v1/roles/{id}");
        Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>The vocabulary may lose a permission while a row still names it. The row then means nothing anywhere.</summary>
    [Test]
    public async Task AStoredPermissionThatDoesNotExist_ReachesNobody()
    {
        await CustomRoles.CreateAsync(Factory.Services, "Archivist", "orders.fly", "audit.read");
        using var client = Factory.CreateClient();

        var login = await SignInAsync(client, "Archivist");

        Assert.That(InToken(login.AccessToken, EShopPermissions.ClaimType), Is.EqualTo(new[] { "audit.read" }));
        Assert.That(login.User!.Permissions, Is.EqualTo(new[] { "audit.read" }));
    }

    private IEnumerable<(string Method, string Path, string[] Permissions)> AdminEndpoints()
        => from endpoint in Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
           let permissions = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
               .Select(rule => rule.Policy).OfType<string>().Where(EShopPermissions.All.Contains).ToArray()
           where permissions.Length > 0
           from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
           select (method, "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(PathPart)), permissions);

    private static string PathPart(Microsoft.AspNetCore.Routing.Patterns.RoutePatternPathSegment segment)
        => segment.Parts[0] is Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart literal
            ? literal.Content
            : "00000000-0000-0000-0000-000000000000";

    private async Task<LoginResponse> SignInAsync(HttpClient client, string role)
    {
        var email = $"{role}-{Guid.NewGuid():N}@test.com";
        await CreateTestUserAsync(email, Password, role);
        return await client.LoginAsync(email, Password);
    }

    private static string[] InToken(string accessToken, string type)
        => new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Claims
            .Where(claim => claim.Type == type)
            .Select(claim => claim.Value)
            .ToArray();

    private sealed record RolePage(List<RoleDto> Items);

    private sealed record RoleDto(string Id, string Name);
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using HttpMethodMetadata = Microsoft.AspNetCore.Routing.HttpMethodMetadata;

namespace EShop.Identity.IntegrationTests.Admin;

/// <summary>
/// Every <c>/roles</c> endpoint with who may call it. The rule sits on the controller, so an action added there inherits
/// it without a line of its own; only this list notices, as the other services' endpoint lists do for theirs.
/// </summary>
[TestFixture]
[Category("Integration")]
public class RoleEndpointsAuthorizationTests : IntegrationTestBase
{
    private static readonly Dictionary<string, string> ExpectedAccess = new(StringComparer.Ordinal)
    {
        ["GET api/v1/Roles"] = "role Admin",
        ["GET api/v1/Roles/{id}"] = "role Admin",
        ["POST api/v1/Roles"] = "role Admin",
        ["PUT api/v1/Roles/{id}"] = "role Admin",
        ["DELETE api/v1/Roles/{id}"] = "role Admin",
        ["GET api/v1/Roles/{roleName}/users"] = "role Admin",
        ["POST api/v1/Roles/{roleName}/users/{userId}"] = "role Admin",
        ["DELETE api/v1/Roles/{roleName}/users/{userId}"] = "role Admin"
    };

    [Test]
    public void EveryRoleEndpoint_IsListedHere_WithItsAccess()
    {
        var actual = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("api/v1/roles", StringComparison.OrdinalIgnoreCase) == true)
            .ToDictionary(
                e => $"{string.Join('/', e.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)} {e.RoutePattern.RawText}",
                Access,
                StringComparer.Ordinal);

        Assert.That(actual, Is.EquivalentTo(ExpectedAccess));
    }

    private static string Access(RouteEndpoint endpoint)
        => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
            ? "anonymous"
            : string.Join(" and ", endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(rule => rule.Roles is not null ? $"role {rule.Roles}" : rule.Policy ?? "signed in"));
}

using EShop.ApiGateway.IntegrationTests.Fixtures;
using EShop.BuildingBlocks.Infrastructure.SystemAdmin;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EShop.ApiGateway.IntegrationTests.Routes;

/// <summary>The gateway's answers to good and bad access tokens, at an endpoint it serves itself.</summary>
public class AccessTokenValidationTests : AccessTokenValidationContract
{
    protected override string ProtectedPath => SystemAdminPaths.FeatureFlags;

    protected override WebApplicationFactory<Program> CreateFactory() => new RouteAuthorizationApiFactory();
}

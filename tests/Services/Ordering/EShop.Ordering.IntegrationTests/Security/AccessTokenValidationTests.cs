using EShop.Ordering.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EShop.Ordering.IntegrationTests.Security;

/// <summary>Ordering's answers to good and bad access tokens.</summary>
public class AccessTokenValidationTests : AccessTokenValidationContract
{
    protected override string ProtectedPath => "/api/v1/admin/audit";

    protected override WebApplicationFactory<Program> CreateFactory() => new OrderingApiFactory();
}

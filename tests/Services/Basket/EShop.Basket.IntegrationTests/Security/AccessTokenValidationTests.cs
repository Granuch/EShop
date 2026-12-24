using EShop.Basket.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EShop.Basket.IntegrationTests.Security;

/// <summary>Basket's answers to good and bad access tokens.</summary>
public class AccessTokenValidationTests : AccessTokenValidationContract
{
    protected override string ProtectedPath => $"/api/v1/basket/{Subject}";

    protected override WebApplicationFactory<Program> CreateFactory() => new BasketApiFactory();
}

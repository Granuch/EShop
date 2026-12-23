using EShop.Payment.IntegrationTests.Fixtures;
using EShop.Tests.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EShop.Payment.IntegrationTests.Security;

/// <summary>Payment's answers to good and bad access tokens.</summary>
public class AccessTokenValidationTests : AccessTokenValidationContract
{
    protected override string ProtectedPath => "/api/v1/admin/audit";

    protected override WebApplicationFactory<Program> CreateFactory() => new PaymentApiFactory();
}

using EShop.BuildingBlocks.Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace EShop.Payment.API.Infrastructure.Security;

/// <summary>
/// The policy of the route that serves both a customer and staff and can tell them apart by its path. A staff-only route
/// asks for its permission directly.
///
/// <para>
/// The two routes that name a payment or an order, not a user, have no policy here on purpose. Whose it is, is known only
/// after it is loaded, and a policy's refusal is a 403, which would confirm that someone else's payment exists. Those
/// routes pass the caller's permission to the request instead, and it answers "not found".
/// </para>
/// </summary>
public static class PaymentPolicies
{
    /// <summary>The user the route names, or a holder of <c>payments.read</c>.</summary>
    public const string SameUserOrRead = "SameUserOrPaymentsRead";

    public static void AddPaymentPolicies(this AuthorizationOptions options)
    {
        options.AddPolicy(SameUserOrRead, policy =>
            policy.Requirements.Add(new SameUserOrPermissionRequirement(EShopPermissions.PaymentsRead)));
    }
}

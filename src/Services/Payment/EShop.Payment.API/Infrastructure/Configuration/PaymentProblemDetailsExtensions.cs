using EShop.BuildingBlocks.Infrastructure.Http;
using Stripe;

namespace EShop.Payment.API.Infrastructure.Configuration;

/// <summary>Payment-specific branches for <c>AddEShopProblemDetails</c>.</summary>
public static class PaymentProblemDetailsExtensions
{
    /// <summary>
    /// Answers 502 <c>PAYMENT_PROVIDER_REFUSED</c> when Stripe refused a request for a reason a retry cannot fix: a wrong
    /// secret key, an amount above its maximum. These were a 500 <c>InternalServerError</c>, which a client could not tell
    /// from a defect of ours (frontend-contracts F-53).
    /// <para>A failure that a retry can fix never gets here: the services turn it into
    /// <c>PaymentProviderUnavailableException</c>, which is a 503. Stripe's own message stays in the log, because it can
    /// name the key or the account.</para>
    /// </summary>
    public static ProblemDetailsExceptionOptions AddStripeRefusal(this ProblemDetailsExceptionOptions options)
        => options.Add((exception, context) => exception is StripeException
            ? EShopProblem.Create(
                context,
                StatusCodes.Status502BadGateway,
                detail: "The payment provider refused the request. Retrying will not help; please contact the shop.",
                errorCode: "PAYMENT_PROVIDER_REFUSED")
            : null);
}

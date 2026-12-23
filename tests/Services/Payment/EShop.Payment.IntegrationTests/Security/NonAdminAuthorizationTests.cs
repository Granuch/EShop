using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Payment.API.Infrastructure.Security;
using EShop.Payment.Domain.Entities;
using EShop.Payment.Domain.Interfaces;
using EShop.Payment.Infrastructure.Data;
using EShop.Payment.IntegrationTests.Fixtures;
using EShop.Payment.IntegrationTests.Webhooks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using EShop.Tests.Shared;

namespace EShop.Payment.IntegrationTests.Security;

/// <summary>
/// Who may call which Payment endpoint. The fixture's own caller is a signed-in customer (Payment audit Stage 3, H4/D2);
/// the tests that need another caller sign one in for themselves.
///
/// <para>
/// A customer and an administrator cannot tell the three payment permissions apart: one holds none, the other all. That
/// takes a caller who holds exactly the named permission and no known role, and one who holds every permission
/// <b>except</b> it. On the refund the second one holds <c>payments.write</c>, which must never be enough to send money
/// out.
/// </para>
///
/// <para>
/// <see cref="ProtectedRoutes"/> is the single list everything here uses: the behavioural tests send each route, and the
/// structural test checks the list against the endpoints the app actually registered, so an endpoint cannot ship without
/// a line here saying who may call it.
/// </para>
///
/// <para>Stripe is a mock throughout, so a refusal can also be shown to have asked it for nothing.</para>
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Security")]
public class NonAdminAuthorizationTests : AuthenticatedIntegrationTestBase
{
    private const string OtherUserId = "someone-else";
    private const string UnknownRole = "RegionalCashier";

    private const string CreateIntent = "POST /api/v1/payments/create-intent";
    private const string Settle = "POST /api/v1/payments";
    private const string SettleOffline = "POST /api/v1/payments/offline";
    private const string Refund = "POST /api/v1/payments/{id:guid}/refund";
    private const string Replay = "POST /api/v1/payments/webhooks/failed/replay";
    private const string GetById = "GET /api/v1/payments/{id:guid}";

    protected override string TestUserRole => "Customer";
    protected override string TestUserId => "customer-1";

    protected override PaymentApiFactory CreateFactory() => new StripeEnabledPaymentApiFactory();

    private StripeEnabledPaymentApiFactory Host => (StripeEnabledPaymentApiFactory)Factory;

    /// <param name="Policy">The one policy the endpoint carries; null is the bare <c>RequireAuthorization()</c>.</param>
    /// <param name="Permission">What a caller needs for a payment that is not theirs.</param>
    /// <param name="Refusal">What a signed-in caller without it is answered.</param>
    private sealed record Access(string? Policy, string Permission, HttpStatusCode Refusal = HttpStatusCode.Forbidden)
    {
        /// <summary>Whether owning the payment is enough. A route that names its permission directly has no way in for the owner.</summary>
        public bool AdmitsOwner => Policy != Permission;
    }

    private static Access Staff(string permission) => new(permission, permission);

    /// <summary>
    /// The endpoint admits any signed-in caller and looks at whose payment it is after loading it. The refusal is a 404,
    /// because a 403 would confirm that someone else's payment exists (Payment audit Stage 12).
    /// </summary>
    private static Access OwnerOr(string permission) => new(Policy: null, permission, HttpStatusCode.NotFound);

    /// <summary>Every route under <c>/api/</c>.</summary>
    private static readonly Dictionary<string, Access> ProtectedRoutes = new(StringComparer.Ordinal)
    {
        [CreateIntent] = OwnerOr(EShopPermissions.PaymentsWrite),
        [GetById] = OwnerOr(EShopPermissions.PaymentsRead),
        ["GET /api/v1/users/{userId}/payments"] = new(PaymentPolicies.SameUserOrRead, EShopPermissions.PaymentsRead),

        ["GET /api/v1/payments"] = Staff(EShopPermissions.PaymentsRead),
        ["GET /api/v1/payments/stats"] = Staff(EShopPermissions.PaymentsRead),
        ["GET /api/v1/payments/export"] = Staff(EShopPermissions.PaymentsRead),
        ["GET /api/v1/payments/simulation"] = Staff(EShopPermissions.PaymentsRead),
        // Admin panel S11. No way in for the owner, unlike GET /{id} beside it: the timeline names operators, carries
        // Stripe event ids and quotes decline reasons.
        ["GET /api/v1/payments/{id:guid}/events"] = Staff(EShopPermissions.PaymentsRead),

        // The H4 defect: a customer could settle their own order through the simulator, bypassing Stripe.
        [Settle] = Staff(EShopPermissions.PaymentsWrite),
        // Declares an order paid without any money moving, so it is the one a customer would most like to reach.
        [SettleOffline] = Staff(EShopPermissions.PaymentsWrite),
        // Re-applies a payment outcome, so it is a write, and a customer reaching it could settle their own order by
        // resurrecting a delivery.
        [Replay] = Staff(EShopPermissions.PaymentsWrite),

        // The one action that moves money outward, on a permission of its own.
        [Refund] = Staff(EShopPermissions.PaymentsRefund),

        // Admin panel S15: this service's slice of the audit trail; the gateway serves the merged view.
        ["GET /api/v1/admin/audit"] = Staff(EShopPermissions.AuditRead),
        // Admin panel S19: Payment's slices of the System page's read-only settings and feature flags.
        ["GET /api/v1/admin/settings"] = Staff(EShopPermissions.SystemManage),
        ["GET /api/v1/admin/feature-flags"] = Staff(EShopPermissions.SystemManage),
    };

    private static IEnumerable<string> Routes => ProtectedRoutes.Keys;
    private static IEnumerable<string> OwnerRoutes => Routes.Where(r => ProtectedRoutes[r].AdmitsOwner);
    private static IEnumerable<string> StaffOnlyRoutes => Routes.Where(r => !ProtectedRoutes[r].AdmitsOwner);
    private static IEnumerable<string> WriteRoutes => Routes.Where(r => ProtectedRoutes[r].Permission == EShopPermissions.PaymentsWrite);

    [SetUp]
    public void AnswerForStripe()
    {
        Host.StripeCustomers
            .Setup(x => x.CreateOrGetCustomerAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("cus_1");
        Host.Stripe
            .Setup(x => x.CreatePaymentIntentAsync(It.IsAny<StripePaymentIntentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripePaymentIntentResult("pi_created", "cs_created", "requires_payment_method"));
        Host.Stripe
            .Setup(x => x.CreateRefundAsync(
                It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripeRefundResult("re_1", "succeeded"));
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAnonymousCaller_IsUnauthorized(string route)
    {
        using var anonymous = Factory.CreateClient();

        await AssertRefusedAsync(anonymous, route, await CreateTargetAsync(route, OtherUserId), HttpStatusCode.Unauthorized);
    }

    [TestCaseSource(nameof(Routes))]
    public async Task ACustomer_IsRefused_OnAnotherUsersPayment(string route)
        => await AssertRefusedAsync(
            Client, route, await CreateTargetAsync(route, OtherUserId), ProtectedRoutes[route].Refusal);

    /// <summary>The owner keeps what they can do with their own payment, holding no permission at all.</summary>
    [TestCaseSource(nameof(OwnerRoutes))]
    public async Task TheOwner_IsServed(string route)
        => await AssertServedAsync(Client, route, await CreateTargetAsync(route, TestUserId));

    /// <summary>Owning the payment is not enough on a staff route: not to settle it, to refund it or to read its timeline.</summary>
    [TestCaseSource(nameof(StaffOnlyRoutes))]
    public async Task TheOwner_IsForbidden_OnAStaffRoute(string route)
        => await AssertRefusedAsync(Client, route, await CreateTargetAsync(route, TestUserId), HttpStatusCode.Forbidden);

    /// <summary>
    /// Everything but the one permission the route needs, on a payment that is not the caller's. On the refund this caller
    /// holds <c>payments.write</c>, and on every other write <c>payments.refund</c>.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithEveryOtherPermission_IsRefused(string route)
    {
        using var client = SignIn(role: null, AllExcept(ProtectedRoutes[route].Permission));

        await AssertRefusedAsync(
            client, route, await CreateTargetAsync(route, OtherUserId), ProtectedRoutes[route].Refusal);
    }

    /// <summary>
    /// The caller the role check refused: no <c>Admin</c>, only the permission, on a payment that is not theirs. The role
    /// name has no bundle in the code, which is how a role made in the admin panel reaches a service.
    /// </summary>
    [TestCaseSource(nameof(Routes))]
    public async Task ACallerWithOnlyTheNamedPermission_IsServed(string route)
    {
        using var client = SignIn(UnknownRole, ProtectedRoutes[route].Permission);

        await AssertServedAsync(client, route, await CreateTargetAsync(route, OtherUserId));
    }

    [TestCaseSource(nameof(Routes))]
    public async Task AnAdministrator_IsServed(string route)
    {
        using var client = SignIn(RolePermissionBundles.AdminRole);

        await AssertServedAsync(client, route, await CreateTargetAsync(route, OtherUserId));
    }

    /// <summary>
    /// The rule this service's permissions exist for, on a card payment, where a refund is real money. Recording payments
    /// gives no way to send one back, whether the payment is a customer's or the operator's own.
    /// </summary>
    [TestCase(OtherUserId)]
    [TestCase("customer-1")]
    public async Task AWriter_CannotRefund_AndStripeIsNeverAsked(string ownerId)
    {
        using var writer = SignIn(UnknownRole, EShopPermissions.PaymentsRead, EShopPermissions.PaymentsWrite);
        var payment = await SeedCapturedCardPaymentAsync(ownerId);

        using var response = await writer.PostAsJsonAsync($"/api/v1/payments/{payment.Id}/refund", new { Reason = "Damaged" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await Factory.FindByOrderIdAsync(payment.OrderId))!.Status, Is.EqualTo(PaymentStatus.Success));
        Assert.That(Host.Stripe.Invocations, Is.Empty);
    }

    [Test]
    public async Task AHolderOfTheRefundPermission_RefundsACardPayment_Once_ForItsRecordedAmount()
    {
        using var client = SignIn(UnknownRole, EShopPermissions.PaymentsRefund);
        var payment = await SeedCapturedCardPaymentAsync(OtherUserId);

        using var response = await client.PostAsJsonAsync($"/api/v1/payments/{payment.Id}/refund", new { Reason = "Damaged" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That((await Factory.FindByOrderIdAsync(payment.OrderId))!.Status, Is.EqualTo(PaymentStatus.Refunded));
        Host.Stripe.Verify(
            x => x.CreateRefundAsync(payment.PaymentIntentId, payment.Amount, payment.Currency, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>The separation holds the other way too: whoever may give money back may not declare an order paid.</summary>
    [TestCaseSource(nameof(WriteRoutes))]
    public async Task AHolderOfOnlyTheRefundPermission_CannotRecordAPayment(string route)
    {
        using var client = SignIn(UnknownRole, EShopPermissions.PaymentsRefund);

        await AssertRefusedAsync(
            client, route, await CreateTargetAsync(route, OtherUserId), ProtectedRoutes[route].Refusal);
    }

    /// <summary>A permission adds to ownership and never replaces it: staff who may only read payments still pay their own order.</summary>
    [Test]
    public async Task AReader_StillPaysTheirOwnOrder()
    {
        using var reader = SignIn(role: null, EShopPermissions.PaymentsRead);

        await AssertServedAsync(reader, CreateIntent, await CreateTargetAsync(CreateIntent, TestUserId));
    }

    /// <summary>
    /// Someone else's payment and one that does not exist are the same answer, whichever other permissions the caller
    /// holds: <c>payments.write</c> must not turn this read into a way to probe for payment ids.
    /// </summary>
    [TestCase]
    [TestCase(EShopPermissions.PaymentsWrite)]
    [TestCase(EShopPermissions.PaymentsRefund)]
    public async Task WithoutTheReadPermission_SomeoneElsesPayment_LooksLikeAnUnknownOne(params string[] permissions)
    {
        using var client = SignIn(role: null, permissions);
        var theirs = await Factory.SeedPaymentAsync(OtherUserId);

        using var forTheirs = await client.GetAsync($"/api/v1/payments/{theirs.Id}");
        using var forUnknown = await client.GetAsync($"/api/v1/payments/{Guid.NewGuid()}");

        Assert.That(forTheirs.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(forUnknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await ProblemAsync(forTheirs), Is.EqualTo(await ProblemAsync(forUnknown)));
    }

    /// <summary>
    /// On a staff route the permission is checked before anything is looked up, so a refused caller learns nothing about
    /// which payments exist.
    /// </summary>
    [TestCase(EShopPermissions.PaymentsWrite, HttpStatusCode.Forbidden)]
    [TestCase(EShopPermissions.PaymentsRefund, HttpStatusCode.NotFound)]
    public async Task RefundingAnUnknownPayment_IsA404OnlyToAHolderOfTheRefundPermission(string permission, HttpStatusCode expected)
    {
        using var client = SignIn(role: null, permission);

        using var response = await client.PostAsJsonAsync($"/api/v1/payments/{Guid.NewGuid()}/refund", new { Reason = "x" });

        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    /// <summary>
    /// The ownership check needs to know who is asking. A token that names nobody is refused before it, unless the caller
    /// holds the permission and so needs no owner to be compared with.
    /// </summary>
    [TestCase(GetById)]
    [TestCase(CreateIntent)]
    public async Task ATokenThatNamesNobody_IsUnauthorized_UnlessItCarriesThePermission(string route)
    {
        using var nobody = SignInAs(subject: "", role: "Customer");
        using var operatorWithoutId = SignInAs(subject: "", role: null, ProtectedRoutes[route].Permission);

        await AssertRefusedAsync(nobody, route, await CreateTargetAsync(route, OtherUserId), HttpStatusCode.Unauthorized);
        await AssertServedAsync(operatorWithoutId, route, await CreateTargetAsync(route, OtherUserId));
    }

    [Test]
    public void EveryEndpoint_IsListedHere_WithItsPolicy()
    {
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => m != "HEAD")
                .Select(m => (Route: $"{m} {e.RoutePattern.RawText!.TrimEnd('/')}", e.Metadata)))
            .ToList();

        Assert.That(endpoints.Select(e => e.Route), Is.EquivalentTo(ProtectedRoutes.Keys),
            "an endpoint added or removed must be listed in ProtectedRoutes with who may call it");

        Assert.Multiple(() =>
        {
            foreach (var (route, metadata) in endpoints)
            {
                // The whole list, not "contains": policies add up, so a second one would refuse a caller the first admits.
                var policies = metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy);

                Assert.That(policies, Is.EqualTo(new[] { ProtectedRoutes[route].Policy }), $"{route} must carry exactly this policy");
                Assert.That(metadata.GetMetadata<IAllowAnonymous>(), Is.Null, $"{route} must not be anonymous");
            }
        });
    }

    /// <summary>
    /// frontend-contracts R6 (F-08, F-45). Every admin-only endpoint here must be refused at the gateway too: either it
    /// is not proxied at all, or the YARP route it lands on carries <c>AdminArea</c>. This reads the gateway's shipped
    /// <c>appsettings.json</c>, so a new admin endpoint on a path the gateway proxies under a storefront route fails
    /// here until the gateway gains a route for it. Before R6 every Payment admin endpoint landed on
    /// <c>payments-route</c>, which only asks for a token. The unrouted list is what the gateway serves itself or fans
    /// out to directly, never through a YARP route.
    /// </summary>
    [Test]
    public void EveryAdminEndpoint_IsBehindTheGatewaysAdminGate()
    {
        var report = GatewayAdminGate.Check(Factory.Services);

        Assert.That(report.Violations, Is.Empty);
        Assert.That(
            report.AdminEndpoints.Except(report.Routed),
            Is.EquivalentTo(new[] { "GET /api/v1/admin/audit", "GET /api/v1/admin/settings", "GET /api/v1/admin/feature-flags" }),
            "an admin endpoint the gateway does not proxy, other than these, means a route stopped matching its path");
    }

    private static string[] AllExcept(string permission) => [.. EShopPermissions.All.Where(p => p != permission)];

    /// <summary>A client for <see cref="TestUserId"/> with this role and these permissions, so it owns what the fixture's customer owns.</summary>
    private HttpClient SignIn(string? role, params string[] permissions) => SignInAs(TestUserId, role, permissions);

    private HttpClient SignInAs(string subject, string? role, params string[] permissions)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAccessToken.Create(PaymentApiFactory.TokenSettings, subject, role is null ? [] : [role], permissions));
        return client;
    }

    private Task<PaymentTransaction> SeedCapturedCardPaymentAsync(string ownerId)
        => Factory.SeedPaymentAsync(ownerId, PaymentStatus.Success, 99.99m, PaymentMethodType.Stripe, "pi_captured");

    /// <summary>
    /// A payment in the state the route applies to, so that a caller who is let in gets a success. If a policy were
    /// dropped, the refused request would then really change the payment rather than fail on its state.
    /// </summary>
    private async Task<PaymentTransaction> CreateTargetAsync(string route, string ownerId)
    {
        switch (route)
        {
            case Refund:
                return await SeedCapturedCardPaymentAsync(ownerId);

            case Replay:
                // A captured delivery that says this payment succeeded.
                var intent = StripeWebhooks.NewIntentId();
                var payment = await Factory.SeedPaymentAsync(ownerId, PaymentStatus.Processing, intentId: intent);
                using (var scope = Factory.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
                    db.FailedStripeWebhooks.Add(FailedStripeWebhook.Capture(
                        $"evt_{payment.Id:N}",
                        "payment_intent.succeeded",
                        StripeWebhooks.Event("payment_intent.succeeded", intent, "succeeded"),
                        signatureHeader: "",
                        error: "seeded",
                        DateTime.UtcNow));
                    await db.SaveChangesAsync();
                }

                return payment;

            default:
                return await Factory.SeedPaymentAsync(ownerId);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route, PaymentTransaction target)
    {
        var method = route[..route.IndexOf(' ')];
        var path = route[(method.Length + 1)..]
            .Replace("{id:guid}", target.Id.ToString())
            .Replace("{userId}", target.UserId);

        object? body = route switch
        {
            CreateIntent or Settle => new { target.OrderId },
            SettleOffline => new { target.OrderId, Reference = "TRF-1" },
            Refund => new { Reason = "Damaged" },
            Replay => new { },
            _ => null
        };

        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType())
        };
        return await client.SendAsync(request);
    }

    /// <summary>The status code alone would pass if the change ran and only the response reported a refusal.</summary>
    private async Task AssertRefusedAsync(HttpClient client, string route, PaymentTransaction target, HttpStatusCode expected)
    {
        var before = await StoredStateAsync(target);

        using var response = await SendAsync(client, route, target);

        Assert.That(response.StatusCode, Is.EqualTo(expected),
            $"{route} needs {ProtectedRoutes[route].Permission}; body: {await response.Content.ReadAsStringAsync()}");
        Assert.That(await StoredStateAsync(target), Is.EqualTo(before), $"a refused {route} must change nothing");
        Assert.That(Host.Stripe.Invocations, Is.Empty, $"a refused {route} must not reach Stripe");
    }

    private async Task AssertServedAsync(HttpClient client, string route, PaymentTransaction target)
    {
        var before = await StoredStateAsync(target);

        using var response = await SendAsync(client, route, target);

        Assert.That(response.IsSuccessStatusCode, Is.True,
            $"{route} answered {(int)response.StatusCode}; body: {await response.Content.ReadAsStringAsync()}");
        if (!route.StartsWith("GET ", StringComparison.Ordinal))
        {
            Assert.That(await StoredStateAsync(target), Is.Not.EqualTo(before), $"{route} must have changed the payment");
        }
    }

    /// <summary>Everything a route here can change about a payment.</summary>
    private async Task<(PaymentStatus Status, PaymentMethodType Method, string IntentId, int Events)> StoredStateAsync(
        PaymentTransaction payment)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var stored = await db.PaymentTransactions.AsNoTracking().SingleAsync(p => p.Id == payment.Id);

        return (stored.Status, stored.PaymentMethod, stored.PaymentIntentId,
            await db.PaymentEvents.AsNoTracking().CountAsync(e => e.PaymentTransactionId == payment.Id));
    }

    /// <summary>The parts of a problem body a client can tell two answers apart by; the trace id always differs.</summary>
    private static async Task<(string? Title, string? Detail, string? ErrorCode)> ProblemAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string? Read(string name) => body.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;

        return (Read("title"), Read("detail"), Read("errorCode"));
    }
}

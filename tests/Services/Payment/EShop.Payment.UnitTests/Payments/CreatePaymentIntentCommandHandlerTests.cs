using EShop.BuildingBlocks.Application.Abstractions;
using EShop.BuildingBlocks.Messaging.Events;
using EShop.Payment.Domain.Interfaces;
using EShop.Payment.Application.Payments.Commands.CreatePaymentIntent;
using EShop.Payment.Domain.Entities;
using EShop.Payment.Infrastructure.Data;
using EShop.Payment.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace EShop.Payment.UnitTests.Payments;

/// <summary>
/// Payment audit Stage 2 (C2, D4): /create-intent pays the payment Payment recorded for the order, for exactly its
/// amount and currency; the request names only the order.
/// </summary>
[TestFixture]
public class CreatePaymentIntentCommandHandlerTests
{
    private PaymentDbContext _db = null!;
    private Mock<IStripeCustomerService> _customers = null!;
    private Mock<IStripePaymentService> _stripe = null!;
    private Mock<IIntegrationEventOutbox> _outbox = null!;

    [SetUp]
    public void SetUp()
    {
        _db = new PaymentDbContext(new DbContextOptionsBuilder<PaymentDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        _customers = new Mock<IStripeCustomerService>(MockBehavior.Strict);
        _stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        _outbox = new Mock<IIntegrationEventOutbox>();
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    private CreatePaymentIntentCommandHandler Handler() => new(
        new PaymentRepository(_db),
        _customers.Object,
        _stripe.Object,
        _outbox.Object,
        Mock.Of<ILogger<CreatePaymentIntentCommandHandler>>());

    private async Task<PaymentTransaction> SeedAsync(
        string userId = "user-1",
        decimal amount = 100m,
        PaymentStatus status = PaymentStatus.Pending,
        PaymentMethodType method = PaymentMethodType.Stripe,
        string intentId = "")
    {
        var payment = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            UserId = userId,
            Amount = amount,
            Currency = "USD",
            PaymentMethod = method,
            PaymentIntentId = intentId,
            Status = status,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.PaymentTransactions.Add(payment);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return payment;
    }

    private Task<PaymentTransaction> StoredAsync(Guid orderId)
        => _db.PaymentTransactions.AsNoTracking().SingleAsync(x => x.OrderId == orderId);

    private void StripeAccepts(Action<StripePaymentIntentRequest>? capture = null)
    {
        _customers
            .Setup(x => x.CreateOrGetCustomerAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("cus_test_123");
        _stripe
            .Setup(x => x.CreatePaymentIntentAsync(It.IsAny<StripePaymentIntentRequest>(), It.IsAny<CancellationToken>()))
            .Callback<StripePaymentIntentRequest, CancellationToken>((r, _) => capture?.Invoke(r))
            .ReturnsAsync(new StripePaymentIntentResult("pi_test_123", "cs_test_123", "requires_payment_method"));
    }

    [Test]
    public async Task Handle_ChargesTheRecordedAmountAndCurrency_AndStartsThePayment()
    {
        var seeded = await SeedAsync(amount: 123.45m);
        StripePaymentIntentRequest? sent = null;
        StripeAccepts(r => sent = r);

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, "user@test.com"), CancellationToken.None);

        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.ClientSecret, Is.EqualTo("cs_test_123"));
            Assert.That(sent!.Amount, Is.EqualTo(123.45m));
            Assert.That(sent.Currency, Is.EqualTo("USD"));
            Assert.That(sent.PaymentId, Is.EqualTo(seeded.Id));
        });

        var stored = await StoredAsync(seeded.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Processing));
            Assert.That(stored.PaymentIntentId, Is.EqualTo("pi_test_123"));
            Assert.That(stored.StripeCustomerId, Is.EqualTo("cus_test_123"));
        });
        _outbox.Verify(x => x.Enqueue(It.IsAny<PaymentCreatedEvent>(), It.IsAny<string?>()), Times.Once);
    }

    /// <summary>OrderCreatedEvent has not reached Payment yet. Nothing may be created from the request instead.</summary>
    [Test]
    public async Task Handle_BeforeTheOrdersPaymentIsRecorded_IsNotReady_AndStripeIsNotCalled()
    {
        var orderId = Guid.NewGuid();

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(orderId, "user-1", false, null), CancellationToken.None);

        Assert.That(result.Error!.Code, Is.EqualTo("PAYMENT_NOT_READY"));
        Assert.That(await _db.PaymentTransactions.AnyAsync(), Is.False);
        _stripe.VerifyNoOtherCalls();
        _customers.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Handle_ForAnotherUsersOrder_IsNotFound_AndStripeIsNotCalled()
    {
        var seeded = await SeedAsync(userId: "user-2");

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, null), CancellationToken.None);

        Assert.That(result.Error!.Code, Is.EqualTo("PAYMENT_NOT_FOUND"));
        Assert.That((await StoredAsync(seeded.OrderId)).Status, Is.EqualTo(PaymentStatus.Pending));
        _stripe.VerifyNoOtherCalls();
        _customers.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Handle_ACallerWhoMayPayForOthers_StartsTheCustomersPayment_UnderTheCustomer()
    {
        var seeded = await SeedAsync(userId: "user-2");
        StripeAccepts();

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "staff-1", true, null), CancellationToken.None);

        Assert.That(result.IsSuccess, Is.True);
        _customers.Verify(x => x.CreateOrGetCustomerAsync("user-2", null, It.IsAny<CancellationToken>()), Times.Once);
    }

    // A simulated payment in flight: an admin is settling it through the simulator, so there is no card to pay.
    [TestCase(PaymentStatus.Processing, PaymentMethodType.Mock, "")]
    [TestCase(PaymentStatus.Pending, PaymentMethodType.Stripe, "pi_existing")]
    [TestCase(PaymentStatus.Success, PaymentMethodType.Stripe, "pi_existing")]
    [TestCase(PaymentStatus.Cancelled, PaymentMethodType.None, "")]
    [TestCase(PaymentStatus.Pending, PaymentMethodType.Mock, "")]
    // A Stripe payment that never got an intent and has ended: the order was cancelled before the customer began
    // paying, or an earlier attempt failed. Only the status says it is over (the S2 F2 round found this uncovered).
    [TestCase(PaymentStatus.Cancelled, PaymentMethodType.Stripe, "")]
    [TestCase(PaymentStatus.Failed, PaymentMethodType.Stripe, "")]
    public async Task Handle_WhenThePaymentIsNotAwaitingStripe_IsAConflict(PaymentStatus status, PaymentMethodType method, string intentId)
    {
        var seeded = await SeedAsync(status: status, method: method, intentId: intentId);

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, null), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error!.Code, Is.EqualTo("PAYMENT_ALREADY_EXISTS"));
            // F-52: the detail names the state, so a client can tell a paid order from a cancelled one.
            Assert.That(result.Error.Message, Does.Contain($"payment is {status} and"));
        });
        _stripe.VerifyNoOtherCalls();
        _customers.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Frontend-contracts F-52. The customer comes back to a payment whose intent is recorded — a reload, a second tab, a
    /// retry after a lost response. The secret is read back from Stripe for the same intent; nothing is created and
    /// nothing is written. This used to be a 409, and a customer who had lost the secret could not pay at all.
    /// </summary>
    [Test]
    public async Task Handle_WhenTheIntentIsAlreadyRecorded_ReturnsItsClientSecretFromStripe_AndWritesNothing()
    {
        var seeded = await SeedAsync(status: PaymentStatus.Processing, intentId: "pi_existing");
        _stripe
            .Setup(x => x.GetPaymentIntentAsync("pi_existing", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StripePaymentIntentResult("pi_existing", "cs_again", "requires_payment_method"));

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, "user@test.com"), CancellationToken.None);

        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.PaymentId, Is.EqualTo(seeded.Id));
            Assert.That(result.Value.PaymentIntentId, Is.EqualTo("pi_existing"));
            Assert.That(result.Value.ClientSecret, Is.EqualTo("cs_again"));
            Assert.That(result.Value.Status, Is.EqualTo("requires_payment_method"));
        });

        var stored = await StoredAsync(seeded.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Processing));
            Assert.That(stored.PaymentIntentId, Is.EqualTo("pi_existing"));
        });
        _stripe.Verify(x => x.GetPaymentIntentAsync("pi_existing", It.IsAny<CancellationToken>()), Times.Once);
        _stripe.VerifyNoOtherCalls();
        _customers.VerifyNoOtherCalls();
        _outbox.VerifyNoOtherCalls();
    }

    /// <summary>The ownership check runs first: resuming must not hand another customer's client secret out.</summary>
    [Test]
    public async Task Handle_ForAnotherUsersStartedPayment_IsNotFound_AndStripeIsNotAsked()
    {
        var seeded = await SeedAsync(userId: "user-2", status: PaymentStatus.Processing, intentId: "pi_theirs");

        var result = await Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, null), CancellationToken.None);

        Assert.That(result.Error!.Code, Is.EqualTo("PAYMENT_NOT_FOUND"));
        _stripe.VerifyNoOtherCalls();
        _customers.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Handle_WhenStripeIsUnavailableWhileResuming_Propagates_AndWritesNothing()
    {
        var seeded = await SeedAsync(status: PaymentStatus.Processing, intentId: "pi_existing");
        _stripe
            .Setup(x => x.GetPaymentIntentAsync("pi_existing", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PaymentProviderUnavailableException("test", new HttpRequestException("timeout")));

        Assert.ThrowsAsync<PaymentProviderUnavailableException>(() => Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, null), CancellationToken.None));

        var stored = await StoredAsync(seeded.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Processing));
            Assert.That(stored.PaymentIntentId, Is.EqualTo("pi_existing"));
        });
        _outbox.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Payment audit Stage 6 (H2). Failing to reach Stripe says nothing about the payment. It used to be recorded
    /// Failed with a PaymentFailedEvent, so Ordering cancelled the order, and the payment could never be started again.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Handle_WhenStripeIsUnavailable_RecordsNothing_AndPropagates(bool atCustomerCreation)
    {
        var seeded = await SeedAsync();
        var unavailable = new PaymentProviderUnavailableException("test", new HttpRequestException("timeout"));
        var customer = _customers
            .Setup(x => x.CreateOrGetCustomerAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()));
        if (atCustomerCreation)
        {
            customer.ThrowsAsync(unavailable);
        }
        else
        {
            customer.ReturnsAsync("cus_test_123");
            _stripe
                .Setup(x => x.CreatePaymentIntentAsync(It.IsAny<StripePaymentIntentRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(unavailable);
        }

        Assert.ThrowsAsync<PaymentProviderUnavailableException>(() => Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, "user@test.com"), CancellationToken.None));

        await AssertNothingRecordedAsync(seeded.OrderId);
    }

    /// <summary>A defect or a misconfiguration (an invalid request, a bad key) is not the payment failing either.</summary>
    [Test]
    public async Task Handle_WhenStripeFailsForAnyOtherReason_RecordsNothing_AndPropagates()
    {
        var seeded = await SeedAsync();
        _customers
            .Setup(x => x.CreateOrGetCustomerAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("cus_test_123");
        _stripe
            .Setup(x => x.CreatePaymentIntentAsync(It.IsAny<StripePaymentIntentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Stripe payment intent API error"));

        Assert.ThrowsAsync<InvalidOperationException>(() => Handler().Handle(
            new CreatePaymentIntentCommand(seeded.OrderId, "user-1", false, "user@test.com"), CancellationToken.None));

        await AssertNothingRecordedAsync(seeded.OrderId);
    }

    private async Task AssertNothingRecordedAsync(Guid orderId)
    {
        var stored = await StoredAsync(orderId);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Pending));
            Assert.That(stored.PaymentIntentId, Is.Empty);
            Assert.That(stored.ErrorMessage, Is.Null);
        });
        _outbox.Verify(x => x.Enqueue(It.IsAny<PaymentFailedEvent>(), It.IsAny<string?>()), Times.Never);
        _outbox.Verify(x => x.Enqueue(It.IsAny<PaymentCreatedEvent>(), It.IsAny<string?>()), Times.Never);
    }
}

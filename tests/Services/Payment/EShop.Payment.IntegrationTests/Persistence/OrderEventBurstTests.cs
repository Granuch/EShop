using System.Collections.Concurrent;
using EShop.BuildingBlocks.Infrastructure.Consumers;
using EShop.BuildingBlocks.Infrastructure.Services;
using EShop.BuildingBlocks.Messaging.Events;
using EShop.Payment.Application.Payments.Refunds;
using EShop.Payment.Domain.Entities;
using EShop.Payment.Domain.Interfaces;
using EShop.Payment.Infrastructure.Configuration;
using EShop.Payment.Infrastructure.Consumers;
using EShop.Payment.Infrastructure.Data;
using EShop.Payment.Infrastructure.Repositories;
using EShop.Payment.IntegrationTests.Fixtures;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace EShop.Payment.IntegrationTests.Persistence;

/// <summary>
/// Several events of one order handled at the same instant, on PostgreSQL, each by the real consumer on its own
/// connection, as MassTransit runs them (up to ten at once per queue, and more with several Payment replicas).
///
/// <para>Quick edits of an order used to leave its payment on an old total for good. All the changes read the payment
/// at one row version, one save won, and the rest failed and were retried in step, colliding again each time, until the
/// retries ran out and the messages, sometimes the newest among them, went to
/// <c>payment_order_total_changed_error</c>. So these tests ask for more than the right amount in the end: <b>no
/// attempt may fail</b>, because every failure spends one of the few retries.</para>
///
/// <para>The overlap is staged, not timed. After reading the payment, each consumer waits until all the others have
/// read it too. If the others cannot get that far, because the order's events are handled one at a time, the wait ends
/// after <see cref="OverlapWindow"/>.</para>
/// </summary>
[TestFixture]
public class OrderEventBurstTests
{
    private const string IntentId = "pi_burst_1";
    private const decimal OriginalAmount = 10m;
    private static readonly TimeSpan OverlapWindow = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);
    private static readonly DateTime FirstChangeAt = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

    private string _connectionString = null!;

    [SetUp]
    public async Task CreateDatabaseAsync() => _connectionString = await PostgresTestServer.CreateDatabaseAsync();

    [TearDown]
    public void ReleaseDatabase() => PostgresTestServer.ReleaseDatabase(_connectionString);

    [TestCase(new[] { 1, 2, 3, 4, 5, 6 }, TestName = "ABurstOfItemChanges_ArrivingInOrder_EndsOnTheNewestTotal_AndNoneFails")]
    [TestCase(new[] { 6, 5, 4, 3, 2, 1 }, TestName = "ABurstOfItemChanges_ArrivingNewestFirst_EndsOnTheNewestTotal_AndNoneFails")]
    [TestCase(new[] { 3, 6, 1, 5, 2, 4 }, TestName = "ABurstOfItemChanges_ArrivingMixed_EndsOnTheNewestTotal_AndNoneFails")]
    public async Task ABurstOfItemChanges(int[] arrival)
    {
        var payment = await SeedAsync(PaymentStatus.Pending);
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        var overlap = new Overlap(arrival.Length);

        var failures = await RunTogetherAsync(arrival.Select(n =>
            (Func<Task>)(() => ConsumeChangeAsync(Change(payment.OrderId, n), stripe.Object, overlap))));

        var stored = await ReadAsync(payment.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.Empty, "each failure spends a retry, and the last one loses the change");
            Assert.That(stored.Amount, Is.EqualTo(TotalAfter(6)));
            Assert.That(stored.AmountAsOf, Is.EqualTo(FirstChangeAt.AddMilliseconds(6)));
        });
    }

    /// <summary>
    /// The customer already has a card form open. What Stripe will charge and what the payment says must be the same
    /// amount, and Stripe must not be sent an older total after a newer one.
    /// </summary>
    [Test]
    public async Task ABurstOfItemChanges_WithAnOpenStripeIntent_LeavesStripeAndThePaymentOnTheNewestTotal()
    {
        var payment = await SeedAsync(PaymentStatus.Processing, IntentId);
        var sentToStripe = new ConcurrentQueue<decimal>();
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        stripe.Setup(s => s.UpdatePaymentIntentAmountAsync(IntentId, It.IsAny<decimal>(), "USD", It.IsAny<CancellationToken>()))
            .Returns(async (string _, decimal amount, string _, CancellationToken _) =>
            {
                await Task.Delay(20);
                sentToStripe.Enqueue(amount);
                return "requires_payment_method";
            });
        var overlap = new Overlap(6);

        var failures = await RunTogetherAsync(new[] { 3, 6, 1, 5, 2, 4 }.Select(n =>
            (Func<Task>)(() => ConsumeChangeAsync(Change(payment.OrderId, n), stripe.Object, overlap))));

        var stored = await ReadAsync(payment.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.Empty);
            Assert.That(stored.Amount, Is.EqualTo(TotalAfter(6)));
            Assert.That(sentToStripe, Is.Ordered, "the totals grow with every change, so an older one would be smaller");
            Assert.That(sentToStripe.Last(), Is.EqualTo(TotalAfter(6)));
        });
    }

    /// <summary>One message delivered twice at once, with a newer change beside it.</summary>
    [Test]
    public async Task AChangeDeliveredTwiceAtOnce_IsAppliedOnce_AndNothingFails()
    {
        var payment = await SeedAsync(PaymentStatus.Pending);
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        var twice = Change(payment.OrderId, 1);
        var overlap = new Overlap(2);

        var failures = await RunTogetherAsync(
        [
            () => ConsumeChangeAsync(twice, stripe.Object, overlap),
            () => ConsumeChangeAsync(twice, stripe.Object, overlap),
            () => ConsumeChangeAsync(Change(payment.OrderId, 2), stripe.Object, overlap)
        ]);

        var stored = await ReadAsync(payment.OrderId);
        await using var db = NewContext();
        var claims = await db.Set<ProcessedMessage>().CountAsync();
        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.Empty);
            Assert.That(stored.Amount, Is.EqualTo(TotalAfter(2)));
            Assert.That(claims, Is.EqualTo(2));
        });
    }

    /// <summary>The customer edits the order and cancels it at once. The cancellation must not be the one that is lost.</summary>
    [Test]
    public async Task ACancellationInsideABurst_CancelsThePayment_AndNothingFails()
    {
        var payment = await SeedAsync(PaymentStatus.Pending);
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        var overlap = new Overlap(4);

        var failures = await RunTogetherAsync(
        [
            () => ConsumeChangeAsync(Change(payment.OrderId, 1), stripe.Object, overlap),
            () => ConsumeChangeAsync(Change(payment.OrderId, 2), stripe.Object, overlap),
            () => ConsumeCancellationAsync(payment.OrderId, stripe.Object, overlap),
            () => ConsumeChangeAsync(Change(payment.OrderId, 3), stripe.Object, overlap)
        ]);

        var stored = await ReadAsync(payment.OrderId);
        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.Empty);
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Cancelled));
        });
    }

    /// <summary>
    /// The order's first event and its cancellation, neither of which finds a payment. Both used to insert one, and the
    /// second failed on the unique order id.
    /// </summary>
    [Test]
    public async Task ANewOrderAndItsCancellation_AtTheSameInstant_LeaveOneCancelledPayment_AndNothingFails()
    {
        var orderId = Guid.NewGuid();
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        var overlap = new Overlap(2);

        var failures = await RunTogetherAsync(
        [
            () => ConsumeCreationAsync(orderId, overlap),
            () => ConsumeCancellationAsync(orderId, stripe.Object, overlap)
        ]);

        var stored = await ReadAsync(orderId);
        Assert.Multiple(() =>
        {
            Assert.That(failures, Is.Empty);
            Assert.That(stored.Status, Is.EqualTo(PaymentStatus.Cancelled));
        });
    }

    /// <summary>
    /// An item change that arrives while the new order's payment is written but not committed. It used to find no payment
    /// and spend a retry; it waits for the commit now.
    /// </summary>
    [Test]
    public async Task AnItemChange_WhileThePaymentIsBeingRecorded_WaitsForIt()
    {
        var orderId = Guid.NewGuid();
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);
        var creationIsWriting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlap = new Overlap(2, onRead: () => creationIsWriting.TrySetResult());

        var creation = ConsumeCreationAsync(orderId, overlap);
        await creationIsWriting.Task.WaitAsync(Soon);
        await ConsumeChangeAsync(Change(orderId, 1), stripe.Object, overlap).WaitAsync(Soon);
        await creation.WaitAsync(Soon);

        Assert.That((await ReadAsync(orderId)).Amount, Is.EqualTo(TotalAfter(1)));
    }

    /// <summary>Only the same order waits: a slow Stripe call for one order must not hold up the others.</summary>
    [Test]
    public async Task WhileOneOrdersEventIsBeingHandled_TheSameOrderWaits_AndAnotherDoesNot()
    {
        var busy = await SeedAsync(PaymentStatus.Pending);
        var other = await SeedAsync(PaymentStatus.Pending);
        var stripe = new Mock<IStripePaymentService>(MockBehavior.Strict);

        await using var holder = NewContext();
        var transaction = await holder.Database.BeginTransactionAsync();
        await new PaymentRepository(holder).LockOrderAsync(busy.OrderId);

        var waiting = ConsumeChangeAsync(Change(busy.OrderId, 1), stripe.Object);
        await ConsumeChangeAsync(Change(other.OrderId, 1), stripe.Object).WaitAsync(Soon);

        Assert.That((await ReadAsync(other.OrderId)).Amount, Is.EqualTo(TotalAfter(1)));
        Assert.That(waiting.IsCompleted, Is.False, "the same order's next event waits");

        await transaction.RollbackAsync();
        await waiting.WaitAsync(Soon);

        Assert.That((await ReadAsync(busy.OrderId)).Amount, Is.EqualTo(TotalAfter(1)), "released by a rollback too");
    }

    [Test]
    public async Task TheLock_OutsideATransaction_IsRefused()
    {
        await using var db = NewContext();

        Assert.ThrowsAsync<InvalidOperationException>(() => new PaymentRepository(db).LockOrderAsync(Guid.NewGuid()));
    }

    /// <summary>The order's total after change number <paramref name="change"/>; each change makes it larger.</summary>
    private static decimal TotalAfter(int change) => OriginalAmount * (change + 1);

    private static ConsumeContext<OrderTotalChangedEvent> Change(Guid orderId, int change) => Delivered(
        new OrderTotalChangedEvent
        {
            OrderId = orderId,
            UserId = "user-1",
            NewTotal = TotalAfter(change),
            TotalAsOf = FirstChangeAt.AddMilliseconds(change)
        });

    private static ConsumeContext<TMessage> Delivered<TMessage>(TMessage message)
        where TMessage : class
    {
        var context = new Mock<ConsumeContext<TMessage>>();
        context.SetupGet(x => x.Message).Returns(message);
        context.SetupGet(x => x.MessageId).Returns(Guid.NewGuid());
        context.SetupGet(x => x.CancellationToken).Returns(CancellationToken.None);
        return context.Object;
    }

    /// <summary>Runs the deliveries at once and returns the exceptions MassTransit would have retried.</summary>
    private static async Task<List<Exception>> RunTogetherAsync(IEnumerable<Func<Task>> deliveries)
    {
        var failures = new ConcurrentBag<Exception>();
        await Task.WhenAll(deliveries.Select(delivery => Task.Run(async () =>
        {
            try
            {
                await delivery();
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }))).WaitAsync(Soon);

        return [.. failures];
    }

    private async Task ConsumeChangeAsync(
        ConsumeContext<OrderTotalChangedEvent> message,
        IStripePaymentService stripe,
        Overlap? overlap = null)
    {
        await using var db = NewContext();
        await new OrderTotalChangedConsumer(
            db,
            RepositoryFor(db, overlap),
            db,
            stripe,
            NullLogger<OrderTotalChangedConsumer>.Instance).Consume(message);
    }

    private async Task ConsumeCancellationAsync(Guid orderId, IStripePaymentService stripe, Overlap overlap)
    {
        await using var db = NewContext();
        await new OrderCancelledConsumer(
            db,
            RepositoryFor(db, overlap),
            db,
            stripe,
            new Mock<IPaymentRefunder>(MockBehavior.Strict).Object,
            Options.Create(new CancelledOrderRefundSettings()),
            NullLogger<OrderCancelledConsumer>.Instance).Consume(Delivered(new OrderCancelledEvent
            {
                OrderId = orderId,
                UserId = "user-1",
                Reason = "changed my mind"
            }));
    }

    private async Task ConsumeCreationAsync(Guid orderId, Overlap overlap)
    {
        await using var db = NewContext();
        await new OrderCreatedConsumer(
            db,
            RepositoryFor(db, overlap),
            db,
            new Mock<IPaymentProcessor>(MockBehavior.Strict).Object,
            Options.Create(new StripeSettings { Enabled = true }),
            new IntegrationEventOutbox(db),
            NullLogger<OrderCreatedConsumer>.Instance).Consume(Delivered(new OrderCreatedEvent
            {
                OrderId = orderId,
                UserId = "user-1",
                TotalAmount = OriginalAmount
            }));
    }

    private PaymentDbContext NewContext() => new(new DbContextOptionsBuilder<PaymentDbContext>()
        .UseNpgsql(_connectionString)
        .Options);

    private async Task<PaymentTransaction> SeedAsync(PaymentStatus status, string intentId = "")
    {
        await using var db = NewContext();
        var payment = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            UserId = "user-1",
            Amount = OriginalAmount,
            Currency = "USD",
            PaymentMethod = PaymentMethodType.Stripe,
            PaymentIntentId = intentId,
            Status = status,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.PaymentTransactions.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    private async Task<PaymentTransaction> ReadAsync(Guid orderId)
    {
        await using var db = NewContext();
        return await db.PaymentTransactions.AsNoTracking().SingleAsync(p => p.OrderId == orderId);
    }

    /// <summary>
    /// The real repository, except that reading the order's payment also waits for the other consumers to have read it.
    /// </summary>
    private static IPaymentRepository RepositoryFor(PaymentDbContext db, Overlap? overlap)
    {
        var real = new PaymentRepository(db);
        if (overlap is null)
        {
            return real;
        }

        var repository = new Mock<IPaymentRepository>(MockBehavior.Strict);
        repository.Setup(r => r.LockOrderAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid orderId, CancellationToken ct) => real.LockOrderAsync(orderId, ct));
        repository.Setup(r => r.GetByOrderIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid orderId, CancellationToken ct) =>
            {
                var payment = await real.GetByOrderIdAsync(orderId, ct);
                await overlap.ReadAndWaitForTheOthersAsync();
                return payment;
            });
        repository.Setup(r => r.AddAsync(It.IsAny<PaymentTransaction>(), It.IsAny<CancellationToken>()))
            .Returns((PaymentTransaction payment, CancellationToken ct) => real.AddAsync(payment, ct));
        repository.Setup(r => r.UpdateAsync(It.IsAny<PaymentTransaction>(), It.IsAny<CancellationToken>()))
            .Returns((PaymentTransaction payment, CancellationToken ct) => real.UpdateAsync(payment, ct));
        return repository.Object;
    }

    /// <summary>Opens once all the consumers have read, or once the first one has waited long enough for the rest.</summary>
    private sealed class Overlap(int consumers, Action? onRead = null)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waitingFor = consumers;

        public async Task ReadAndWaitForTheOthersAsync()
        {
            onRead?.Invoke();
            if (Interlocked.Decrement(ref _waitingFor) == 0)
            {
                _open.TrySetResult();
            }

            await Task.WhenAny(_open.Task, Task.Delay(OverlapWindow));
            _open.TrySetResult();
        }
    }
}

# Payment Service

Payment processing service with Stripe-oriented integration and event-driven workflow participation.

---

## Overview

Payment Service provides:
- Payment lifecycle handling
- Stripe integration paths and webhook-related runtime support
- Event-driven communication with ordering workflow
- Configuration and safety guards by environment
- Health and telemetry integration

---

## Technology

| Component | Technology | Purpose |
|-----------|------------|---------|
| Runtime | ASP.NET Core (.NET 10) | API host |
| Database | PostgreSQL | Payment persistence |
| Messaging | RabbitMQ + MassTransit | Async workflow events |
| Payment integration | Stripe configuration/services | Payment processing |
| Security | JWT + policy handlers | Protected payment access |
| Observability | Serilog + OpenTelemetry + Prometheus | Logs, traces, metrics |

---

## Project Structure

Payment service follows layered architecture:

- `EShop.Payment.API`
- `EShop.Payment.Application`
- `EShop.Payment.Domain`
- `EShop.Payment.Infrastructure`

---

## Runtime Characteristics

### Environment Safety

Startup includes strict checks for:
- JWT configuration strength
- placeholder values in non-local environments
- unsafe Stripe webhook verification bypass outside allowed environments

### Database Initialization

Service applies migrations at startup with retry behavior for delayed database readiness.

### Authorization

Asks for permissions, never for a role: `payments.read`, `payments.write` and, for refunds alone, `payments.refund`. A
customer needs none of them for their own payments.

---

## Workflow Role

Payment service participates in asynchronous order flow by:
- consuming relevant payment-triggering events
- processing payment outcomes
- publishing payment result events for ordering updates

### One order's events are handled one at a time

`OrderCreatedEvent`, `OrderTotalChangedEvent` and `OrderCancelledEvent` arrive in three queues, and each queue is
consumed in parallel. Before it reads the payment, each consumer takes a PostgreSQL advisory lock on the order
(`IPaymentRepository.LockOrderAsync`), which ends with its transaction. So events of one order wait for each other, in
one Payment replica or several, and events of other orders do not.

- **Order of arrival does not matter.** `PaymentTransaction.AmountAsOf` holds the instant of the total the payment
  reflects, and an older total that arrives later is ignored.
- **Webhooks and requests do not take the lock.** If one of them changes the payment while a consumer is working on it,
  the row version (`xmin`) rejects whichever saves second, and the consumer's message is retried.
- **An amount that is already charged is not revised.** The message goes to `payment_order_total_changed_error` at once,
  for a person to refund the payment or correct the order.

Without the lock, several quick edits of an order collided on the row version and were retried in step until the retries
ran out. If the newest total was among the messages that ended in the error queue, the payment stayed on an old amount.
See [Payments left on an old amount](#payments-left-on-an-old-amount) for finding such payments.

---

## API Areas (High Level)

**Full endpoint-by-endpoint contracts (routes, both auth layers, request/response shapes, error
tables, TypeScript types) live in
[frontend/payment.md](../01-overview/frontend/payment.md), the authoritative source. This section
is a summary, not a duplicate.**

16 endpoints:
- **Storefront**: `create-intent` (returns a Stripe `clientSecret`; a repeat call for the same
  order **resumes** the existing intent rather than erroring, fixed after the frontend-contracts
  audit — see [frontend/payment.md](../01-overview/frontend/payment.md#post-apiv1paymentscreate-intent));
  get by id (another user's payment is 404, not 403); `GET /api/v1/users/{userId}/payments`.
  The owner needs no permission. Staff need `payments.read` to read someone else's payment and
  `payments.write` to start one.
  `status` and `paymentMethod` are sent as PascalCase names (`"Success"`, `"Stripe"`), like every
  service's enums. USD only.
- **Admin**: list, stats, CSV export, the per-payment event timeline with its actor and the
  simulation diagnostics need `payments.read`; `POST /payments` settle, offline settle and
  failed-webhook replay need `payments.write`; refund needs `payments.refund`, which `payments.write`
  does not include (see [frontend/payment.md](../01-overview/frontend/payment.md#admin-panel)).
- **Not routed through the gateway**: `POST /webhooks/stripe` (Stripe's own signature, no JWT).

After Stripe confirms a payment, the order moves to `Paid` asynchronously through the webhook —
the client polls the order, not the payment.

Gateway and service policies control route protection. Like Ordering's, each Payment admin
endpoint has its own gateway route with the `AdminArea` policy, ahead of the storefront's
`/api/v1/payments/**` route, and Payment checks the exact permission behind it, never a role
(see [frontend/payment.md](../01-overview/frontend/payment.md#base-paths-through-the-gateway)).

Admin-reachable commands are recorded in this service's `audit_log` and served on `GET /api/v1/admin/audit`
(`audit.read`); see [Admin Audit Trail](../03-architecture/audit-log.md).

`GET /api/v1/admin/settings` and `GET /api/v1/admin/feature-flags` (`system.manage`, admin panel S19) are this service's
slices of the System page: the provider (`Stripe` when `Stripe:Enabled`, otherwise `Simulator`), and the simulator's
configured values plus the webhook-signature bypass. Both are read-only and carry no key. The gateway serves the composed
pages on the same paths and does not route them here. The older `GET /api/v1/payments/simulation` (`payments.read`) stays beside them.

---

## Health and Telemetry

Payment service exposes:
- `/health/ready`
- `/health/live`
- `/prometheus`
- `/metrics`

And emits structured logs, traces, and metrics for payment diagnostics.

---

## Operational Notes

- Keep Stripe and JWT secrets environment-specific and non-placeholder.
- Treat webhook and idempotency behavior as critical regression areas.
- Validate payment state transitions with integration tests.

### Payments left on an old amount

This lists the Pending orders whose payment is for another amount. It only reads. The two services have separate
databases, so the comparison is made in the shell (bash):

```bash
join -t'|' \
  <(kubectl -n eshop exec ordering-postgres-0 -- psql -U postgres -d eshop_ordering -Atc \
    "select \"Id\", \"TotalPrice\" from \"Orders\" where \"Status\" = 'Pending'" | LC_ALL=C sort) \
  <(kubectl -n eshop exec payment-postgres-0 -- psql -U postgres -d eshop_payment -Atc \
    "select \"OrderId\", \"Amount\", \"Status\" from \"PaymentTransactions\" where \"Status\" in ('Pending', 'Processing', 'Success')" | LC_ALL=C sort) \
  | awk -F'|' '$2 != $3 { print "order " $1 ": total " $2 ", payment " $3 " (" $4 ")" }'
```

An order edited a moment ago can appear for a few seconds. What to do with one that stays:

- **`Pending` or `Processing`**: nothing is charged yet. Change an item's quantity and change it back. Each change sends
  the order's current total to Payment. Moving the order's messages from `payment_order_total_changed_error` back to
  `payment_order_total_changed` does the same, because older totals among them are ignored.
- **`Success`**: the customer paid the old amount and the order cannot become Paid. Refund the payment, or settle the
  difference with the customer.

---

## Related Documents

- [Frontend contracts: Payment](../01-overview/frontend/payment.md) — the authoritative endpoint reference
- [Ordering Service](ordering-service.md)
- [API Gateway](api-gateway.md)
- [Infrastructure - Message Broker](../06-infrastructure/message-broker.md)

---

**Version**: 2.2  
**Last Updated**: 2026-12-23

# API Gateway Runtime Guide

Detailed runtime guide for `src/ApiGateways/EShop.ApiGateway`.

---

## 1. Service Role

`EShop.ApiGateway` is the ingress service for backend APIs.

It combines:

- YARP reverse proxy
- JWT auth and route policy enforcement
- Rate limiting
- Simulation middleware behavior (configurable)
- Email-trigger pipeline for selected operational outcomes
- Health and telemetry endpoints

---

## 2. Main Composition Points

Primary runtime setup is in `Program.cs`:

1. Options binding from configuration sections
2. Serilog host setup
3. JWT auth + authorization policies
4. CORS and rate limiter
5. YARP route/cluster loading from `ReverseProxy`
6. OpenTelemetry + metrics
7. Email queue/dispatcher services
8. Health check registration

---

## 3. Request Pipeline Order (Current)

At a high level:

1. Global exception handler
2. Forwarded headers (when known proxies are configured)
3. Request logging
4. Correlation middleware
5. Email trigger middleware
6. CORS
7. Rate limiter
8. HTTPS redirection (if configured)
9. Authentication
10. Authorization
11. Proxy guard middlewares
12. Simulation middlewares
13. YARP reverse proxy mapping
14. Metrics + health endpoints

Pipeline order matters because email/simulation/logging behavior depends on where middleware executes.

---

## 4. Routing and Clusters

Routing is configured under `ReverseProxy` in gateway settings:

- Route definitions (`Routes`)
- Destination groups (`Clusters`)

Routes support:

- Path matching
- Method filtering
- Per-route authorization policy
- Service destination selection

Six clusters are declared: `identity-cluster`, `catalog-cluster`, `basket-cluster`,
`ordering-cluster`, `payment-cluster` and `notification-cluster`.

Two rules are easy to get wrong here:

- There is **no `FallbackPolicy`**, so a route with no `AuthorizationPolicy` is anonymous and
  nothing fails at startup. `Routes/GatewayRouteAuthorizationTests` pins every `/api/` route and
  its policy so a new one cannot ship without a decision.
- Every route must also sit behind one of the `*ProxyGuardMiddleware` path-prefix arrays
  (identity, catalog, ordering, basket, notification). A route outside them works perfectly while
  losing its request-body cap and the 502→503 rewrite; `Routes/ProxyGuardCoverageTests` is what
  catches that. `/api/v1/payments` is recorded there as a known pre-existing hole.
- Comments inside `Routes` only work under a route's `Metadata`: every other key is parsed as a
  route id and fails startup.

---

## 5. Simulation Layer

Simulation behavior is controlled by `Simulation` config:

- Global enable flag
- Per-route profiles
- Delay range
- Error rate
- Forced failure mode
- Optional header override support

This is useful for resilience testing and operational drills without changing downstream services.

---

## 6. Email Trigger Pipeline

Gateway can enqueue notification events based on response outcomes: downstream failures (5xx), rate limiting (429),
simulated failures, and successful **writes** under `Gateway:CriticalSuccessPathPrefixes` (reads never qualify).

Runtime components:

- Queue abstraction
- Background dispatcher
- Template engine
- SMTP sender

Notices go only to the operators in `Gateway:OperationsEmailRecipients`, never to the user whose request caused them.
With the list empty (the tracked default) nothing is queued. This allows asynchronous operational notifications
without blocking request flow.

Before a notice is queued, `GatewayNoticeThrottle` lets through at most one per event type and route every
`Gateway:EmailNotificationWindowSeconds` (default 900) and at most `Gateway:MaxEmailNotificationsPerDay` (default 50)
per UTC day; the next notice sent reports how many were held back. See "Operational Notices" in
[api-gateway.md](api-gateway.md) for why.

---

## 7. Security Requirements

Minimum required security configuration:

- `JwtSettings:SecretKey` (>= 32 chars)
- `JwtSettings:Issuer`
- `JwtSettings:Audience`

`JwtSettings:PublicKeys`, the list of public keys for ES256 tokens, may be empty. An entry that is not a public key stops
the start. See [Security Architecture](../03-architecture/security-architecture.md#signing-the-shared-secret-and-the-key-pair).

Use local override files for local-only secrets/config and keep non-local values secure.

---

## 8. Rate Limiting

Current runtime supports:

- Global fixed-window limits, partitioned per client address
- A named `simulation` limiter policy, declared in configuration but **attached to no route** —
  there are zero `RequireRateLimiting`/`EnableRateLimiting` calls in the gateway today, so it
  throttles nothing

Per-endpoint limits (Identity's `auth`/`login`, Catalog's `search`/`bulk`) are enforced in the
services themselves, not at the gateway — see
[frontend/conventions.md](../01-overview/frontend/conventions.md#7-rate-limits).

Expected behavior on rejection: `429 Too Many Requests` with gateway-side observability signals.
The gateway's own 429 is the same as every service's: problem+json with `errorCode`
`Request.RateLimited` and a `Retry-After` header in whole seconds.

---

## 9. Health and Telemetry

Health endpoints:

- `/health`
- `/health/ready`
- `/health/live`

Metrics endpoints:

- `/prometheus`
- `/metrics`

Telemetry stack:

- Serilog (logs)
- OpenTelemetry (traces + metrics)
- Prometheus scraping support

---

## 10. Troubleshooting Checklist

1. Validate gateway health endpoint status.
2. Confirm JWT settings are loaded and non-placeholder.
3. Verify route and cluster definitions map to reachable destinations.
4. Check rate-limiter settings for unexpected throttling.
5. Inspect logs with correlation IDs.
6. Use traces to follow end-to-end route behavior.

---

## Related Documents

- [Frontend contracts: conventions](../01-overview/frontend/conventions.md) — the authoritative
  reference for routing, rate limits, errors and auth as observed live
- [API Gateway Overview](api-gateway.md)
- [Infrastructure - Observability](../06-infrastructure/observability.md)
- [Infrastructure - Resilience](../06-infrastructure/resilience.md)

---

**Version**: 2.2  
**Last Updated**: 2026-09-26

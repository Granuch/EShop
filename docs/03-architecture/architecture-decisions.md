# Architecture Decision Records (ADRs)

This document captures key architecture decisions for the current EShop backend platform.

**Format**: MADR-style markdown records.

---

## ADR Template

```markdown
# ADR-XXX: [Title]

**Status**: [Proposed | Accepted | Deprecated | Superseded]  
**Date**: YYYY-MM-DD  
**Deciders**: [Names or Roles]  

## Context

[Problem statement and constraints]

## Decision

[Chosen approach]

## Consequences

**Positive:**
- ...

**Negative:**
- ...

**Risks:**
- ...

## Alternatives Considered

### Alternative 1
Pros: ...  
Cons: ...

### Alternative 2
Pros: ...  
Cons: ...
```

---

## ADR-001: Use Domain-Oriented Microservices with API Gateway

**Status**: Accepted  
**Date**: 2026-04-14  
**Deciders**: Core maintainers

### Context

The platform is organized around independent business domains and must support isolated development, deployment, and fault boundaries.

### Decision

Use domain-oriented microservices:
- Identity
- Catalog
- Basket
- Ordering
- Payment
- Notification
- API Gateway (single entrypoint)

### Consequences

**Positive:**
- Independent service lifecycle management.
- Clear ownership boundaries by domain.
- Better fault isolation and selective scaling.

**Negative:**
- Increased distributed-system complexity.
- More operational surface area.

**Risks:**
- Contract drift across services.
- Higher integration-test burden.

### Alternatives Considered

#### Modular Monolith
Pros: simpler deployment and debugging.  
Cons: weaker service isolation and scaling flexibility.

#### Classic Monolith
Pros: low initial complexity.  
Cons: high coupling and slower independent evolution.

---

## ADR-002: Use Layered Service Architecture with Shared Building Blocks

**Status**: Accepted  
**Date**: 2026-04-14

### Context

Services require consistent internal structure and reusable cross-cutting behavior.

### Decision

Adopt layered service architecture with shared `BuildingBlocks` projects:
- Domain
- Application
- Infrastructure
- API

### Consequences

**Positive:**
- Consistent implementation model across services.
- Reuse of common behaviors (validation, messaging, telemetry helpers).
- Clear separation of concerns.

**Negative:**
- Additional boilerplate.
- Requires discipline to avoid layer leaks.

**Risks:**
- Over-abstraction in simple features.

### Alternatives Considered

#### Per-service ad-hoc structure
Pros: fast short-term coding.  
Cons: uneven quality and higher long-term maintenance cost.

---

## ADR-003: Use PostgreSQL per Service + Redis for Basket/Caching

**Status**: Accepted  
**Date**: 2026-04-14

### Context

The system needs transactional persistence with strict domain ownership boundaries and low-latency basket/cache support.

### Decision

- PostgreSQL is primary persistence for identity, catalog, ordering, payment, and notification contexts.
- Redis is used for basket storage and cache-oriented scenarios.
- Data ownership follows service boundaries.

### Consequences

**Positive:**
- Strong domain ownership and fewer direct cross-service data dependencies.
- Proven relational support for transactional workloads.
- Fast basket and cache operations.

**Negative:**
- Data duplication between contexts when required for autonomy.
- Cross-service consistency is eventual, not immediate.

**Risks:**
- Stale replicated data if integration events are delayed.

### Alternatives Considered

#### Shared database across services
Pros: easy joins and single source in one place.  
Cons: strong coupling and broken service autonomy.

#### NoSQL-first approach for all domains
Pros: horizontal write scaling in some scenarios.  
Cons: weaker fit for transactional relational workflows.

---

## ADR-004: Use RabbitMQ + MassTransit for Asynchronous Integration

**Status**: Accepted  
**Date**: 2026-04-14

### Context

Cross-service workflows require reliable asynchronous communication and resilience features.

### Decision

Use RabbitMQ transport with MassTransit abstraction and standardized endpoint configuration.

### Consequences

**Positive:**
- Decoupled event-driven workflows.
- Built-in retry/circuit-breaker options and endpoint conventions.
- Better resilience under partial failures.

**Negative:**
- More complex debugging than direct HTTP-only integration.
- Eventual consistency management required.

**Risks:**
- Duplicate message processing without idempotent handling.

### Alternatives Considered

#### HTTP-only service orchestration
Pros: simple request tracing per call.  
Cons: tight runtime coupling and cascading-failure risk.

#### Kafka-first stack
Pros: high-throughput event streaming.  
Cons: unnecessary complexity for current solution scope.

---

## ADR-005: Use JWT-Based Auth at Gateway and Services

**Status**: Accepted  
**Date**: 2026-04-14

### Context

The platform requires stateless authentication and route-level authorization controls.

### Decision

Use JWT authentication with issuer/audience validation and policy authorization. Gateway enforces access policies on routed endpoints. The policies first asked for the `Admin` role; since [ADR-008](#adr-008-layer-a-fine-grained-permission-model-under-role-based-authorization) they ask for permissions.

The gateway and every service validate tokens with one shared method, `AddEShopJwtAuthentication`, which also pins the signing algorithms (added 2026-12-23; before that each component had its own copy of the setup). See [JWT-Based Authentication](security-architecture.md#jwt-based-authentication). How tokens are signed is [ADR-009](#adr-009-sign-access-tokens-with-a-key-pair).

### Consequences

**Positive:**
- Stateless auth model across services.
- Centralized policy enforcement at gateway.
- Standardized token validation behavior.

**Negative:**
- Token revocation strategy must be explicit.
- Strict secret management is mandatory.

**Risks:**
- Misconfigured keys or token settings can impact all downstream APIs.

### Alternatives Considered

#### Stateful session-based auth
Pros: straightforward token revocation.  
Cons: less suitable for distributed stateless API topology.

---

## ADR-006: Use OpenTelemetry-Centric Observability Stack

**Status**: Accepted  
**Date**: 2026-04-14

### Context

Distributed services require unified diagnostics for logs, metrics, and traces.

### Decision

Use:
- Serilog + Seq for structured logs
- Prometheus + Grafana for metrics
- OpenTelemetry + Collector + Jaeger for traces

### Consequences

**Positive:**
- End-to-end visibility for request and message flows.
- Consistent telemetry instrumentation model.
- Faster incident diagnosis.

**Negative:**
- Additional runtime components to manage.

**Risks:**
- Misconfigured sampling or retention may hide issues.

### Alternatives Considered

#### Logs-only approach
Pros: low setup complexity.  
Cons: insufficient insight for distributed tracing and latency analysis.

---

## ADR-007: Keep Convenient Local Secrets, Harden Non-Local Environments

**Status**: Accepted  
**Date**: 2026-04-14

### Context

Contributors need fast local onboarding while preserving production security posture.

### Decision

- Allow convenient password-based local values in `.env` and local config files.
- Enforce placeholder detection and strict validation in non-development environments.
- Never commit real production secrets.

### Consequences

**Positive:**
- Fast local setup.
- Explicit guardrails for higher environments.

**Negative:**
- Requires careful environment separation.

**Risks:**
- Accidental reuse of local defaults outside local scope.

### Alternatives Considered

#### Strict secret manager requirement for all environments
Pros: maximal security baseline.  
Cons: slower onboarding and higher barrier for contributors.

---

## ADR-008: Layer a Fine-Grained Permission Model Under Role-Based Authorization

**Status**: Accepted  
**Date**: 2026-09-26; amended 2026-12-23 (every role but `Admin` keeps its permissions in the database, and no access
decision is made by role any more)  
**Deciders**: Core maintainers

### Context

ADR-005 established JWT authentication with role-based route policies (`Authenticated`, `Admin`)
enforced at the gateway and re-checked in each service. The admin panel work (Identity's admin
users API onward) needed access control finer than "is this caller an Admin" — for example, an
operator who can read payment data but not settle or refund it, or a support role that can read
user accounts but not modify roles — without breaking every already-issued token or requiring a
new claim type per capability.

### Decision

Introduce a named permission model, `EShopPermissions` (`BuildingBlocks.Infrastructure/Authorization/`):
15 permissions (`users.read`, `users.manage`, `payments.write`, `system.manage`, `audit.read`, …),
where the permission string **is** the ASP.NET Core policy name, so there is no second table that
can drift out of sync with the code. `RolePermissionBundles` maps the existing `Admin` role to all
15 permissions. A caller is authorized for a permission if they present either an explicit
`permission` claim **or** the `Admin` role claim — so every existing
role-based token keeps working unmodified. Since 2026-12-23 the permissions of every other role are
rows in Identity's `role_claims` table, and Identity writes them into the access token as `permission`
claims; `Admin` stays in code and cannot be edited. An administrator changes a role's set in the
admin panel, through `PUT /api/v1/roles/{id}/permissions`. `AddEShopPermissions()` is called in all seven
components (the gateway and all six services). The service layer is where a permission is
actually checked. The gateway's admin routes use one coarse policy, `AdminArea` ("holds at least
one permission", by claim or by the `Admin` role), rather than a role: until 2026-09-27 they required the
`Admin` role, which would have turned away an operator whose role carries only some permissions
even where the service admits them (frontend-contracts F-08).

### Consequences

**Positive:**
- New admin capabilities can be scoped more precisely than an all-or-nothing `Admin` role, without
  reissuing tokens or touching the gateway's route table.
- The permission string doubling as the policy name removes an entire class of "the permission
  name in code doesn't match the string in the docs/database" drift.
- Role checks cannot come back unnoticed. The ones that predated this decision were moved to permissions by
  2026-12-23, and a unit test over the source (`RoleCheckGuardTests`) fails on a new one. See
  [Security Architecture — Permission Model](security-architecture.md#permission-model).
- Existing role-based tokens and the `Admin` role continue to work with no migration.
- A role can be given other permissions without a deploy, and no service has to ask Identity about it:
  the claim it already accepted carries the answer.

**Negative:**
- Two authorization layers (gateway `AdminArea` gate, service permission check) apply to every
  admin endpoint. A new admin endpoint on a path the gateway proxies under a storefront route needs
  its own `AdminArea` route; each service's integration suite checks that against the gateway's
  shipped route table (`EveryAdminEndpoint_IsBehindTheGatewaysAdminGate`), so a missing one fails
  the build.
- An operator's token grows with the permissions of their roles, by about 350 characters if a role holds
  all 15. An administrator's and a customer's do not: neither needs a `permission` claim.
- What a role grants is no longer visible in the code, except for `Admin`. A client learns what it may do
  from the `permissions` list on the login response and on `GET /api/v1/account/profile` (added
  2026-09-27, frontend-contracts F-07), which come from the same lookup as the token's claims.

**Risks:**
- The gateway's gate is deliberately coarse: an operator holding any permission reaches every
  admin service, and only the service's exact check stands between that operator and an endpoint
  they lack the permission for. Ordering's and Payment's admin surfaces and Catalog's
  `GET /categories/{id}/stats` had no gateway gate at all until 2026-09-27 (frontend-contracts
  F-44, F-45). See [Security Architecture — Permission Model](security-architecture.md#permission-model).
- A role deletion or role-membership change is not retroactive on an already-issued access token: a
  caller can act on permissions they were just stripped of until the token expires. The window
  was an hour, and has been 15 minutes since 2026-12-23. They cannot use it to get the role back,
  because Identity reads the caller's rights from the database before it changes an account or a role.

### Alternatives Considered

#### Replace roles with permissions entirely
Pros: one authorization model instead of two overlapping ones.  
Cons: a breaking change for every already-issued token and every client reading `user.roles`; no
incremental adoption path for the admin panel's staged rollout.

#### Per-endpoint ad-hoc policy names, no central permission catalogue
Pros: no upfront design, fastest to add a single endpoint.  
Cons: the exact failure mode `EShopPermissions` was built to avoid — policy-name drift between
services, and no single place to see what `Admin` actually grants.

#### Keep every role's permissions in code
Pros: one table that every component already has, checked by tests; short tokens.  
Cons: a new role, or one more permission for an existing one, is a change in the code and a deploy of all
seven components. This is how it worked until 2026-12-23.

#### Services ask Identity what a role grants
Pros: a change takes effect at once.  
Cons: every service would depend on Identity, or on a shared cache, for each admin request. The token
already carries the answer and lives 15 minutes.

---

## ADR-009: Sign Access Tokens with a Key Pair

**Status**: Accepted; production signs with the key pair, and the shared secret is still accepted until it is removed  
**Date**: 2026-12-23  
**Deciders**: Core maintainers

### Context

Access tokens are signed with HS256, whose one key both creates and checks them. The gateway and all six
services check tokens themselves (ADR-005), so all seven hold that key, and whoever reads it from any one of
them can make a valid `Admin` token.

### Decision

- Sign with ES256 (ECDSA on P-256). Identity alone holds the private key; every component holds the public one.
- Give the public key to the components as a setting, a list, so that two keys can be valid while one replaces
  the other. A token names its key in the `kid` header, by the key's RFC 7638 thumbprint.
- Move without an interruption: every component accepts both kinds of token, and Identity's
  `JwtSettings:SigningAlgorithm`, which starts at `HS256`, says which kind it issues. The shared secret and its
  check are removed after the switch.

The settings and the format of the keys are in
[Security Architecture](security-architecture.md#signing-the-shared-secret-and-the-key-pair); the order of the releases is
in [Signing access tokens with a key pair](../02-getting-started/jwt-key-pair.md). Removing the secret is a code change
that is still to be written.

### Consequences

**Positive:**
- A leak from the gateway or from any service but Identity no longer gives away the right to issue tokens, once
  the shared secret is gone.
- Going back is the same one setting, and refresh tokens are not affected either way, so nobody has to sign in again.
- A token cannot choose how it is checked: each algorithm is tied to its own kind of key.

**Negative:**
- Until the shared secret is removed the protection is not there, only the preparation for it.
- Replacing a key takes a deploy of all seven components.

**Risks:**
- Identity cannot tell whether the other components have its public key. Changing the algorithm before they do
  means 401 for every signed-in user on the component that lacks it.

### Alternatives Considered

#### A JWKS endpoint on Identity
Pros: the services pick up a new key by themselves.  
Cons: a service that starts while Identity is down refuses signed-in requests until it has the key, and there is a
public endpoint, a cache and a stub in every test suite to maintain. Fits many services or outside clients; it can be
added later without changing the tokens.

#### RS256
Pros: the most widely supported asymmetric algorithm.  
Cons: a signature four times as long (256 bytes against 64) in every request, and larger keys. Every consumer of these
tokens is in this repository and supports ES256.

#### Keep HS256
Pros: nothing to do.  
Cons: seven places from which the right to issue tokens can leak.

---

## References

- [Microservices.io patterns](https://microservices.io/)
- [C4 Model](https://c4model.com/)
- [MassTransit](https://masstransit.io/)
- [OpenTelemetry](https://opentelemetry.io/)

---

**Version**: 2.3  
**Last Updated**: 2026-12-23

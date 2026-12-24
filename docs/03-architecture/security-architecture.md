# Security Architecture

This document describes the current security architecture for the EShop backend platform.

---

## Security Principles

### 1) Defense in Depth

Security controls are applied across multiple layers:

1. **Environment and network layer**
   - Container/network isolation in local runtime
   - Controlled port exposure through compose settings

2. **Gateway layer**
   - JWT authentication and route authorization policies
   - Rate limiting controls
   - Request pipeline guards and middleware checks

3. **Service layer**
   - JWT validation in every service, by the same rules as at the gateway
   - The exact permission, or ownership, checked on every protected endpoint
   - Input validation and business-rule enforcement

4. **Data and secrets layer**
   - Service-owned databases
   - Environment-based secret/config strategy

---

## Authentication and Authorization

### JWT-Based Authentication

The gateway and every service validate access tokens themselves, in memory, on every request. Nobody
asks Identity. All seven do it through one shared method, `AddEShopJwtAuthentication`
(`BuildingBlocks/…/Authentication/EShopJwtAuthentication.cs`), so the rules cannot differ between them:

- The token must be signed in one of two ways: **HS256** with the secret all components share, or **ES256**
  with a private key whose public half is in `JwtSettings:PublicKeys`. The algorithm in the token's header
  picks the kind of key, so a token signed with a public key passed off as a secret is refused, and so is
  any other algorithm, such as HS384, even if the key is right.
- An ES256 token names its key in the `kid` header, and only that key is tried. The id is the key's RFC 7638
  thumbprint; nobody configures it. Without a public key a component accepts HS256 only.
- Issuer and audience must match `JwtSettings:Issuer` and `JwtSettings:Audience`.
- Lifetime is checked with **zero clock skew**.
- The keys are checked first. A missing secret or one under 32 characters stops the host in every
  environment, a placeholder everywhere outside Development and Testing (`JwtSecretGuard`). An entry of the
  list that is not a public P-256 key stops it in every environment, a private key above all.

Anything else gets 401. `AccessTokenValidationContract` (`tests/Shared/`) sends a good token and each kind
of bad one to every component, and `JwtAuthenticationSourceTests` fails when a component sets up token
validation of its own.

#### Signing: the shared secret and the key pair

HS256 uses one shared key, so whatever can check a token can also create one. Every component holds that
key, and a leak from any of them is a leak of the right to issue tokens. With ES256 only Identity can create
tokens; the others hold a public key, which can only check them. **The risk is gone only when the secret is:**
as long as a component accepts HS256, a token signed with a leaked secret still works. Removing it is a code change that
is **still to be written** ([what it covers](../02-getting-started/jwt-key-pair.md#release-3-remove-the-shared-secret)). See
[ADR-009](architecture-decisions.md#adr-009-sign-access-tokens-with-a-key-pair).

| Setting | Where | Value |
|---------|-------|-------|
| `JwtSettings:SecretKey` | Every component | The HS256 secret, at least 32 characters |
| `JwtSettings:PublicKeys` | Every component | A list (`JwtSettings__PublicKeys__0`, `__1`, …). Empty entries are skipped |
| `JwtSettings:SigningAlgorithm` | Identity | `HS256` (the default) or `ES256`: what new tokens are signed with |
| `JwtSettings:PrivateKey` | **Identity only** | A secret. Needed for `ES256`; may be set earlier, and is then only checked |

A key is a PEM block, as `openssl` prints it, or the base64 text inside the block on one line. The private
key is PKCS#8 (`BEGIN PRIVATE KEY`), not encrypted:

```bash
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out jwt-private.pem
openssl pkey -in jwt-private.pem -pubout -out jwt-public.pem
```

Identity does not start with `ES256` when the private key is missing, or when its public half is not in
Identity's own list: every token it issued would be refused. It cannot see the lists of the others, so the
public key has to reach **every** component before the algorithm changes. Refresh tokens are random strings
and not JWTs, so changing the algorithm, in either direction, signs nobody out.

To replace a key, add the new public key to every list, give Identity the new private key, and remove the old
public key once the last token signed with it has expired (`AccessTokenExpirationMinutes`).

The steps for production and Compose, with the checks between them, are in
[Signing access tokens with a key pair](../02-getting-started/jwt-key-pair.md). What the code cannot see, that every
component of a deployment has the same public keys and only Identity the private one, CI checks on the rendered
Compose files and manifests (`.github/scripts/check_jwt_keys.py`).

Typical flow:
1. Client authenticates via identity endpoints.
2. Token is issued.
3. Client calls gateway with bearer token.
4. Gateway applies policy and routes to downstream service.
5. Downstream service processes request under authenticated context.

### Authorization Policies

The gateway enforces route-level authorization policies (`Authenticated` and `AdminArea`), reducing unauthorized access surface before requests reach downstream services.

### Permission Model

See [ADR-008](architecture-decisions.md#adr-008-layer-a-fine-grained-permission-model-under-role-based-authorization)
for the decision record (context, alternatives considered, and the risks accepted on adoption).

Every admin endpoint is authorized by a fine-grained permission layer,
`EShopPermissions` (`BuildingBlocks/…/Authorization/`): 15 named permissions
(`users.read`, `users.manage`, `payments.write`, `system.manage`, `audit.read`, …), where the
permission string **is** the policy name. A caller holds a permission by an `Admin` role claim, which
carries all 15, or by a `permission` claim, which Identity writes into the token for every other role.
`AddEShopPermissions()` is called in all seven components (gateway + six services).

**What a role may do** comes from one of two places:

| Role | Its permissions | Can they change |
|---|---|---|
| `Admin` | All 15, in code (`RolePermissionBundles`), so every component knows them | No |
| `User` | None. Every customer has this role, so anything stored for it is ignored | No |
| Any other | One row per permission in Identity's `role_claims` table | Yes, without a deploy |

Identity reads the table each time it issues a token (`RolePermissionResolver`) and adds the permissions
the role names do not already say. The other components never ask Identity and never look a role up. An
administrator's token and a customer's carry no `permission` claim. A stored value that is not in
`EShopPermissions` is ignored.

An administrator changes a role's set on the role's page in the admin panel, which calls
`PUT /api/v1/roles/{id}/permissions`, or gives a new role one when creating it
([the contract](../01-overview/frontend/identity.md#put-apiv1rolesidpermissions)). The change is in each member's next
token. An edit names the version of the role it is based on, so of two people who edit the same role the second gets a
409, and their sets never mix.

**Do not add a second role to `RolePermissionBundles`.** A caller's rights are what the code and the token
grant together, so a permission taken away from that role in the database would keep working.

**Operator roles.** Identity creates three at startup when they do not exist, with a starting set
(`OperatorRoleDefaults`): `CatalogManager`, `OrderManager` and `Support`
([their permissions](../01-overview/frontend/conventions.md#the-roles-that-exist-from-the-start)). After that the table
decides: a later start changes nothing in them, and they cannot be deleted. A role of the same name that was there
before is left as it is, without permissions, so its members gain nothing by the name.

Code that decides about a caller outside a policy asks `user.HasPermission(EShopPermissions.X)`. The
policies answer through the same method, so the two cannot disagree. An anonymous caller holds
nothing, and neither does a role name other than `Admin`; permissions carried in the token count
whatever the role is called.

Holding a write permission does not grant the matching read one. `EShopPermissions.RequiredRead`
names the read each acting permission needs, and `EShopPermissions.MissingReads(...)` reports what a
set of permissions lacks. Identity refuses to save a role that lacks one, and tests apply it to the `Admin` bundle and to
the starting sets.

Two layers apply independently and both must pass:
- **Gateway layer**: every admin route requires `AdminArea` at the route level
  (`AuthorizationPolicy: AdminArea` in the YARP route table): the caller must hold **at least one**
  permission, by a `permission` claim or the `Admin` role. This is a coarse gate — the gateway does not
  know which permission an endpoint needs and leaves that to the service. Admin paths under a
  storefront prefix (Ordering's list, stats, notes, history, ship and deliver; Payment's list,
  settle, offline, stats, export, simulation, webhook replay, events and refund; Catalog's
  `/products/deleted`, `/products/export` and `/categories/{id}/stats`) have their own routes that
  take precedence over the storefront route by `Order`. There is no gateway `Admin` role policy any
  more (frontend-contracts F-08, F-44, F-45, fixed 2026-09-27).
- **Service layer**: the service asks for a specific permission, never for a role (Identity's
  admin-users endpoints: `users.read`/`users.manage`/`roles.manage`; its `/roles`: `users.read` to
  look, with `roles.manage` on top to change a role or its members; Payment's administration:
  `payments.read`/`payments.write`, with refunds alone on `payments.refund`; Notification's: `notifications.read`/`notifications.manage`;
  Catalog's product and category administration: `catalog.read`/`catalog.write`;
  Ordering's list, stats, notes, history, ship and deliver: `orders.read`/`orders.write`;
  Catalog's/Ordering's system endpoints: `system.manage`; every service's own audit endpoint:
  `audit.read`; Basket's carts: `baskets.read`, its outbox dead letters: `system.manage`).
  On a customer's basket, orders and payments the rule is
  owner-or-permission: the owner always passes, anyone else needs `baskets.read`, `orders.read` or
  `payments.read` to read, `orders.write` to change an order and `payments.write` to start its
  payment. Someone else's payment is answered 404, like one that does not exist. **A basket is
  changed and checked out by its owner alone**: there is no basket write permission, and an
  administrator is refused as well.
  Catalog's visibility of drafts and deactivated categories asks for `catalog.read`.

**No role checks.** Since 2026-12-23 no access decision in `src` is made by role. `RoleCheckGuardTests`
(`tests/BuildingBlocks/EShop.BuildingBlocks.UnitTests/Authorization/`) reads all of `src` and fails
when one appears. `RoleCheckBaseline` beside it has two lists: `Remaining`, the old checks, now empty,
and `Permitted`, the few places that name a role without deciding access by it, such as the bundle
table, the names of the built-in roles (`BuiltInRoles`) and the seed data.

**No self-promotion.** A policy sees that the caller has `users.manage` or
`roles.manage`, not whom the request is about, and either permission would otherwise be a way to become an
administrator: create one, join the role, add permissions to a role they are in, or take over an account by changing its
email, resetting its password or turning off its second factor. Identity's commands therefore ask `IAccountChangeGuard`:
- **Nobody gives out more than they hold**, in `/admin/users`, `/admin/users/{id}/roles` or `/roles`.
- **Nobody changes an account that holds more than they do.** This covers every write that names a user, not only
  the ones that lead to a takeover.
- **Nobody edits a role beyond their own rights**: they need everything it has now and everything it would have after.
  Its description and its deletion need the first half, a new role the second.
- **An administrator who can sign in always remains.**

The guard compares permissions, found through `IRolePermissionResolver`, and never role names, so it
covers any role that carries permissions. It reads the caller's rights from the database, because their
token can be up to 15 minutes old. These commands take one PostgreSQL advisory lock for the length of
their transaction, so two administrators removed at the same moment cannot both pass the check, and a role does not
change between the check and the save.
Refusals are ordinary results with an `errorCode`, and the audit trail records them. The contract is in
[frontend/identity.md](../01-overview/frontend/identity.md#who-may-change-whom).

**Known gaps, not yet fixed (docs-only findings, tracked for a decision):**
- **A new admin endpoint under a storefront prefix needs its own gateway route.** The storefront
  catch-alls (`/api/v1/orders/**`, `/api/v1/payments/**`, the anonymous Catalog reads) still admit
  any signed-in (or any) caller. Each service's integration suite reads the gateway's shipped route
  table and fails if one of its admin endpoints lands on a route without `AdminArea`
  (`EveryAdminEndpoint_IsBehindTheGatewaysAdminGate`), so the gap cannot reopen silently.
- **What the client is told can be newer than the token it holds.** The login response's
  `user.permissions` and `GET /api/v1/account/profile`'s `permissions` come from the same resolver as the
  token's claims, so all three agree when they are issued. The profile then follows a role change at
  once, and the token does not.
- **A role change and a role deletion are not retroactive on an already-issued token.** It keeps the
  old roles and permissions until it expires, 15 minutes at most. Identity's own rules about accounts and roles do not
  rely on it (see "No self-promotion" above).
- **The admin panel only mirrors these checks.** It shows a section, a form or the link to itself by the
  `permissions` list of the profile, never by a role name, and every page and server action checks again
  (`ui/lib/admin/auth.ts`). The decision is the service's.

See [`docs/01-overview/frontend/conventions.md`](../01-overview/frontend/conventions.md#5-permissions-and-admin-access)
for the full table of admin screens and the permission each needs.

---

## Internal Service Security

For sensitive internal interactions, services support API-key style internal authorization configuration via dedicated headers and settings.

This helps restrict internal-only endpoints and service-to-service sensitive operations.

---

## Input Validation and Request Safety

### Validation Pipeline

Validation is handled centrally through application pipeline behavior (FluentValidation + MediatR behavior).

### Data Access Safety

EF Core-based access reduces risk of unsafe query construction when used through normal query APIs.

### API Boundary Controls

Gateway and service middlewares enforce:
- request-size and policy checks
- structured error handling
- correlation and audit-friendly telemetry

---

## Rate Limiting and Abuse Protection

Rate limiting is applied **twice**: once at the gateway (a global partitioned limiter, keyed on
the client's forwarded IP address) and again inside each service (its own global limiter, plus
named policies on specific hot paths). Both layers are per-client-IP partitioned in every
deployment that sets `ForwardedHeaders:KnownNetworks`/`KnownProxies` correctly (compose and k8s
do); without that configuration a limiter degrades to one shared bucket for every caller behind
the gateway.

Representative limits (see
[`frontend/conventions.md#7-rate-limits`](../01-overview/frontend/conventions.md#7-rate-limits)
for the current, code-verified numbers):
- Global default: 100 requests / 60 s per client IP, enforced at the gateway and independently in
  each service.
- Identity: `auth` (register/refresh/revoke/confirm) 10/min; `login` (login/forgot/reset/resend-confirmation) 5/min —
  plus a separate per-account login-throttle mechanism (`LoginAttemptTracker`) that is not a rate
  limiter and is not reset by it.
- Catalog: `search` (product list/newest) 30/min; `bulk` (bulk actions, import, export) 10/min.

Every component answers a rejected request the same way, through the shared
`EShopRateLimiting.UseEShopRejectionResponse()`: a problem+json 429 with `errorCode`
`Request.RateLimited` and a `Retry-After` header in whole seconds.

This applies at ingress level before downstream service execution, and again inside each service
as a second line of defense against a caller that reaches it directly.

---

## Secret and Configuration Strategy

### Local Development

- Convenient local password-based values in `.env` and local config are allowed.
- This supports fast onboarding and local reproducibility.

### Non-Local Environments

- Placeholder values must be replaced.
- Startup validation and configuration checks are used to fail fast on unsafe settings.
- Real secrets must not be committed to source control.

---

## Transport and Runtime Hardening

Current runtime includes environment-aware HTTPS redirection behavior and forwarded-header handling for reverse-proxy scenarios.

Additional hardening expectations for higher environments:
- TLS termination with trusted certificates
- restricted ingress
- secret store integration
- image and dependency vulnerability scanning

---

## Observability and Security Monitoring

Security-relevant diagnostics are supported through:
- Structured logs (Serilog + Seq)
- Request correlation IDs
- Health/readiness probes
- Metrics and traces (Prometheus + OpenTelemetry + Jaeger)

This enables detection and investigation of auth failures, policy rejections, and runtime anomalies.

### Diagnostic endpoint exposure

All three health endpoints (`/health`, `/health/ready`, `/health/live`) are anonymous in every
component, because a probe cannot present a credential. To keep that safe, their response bodies
carry **only the overall status, the total duration, and a name/status pair per check** — no
check description, no data dictionary, and no exception message. The shared
`EShopHealthResponseWriter` enforces this, and the checks themselves also refrain from attaching
exceptions to their results; the failure detail is written to the server log instead. This
replaced `UIResponseWriter.WriteHealthCheckUIResponse`, which serialised all of it and therefore
returned database hostnames, usernames and raw connection errors to any caller, precisely when a
service was failing.

The Prometheus scrape endpoints (`/prometheus`, `/metrics`) are likewise anonymous but are
restricted by network. With nothing configured they answer only loopback and private ranges
(RFC 1918 and IPv6 unique-local), which covers the compose bridge network, a Kubernetes pod CIDR
and localhost — every scrape path this platform actually uses. `Metrics:AllowedNetworks` (a list
of CIDRs) replaces that default when a deployment needs something narrower or wider. A rejected
request receives 404 rather than 403, so the response does not confirm the endpoint exists. The
`Testing` environment is exempt in full, because `TestServer` has no socket and therefore no
remote address to evaluate.

### Accepted risk: OpenAPI in production

All seven components (the gateway and all six services) serve their OpenAPI document and Scalar
UI in **every environment except Production**, through one shared rule, `EShopApiDocs.IsExposedIn`
(`BuildingBlocks`). This was unified from an earlier, inconsistent state where three services
exposed the schema in Production too and three gated it on `IsDevelopment()` only — that split no
longer exists; every component now agrees.

Exposing the full schema outside Production (including in a shared Sandbox/staging environment)
is a **known and deliberate choice, not an oversight**: it is recorded here so it is a stated
decision rather than something rediscovered during a review. Revisit it before any deployment that
is reachable from outside a trusted network — a published schema is reconnaissance material.

---

## Threat Focus Areas

Primary threat categories considered:
- Unauthorized API access
- Credential or secret leakage
- Abuse traffic and brute-force patterns
- Misconfiguration in non-development environments
- Cross-service trust boundary misuse

Mitigation is distributed across gateway policy, service validation, configuration checks, and monitoring.

---

## Security Checklist (Operational)

- JWT secret is strong and non-placeholder.
- The JWT private key, if there is one, is in Identity's settings and nowhere else.
- Issuer/audience settings are correct.
- Internal API key settings are set for non-local deployments.
- Exposed ports are intentional.
- Health endpoints are monitored.
- Logs/metrics/traces are available for incident analysis.

---

## Related Documents

- [Architecture Decisions](architecture-decisions.md)
- [Data Flow](data-flow.md)
- [Infrastructure Security and Resilience](../06-infrastructure/)
- [Frontend API Contracts — Conventions](../01-overview/frontend/conventions.md)

---

**Version**: 2.2  
**Last Updated**: 2026-12-23

# Identity Service

Authentication and authorization service for backend APIs.

---

## Overview

Identity Service provides:
- User registration and login flows
- JWT token generation and validation support
- Refresh-token lifecycle support
- Account and role management endpoints
- Internal service authorization support for selected internal calls
- Security-focused startup validation for non-local environments
- Health and telemetry integration

---

## Technology

| Component | Technology | Purpose |
|-----------|------------|---------|
| Runtime | ASP.NET Core (.NET 10) | API host |
| Identity framework | ASP.NET Core Identity | User/role management |
| Database | PostgreSQL | Identity persistence |
| Cache/protection | Redis | Distributed cache and protection paths |
| Messaging | RabbitMQ + MassTransit | Event integration |
| Validation | FluentValidation + MediatR pipeline | Request validation |
| Observability | Serilog + OpenTelemetry + Prometheus | Logs, traces, metrics |

---

## Project Structure

Identity service follows layered architecture:

- `EShop.Identity.API`
- `EShop.Identity.Application`
- `EShop.Identity.Domain`
- `EShop.Identity.Infrastructure`

---

## Runtime Characteristics

### Seed Data

On startup, after migrations, Identity seeds baseline data via `SeedData`
(`EShop.Identity.Infrastructure/Data/SeedData.cs`):

- **Roles** are seeded in every non-Testing environment via `SeedRolesAsync`: `Admin`, `User`, and the operator roles
  `CatalogManager`, `OrderManager` and `Support` with their starting permissions (`OperatorRoleDefaults`).
- **Admin user** is additionally seeded in Development and Sandbox via `SeedRolesAndAdminAsync`, using:
  - `Identity:SeedAdminEmail` (env: `IDENTITY_SEED_ADMIN_EMAIL`, default `admin@eshop.com`)
  - `Identity:SeedAdminPassword` (env: `IDENTITY_SEED_ADMIN_PASSWORD`, default `Admin123!`) — if unset, admin
    seeding is skipped with a warning log; roles are still seeded regardless.
- Idempotent: existing roles/admin user are matched by name/email and left untouched on
  subsequent startups. That includes an operator role's permissions, so what an administrator has changed stays. A
  role that already had one of the three names keeps its members and gets no permissions; the log says
  `Role ... already exists and holds no permission`.

### Security Configuration Guards

Identity startup validates critical configuration, including:
- JWT secret strength and placeholder detection, through the shared `JwtSecretGuard`
- The key pair for ES256 (`JwtSettings:PrivateKey`, `PublicKeys`, `SigningAlgorithm`): a malformed key, an unknown
  algorithm, or `ES256` without a private key whose public half is in the list
- Internal service API key requirements in non-local environments

### Distributed Cache

Redis is used when configured (non-testing), with in-memory fallback for testing/local fallback scenarios.

### Messaging

MassTransit + RabbitMQ integration is enabled for asynchronous identity-related events.

---

## API Areas (High Level)

**Full endpoint-by-endpoint contracts (routes, both auth layers, request/response shapes, error
tables, TypeScript types) live in
[frontend/identity.md](../01-overview/frontend/identity.md), the authoritative source. This
section is a summary, not a duplicate.**

44 endpoints in five groups:
- **Auth** (`/api/v1/auth/*`, anonymous, rate limits `auth`/`login`): register, login (with a
  `requires2FA` branch), refresh/revoke-token, confirm-email, resend-confirmation,
  forgot/reset-password.
- **Account** (`/api/v1/account/*`, any signed-in user): profile GET/PUT, change-password,
  enable/verify/disable 2FA.
- **Admin users** (`/api/v1/admin/users/*`, gateway `AdminArea`, service `users.read`/
  `users.manage`/`roles.manage`): list/stats/detail/roles/sessions, create/update, activate/
  deactivate/restore/lock/unlock, admin-initiated reset-password and confirm-email, disable-2FA,
  revoke-tokens, delete.
- **Roles** (`/api/v1/roles/*`, gateway `AdminArea`, service `users.read`, with `roles.manage` on top
  for every write): CRUD, `PUT /{id}/permissions` for what a role may do, and membership add/remove. Its two list endpoints return a `PagedResult`
  (`pageNumber`/`pageSize`, default 50, at most 100).
- **Internal**, not routed through the gateway: `GET /api/v1/users/{userId}/contact`, called service-to-service
  with the `InternalService` API key, and Identity's own slice of the audit trail (below).

Gateway policy controls determine external accessibility for protected paths.

Admin-reachable commands are recorded in this service's `audit_log` and served on `GET /api/v1/admin/audit`
(`audit.read`); see [Admin Audit Trail](../03-architecture/audit-log.md).

---

## Authorization Model

- JWT bearer authentication, checked as in every other component (`AddEShopJwtAuthentication`)
- Admin endpoints ask for permissions, never for a role; roles only carry them
- The permission model (`EShopPermissions`, 15 named permissions) gates the admin-users and roles-management surface — see
  [Admin Audit Trail](../03-architecture/audit-log.md) and
  [frontend/conventions.md](../01-overview/frontend/conventions.md#5-permissions-and-admin-access)
- Beyond the permission, `IAccountChangeGuard` refuses to give out more than the caller holds, to change
  an account or a role that holds more, and to remove the last administrator — see
  [Security Architecture](../03-architecture/security-architecture.md#permission-model)
- An access token lives 15 minutes (`JwtSettings:AccessTokenExpirationMinutes`), which is also how long
  a role that was taken away keeps working in the other services
- Additional internal API key checks for designated internal scenarios
- What a role may do is answered by `IRolePermissionResolver` alone: everything for `Admin`, from code; nothing for
  `User`; for any other role, its rows in `role_claims` (`ClaimType` = `permission`, one row per permission, unique
  within a role). The table is read when a token is issued, for the login response and for the profile, and is not
  cached
- `AccessTokenSigning` holds the key new access tokens are signed with: the shared secret (HS256, the default) or the
  private key (ES256), by `JwtSettings:SigningAlgorithm` — see
  [Security Architecture](../03-architecture/security-architecture.md#signing-the-shared-secret-and-the-key-pair), and
  [the operator's guide](../02-getting-started/jwt-key-pair.md) before changing it anywhere
- `TokenService` writes those permissions into the access token as `permission` claims, which is how the gateway and
  the other services learn them. A token of an administrator or a customer has none
- The built-in roles (`BuiltInRoles`) cannot be deleted, and the permissions of `Admin` and `User` cannot be changed
- Roles are read and written together with their permissions through `IRoleRepository`. `ApplicationRole.Version` is the
  concurrency stamp that `SetRolePermissionsCommand` compares, under the guard's lock, before it replaces a set

---

## Health and Telemetry

Identity service exposes health endpoints and emits:
- Structured logs
- OpenTelemetry traces/metrics
- Prometheus-compatible metrics endpoints

---

## Operational Notes

- Keep JWT and internal auth settings environment-specific and non-placeholder.
- Every new admin endpoint asks for a permission, and its path needs an `AdminArea` route at the gateway.
- Treat token and account operations as security-sensitive change areas requiring tests.

---

## Related Documents

- [Frontend contracts: Identity](../01-overview/frontend/identity.md) — the authoritative endpoint reference
- [API Gateway](api-gateway.md)
- [Ordering Service](ordering-service.md)
- [Infrastructure - Security and Resilience](../06-infrastructure/resilience.md)

---

**Version**: 2.3  
**Last Updated**: 2026-12-23

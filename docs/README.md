# EShop — Cloud-Native Microservices Platform

<div align="center">

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-13-239120?style=for-the-badge&logo=csharp&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-16-4169E1?style=for-the-badge&logo=postgresql&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-7-DC382D?style=for-the-badge&logo=redis&logoColor=white)
![RabbitMQ](https://img.shields.io/badge/RabbitMQ-3.13-FF6600?style=for-the-badge&logo=rabbitmq&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?style=for-the-badge&logo=docker&logoColor=white)

Production-grade backend platform built on .NET 10 with DDD, CQRS, and event-driven integration.

[Architecture](#architecture) • [Services](#services) • [Getting Started](#getting-started) • [Documentation Map](#documentation-map) • [Tech Stack](#tech-stack)

</div>

---

## Overview

EShop is an event-driven microservices platform designed with clean service boundaries, strong operational visibility, and pragmatic production-focused defaults.

Key design goals:
- reliability over accidental complexity
- explicit configuration and fail-fast startup validation
- service autonomy with clear ownership boundaries
- observable behavior across all critical workflows

---

## Architecture

```text
Clients (ui/: storefront and admin panel; any other API client)
  -> API Gateway (YARP: routing, auth policies, rate limiting)
      -> Identity | Catalog | Basket | Ordering | Payment | Notification
          -> PostgreSQL (service-owned databases) + Redis
          -> RabbitMQ (async workflows via MassTransit)
          -> Seq + Prometheus/Grafana + OpenTelemetry/Jaeger
```

Detailed architecture:
- [Architecture Diagram](01-overview/architecture-diagram.md)
- [C4 Diagrams](03-architecture/c4-diagrams.md)
- [Data Flow](03-architecture/data-flow.md)

### Key Architectural Patterns

| Pattern | Implementation |
|---------|----------------|
| Outbox-Oriented Reliability | Integration events persisted and published through infrastructure patterns |
| CQRS | Command and query responsibilities separated through application handlers |
| DDD Service Boundaries | Domain logic isolated per service with clear ownership |
| Event-Driven Integration | RabbitMQ + MassTransit for asynchronous workflow transitions |
| Circuit Breaker / Retry | Applied in gateway, messaging, and dependency-sensitive paths |
| Health-Driven Operations | Liveness/readiness endpoints for orchestration and diagnostics |

---

## Services

### Identity Service
Authentication and authorization capabilities:
- JWT-based access control
- account lifecycle endpoints
- role/policy support
- internal service authorization support

Documentation: [05-services/identity-service.md](05-services/identity-service.md)

### Catalog Service
Product and category management:
- read/write catalog operations
- validation-driven request handling
- cache-aware read paths

Documentation: [05-services/catalog-service.md](05-services/catalog-service.md)

### Basket Service
Redis-backed basket lifecycle:
- add/update/remove basket items
- checkout initiation into async ordering flow
- user-scoped authorization policies

Documentation: [05-services/basket-service.md](05-services/basket-service.md)

### Ordering Service
Order lifecycle orchestration:
- order creation and status transitions
- integration with payment and notification flows
- asynchronous workflow coordination

Documentation: [05-services/ordering-service.md](05-services/ordering-service.md)

### Payment Service
Payment processing service:
- payment lifecycle handling
- Stripe-oriented integration support
- payment outcome event publication

Documentation: [05-services/payment-service.md](05-services/payment-service.md)

### Notification Service
Event-driven notifications:
- notification event consumers
- SMTP-based delivery pipeline
- operational delivery tracking

Documentation: [05-services/notification-service.md](05-services/notification-service.md)

### API Gateway
YARP gateway and ingress policy enforcement:
- route forwarding to backend services
- auth policies and throttling
- simulation and operational middleware behaviors

Documentation:
- [05-services/api-gateway.md](05-services/api-gateway.md)
- [05-services/api-gateway-runtime-guide.md](05-services/api-gateway-runtime-guide.md)

### Web Client
Next.js storefront and admin panel in `ui/`, a client of the API Gateway:
- browsing, basket, checkout, card payment and orders
- admin sections shown by the permissions of the signed-in user

Documentation: [ui/README.md](../ui/README.md)

---

## Project Structure

```text
docs/
├── 01-overview/
├── 02-getting-started/
├── 03-architecture/
├── 04-implementation-plan/
├── 05-services/
├── 06-infrastructure/
├── 07-development-workflow/
├── 08-testing/
└── 09-appendix/
```

Implementation code structure is documented in:
- [Project Overview](01-overview/project-overview.md)
- [Architecture Decisions](03-architecture/architecture-decisions.md)

---

## Event Flow

```text
Client checkout request
   -> Basket service validates basket
      -> Basket publishes checkout event
         -> Ordering creates order
            -> Payment processes payment
               -> Ordering updates state
                  -> Notification sends delivery updates
```

Detailed flow: [03-architecture/data-flow.md](03-architecture/data-flow.md)

---

## Tech Stack

| Category | Technology |
|----------|-----------|
| Runtime | .NET 10, ASP.NET Core |
| Messaging | MassTransit, RabbitMQ |
| Persistence | PostgreSQL, EF Core |
| Caching | Redis, IDistributedCache |
| Gateway | YARP |
| Logging | Serilog, Seq |
| Metrics | Prometheus, Grafana |
| Tracing | OpenTelemetry, Jaeger |
| Validation | FluentValidation |
| Mapping | Mapster |
| Containers | Docker, Docker Compose |

Stack details: [01-overview/tech-stack.md](01-overview/tech-stack.md)

---

## Getting Started

### Prerequisites
- .NET 10 SDK
- Docker Desktop (or Docker Engine + Compose)
- Git

Full prerequisites: [02-getting-started/prerequisites.md](02-getting-started/prerequisites.md)

### Local Setup
1. [Local Setup](02-getting-started/local-setup.md)
2. [Docker Setup](02-getting-started/docker-setup.md)

### Typical Local Endpoints
- API Gateway: `http://localhost:7000`
- Seq: `http://localhost:5341`
- RabbitMQ Management: `http://localhost:15672`
- Prometheus: `http://localhost:9090`
- Grafana: `http://localhost:3001`
- Jaeger: `http://localhost:16686`

> **Port 3000 clash**: Grafana's default port is also the Next.js dev-server default (and the
> default CORS origin in the gateway's `Cors:AllowedOrigins`). On Windows both can bind at once —
> `localhost:3000` (`::1`) reaches one process and `127.0.0.1:3000` reaches the other — so if
> `ui/` and the monitoring profile are both running locally, confirm which one answers before
> assuming a request went to the wrong place.

---

## API Reference

The authoritative, code-verified API contracts for frontend clients live in
[01-overview/frontend/](01-overview/frontend/): one file per service plus shared conventions
(JSON/error shapes, auth, permissions, paging, rate limits), end-to-end flows with sequence
diagrams, and a single [endpoint index](01-overview/frontend/endpoint-index.md) covering all 143
application endpoints. `01-overview/Data Contracts.md` is a redirect stub into this set.

Service API behavior and route responsibilities are also documented in:
- [Services documentation](05-services/)
- [Architecture data flow](03-architecture/data-flow.md)

OpenAPI/Scalar endpoints (`/openapi/v1.json`, `/scalar/v1`) are exposed in **every environment
except Production**, uniformly across all seven components (gateway + six services), through the
shared `EShopApiDocs.IsExposedIn` rule.

---

## Observability

- Logs: Serilog + Seq
- Metrics: Prometheus + Grafana
- Traces: OpenTelemetry + Jaeger
- Health: `/health`, `/health/ready`, `/health/live` (service-dependent)

Details:
- [06-infrastructure/observability.md](06-infrastructure/observability.md)
- [06-infrastructure/observability-setup.md](06-infrastructure/observability-setup.md)

---

## Security Highlights

- JWT-based authentication and policy enforcement
- a permission model (`EShopPermissions`, 15 named permissions): the gateway admits a caller who holds
  any permission to the admin routes, and each service asks for the exact one; roles only carry permissions
- strict non-local configuration validation for placeholders/secrets
- access tokens signed with a shared secret by default, or with a key pair
  ([how to switch](02-getting-started/jwt-key-pair.md))
- owner-or-permission rules on a customer's basket, orders and payments
- environment-aware runtime safeguards

Details: [03-architecture/security-architecture.md](03-architecture/security-architecture.md)

---

## Documentation Map

### 01. Overview
- [Project Overview](01-overview/project-overview.md)
- [Architecture Diagram](01-overview/architecture-diagram.md)
- [Technology Stack](01-overview/tech-stack.md)
- **Frontend API Contracts** (`01-overview/frontend/`) — authoritative, code-verified:
  - [README](01-overview/frontend/README.md) · [Conventions](01-overview/frontend/conventions.md)
  - [Identity](01-overview/frontend/identity.md) · [Catalog](01-overview/frontend/catalog.md) ·
    [Basket](01-overview/frontend/basket.md) · [Ordering](01-overview/frontend/ordering.md) ·
    [Payment](01-overview/frontend/payment.md) · [Notification](01-overview/frontend/notification.md)
  - [Admin Platform (gateway-served)](01-overview/frontend/admin-platform.md)
  - [Flows](01-overview/frontend/flows.md) · [Endpoint Index](01-overview/frontend/endpoint-index.md)
- [Data Contracts (redirect stub)](01-overview/Data%20Contracts.md)

### 02. Getting Started
- [Prerequisites](02-getting-started/prerequisites.md)
- [Local Setup](02-getting-started/local-setup.md)
- [Docker Setup](02-getting-started/docker-setup.md)
- [Signing access tokens with a key pair](02-getting-started/jwt-key-pair.md): switching production from the shared
  secret to the key pair, checking each step, going back, and changing a key later
- [Running on k3s (operations runbook)](02-getting-started/k3s-deployment.md): how the public shop runs, releases,
  rollbacks, backups and restores
- [Self-Hosting with Docker Compose](02-getting-started/self-hosting.md): superseded by k3s, kept for reference
- [Team Agreement](02-getting-started/team-agreement.md)

### 03. Architecture
- [Architecture Decisions](03-architecture/architecture-decisions.md)
- [C4 Diagrams](03-architecture/c4-diagrams.md)
- [Data Flow](03-architecture/data-flow.md)
- [Design Patterns](03-architecture/design-patterns.md)
- [Security Architecture](03-architecture/security-architecture.md)
- [Admin Audit Trail](03-architecture/audit-log.md)

### 04. Implementation Plan
- [Phase 1: Foundation](04-implementation-plan/phase-1-foundation.md)
- [Phase 2: Identity](04-implementation-plan/phase-2-identity.md)
- [Phase 3: Catalog](04-implementation-plan/phase-3-catalog.md)
- [Phase 4: Basket](04-implementation-plan/phase-4-basket.md)
- [Phase 5: Ordering](04-implementation-plan/phase-5-ordering.md)
- [Phase 6: Payment](04-implementation-plan/phase-6-payment.md)
- [Phase 7: Notifications](04-implementation-plan/phase-7-notifications.md)
- [Phase 8: Client Integration Track](04-implementation-plan/phase-8-frontend.md)
- [Phase 9: Testing](04-implementation-plan/phase-9-testing.md)
- [Phase 10: Operations and Delivery](04-implementation-plan/phase-10-devops.md)
- [Phase 11: Optimization](04-implementation-plan/phase-11-optimization.md)
- [Phase 12: Launch and Post-Launch](04-implementation-plan/phase-12-launch.md)

### 05. Services
- [API Gateway](05-services/api-gateway.md)
- [API Gateway Runtime Guide](05-services/api-gateway-runtime-guide.md)
- [Identity Service](05-services/identity-service.md)
- [Catalog Service](05-services/catalog-service.md)
- [Basket Service](05-services/basket-service.md)
- [Ordering Service](05-services/ordering-service.md)
- [Payment Service](05-services/payment-service.md)
- [Notification Service](05-services/notification-service.md)

### 06. Infrastructure
- [Databases](06-infrastructure/databases.md)
- [Caching](06-infrastructure/caching.md)
- [Message Broker](06-infrastructure/message-broker.md)
- [Observability](06-infrastructure/observability.md)
- [Observability Setup](06-infrastructure/observability-setup.md)
- [Resilience](06-infrastructure/resilience.md)

### 07. Development Workflow
- [Git Workflow](07-development-workflow/git-workflow.md)
- [Coding Standards](07-development-workflow/coding-standards.md)
- [Code Review Process](07-development-workflow/code-review-process.md)
- [CI/CD Workflow](07-development-workflow/ci-cd-workflow.md)
- [Deployment Process](07-development-workflow/deployment-process.md)

### 08. Testing
- [Testing Strategy](08-testing/testing-strategy.md)
- [Unit Testing Guide](08-testing/unit-testing.md)
- [Integration Testing Guide](08-testing/integration-testing.md)
- [Performance Testing Guide](08-testing/performance-testing.md)
- [End-to-End Testing Guide](08-testing/e2e-testing.md)

### 09. Appendix
- [Glossary](09-appendix/glossary.md)
- [Resources](09-appendix/resources.md)
- [Roadmap](09-appendix/roadmap.md)
- [Success Criteria](09-appendix/success-criteria.md)

---

## Contributing

```sh
# 1. Create feature branch
git checkout -b feature/my-change

# 2. Commit changes
git add .
git commit -m "feat(scope): concise description"

# 3. Push and create PR
git push -u origin feature/my-change
```

Contribution workflow details:
- [07-development-workflow/git-workflow.md](07-development-workflow/git-workflow.md)
- [07-development-workflow/code-review-process.md](07-development-workflow/code-review-process.md)
- [07-development-workflow/coding-standards.md](07-development-workflow/coding-standards.md)

---

## License

This project uses the MIT license.

---

**Documentation Version**: 2.6  
**Last Updated**: 2026-12-23

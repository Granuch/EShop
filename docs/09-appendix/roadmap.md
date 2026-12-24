# Roadmap

Forward-looking improvement directions for the backend platform.

---

## Scope Note

This repository is backend-focused. Roadmap items prioritize backend architecture, reliability, and operability.

---

## Near-Term (1-2 cycles)

### 1) Contract and workflow hardening
- **Done**: a frontend-ready, code-verified contract set for all 143 application endpoints now
  exists at [`docs/01-overview/frontend/`](../01-overview/frontend/README.md), authoritative and
  expected to stay in sync with the code.
- tighten API contract consistency across services — the contract work surfaced concrete
  inconsistencies to close (enum wire formats mixing integers and strings across services, three
  different validation-error envelope shapes, Payment's `SCREAMING_SNAKE` error codes against
  everyone else's `Service.Reason`); see the frontend contracts' findings for the current list.
- strengthen cross-service workflow regression coverage
- reduce integration friction for clients

### 1a) Client integration
- **Done**: `ui/` (Next.js) is a working storefront and admin panel on the frontend contracts, deployed with the
  services; see [Phase 8: Client Integration Track](../04-implementation-plan/phase-8-frontend.md)
- add automated tests to `ui/`, which has none: today lint, the type check and the build are its only gate

### 2) Security posture improvements
- **Done**: every administrative endpoint asks for a permission, and what a role may do is edited in the admin panel
  (see [Security Architecture](../03-architecture/security-architecture.md#permission-model))
- finish the move of access tokens to a key pair: switch the signing in production, then remove the shared secret, which
  is a code change that is still to be written (see
  [Signing access tokens with a key pair](../02-getting-started/jwt-key-pair.md))
- tighten configuration guardrails for non-local environments
- strengthen secret-management integration patterns

### 3) Observability quality
- improve dashboards for service-level and workflow-level visibility
- add targeted alerts for critical paths (gateway, checkout, payment)

---

## Mid-Term (2-4 cycles)

### 4) Performance and scalability tuning
- optimize high-traffic read paths
- tune cache and persistence strategies by telemetry data
- improve messaging throughput under sustained load

### 5) Deployment and reliability maturity
- strengthen rollout/rollback automation
- improve environment configuration drift detection
- expand resilience validation in pre-release pipelines

### 6) Testing depth expansion
- increase integration coverage for failure and recovery scenarios
- improve API-level end-to-end workflow verification suite

---

## Long-Term

### 7) Advanced operational capabilities
- richer SLO/SLA-oriented monitoring model
- deeper incident diagnostics and runbook automation

### 8) Platform extensibility
- prepare integration boundaries for additional external clients/use cases
- evolve domain boundaries and contracts without breaking existing clients

---

## Prioritization Principles

Work is prioritized by:
1. Production risk reduction
2. Business-flow reliability impact
3. Engineering productivity gains
4. Implementation effort and dependency cost

---

## Delivery Cadence

Roadmap items should be planned as incremental, test-backed slices and validated through telemetry after release.

---

## Related Documents

- [Success Criteria](success-criteria.md)
- [Implementation Plan](../04-implementation-plan/)
- [Development Workflow](../07-development-workflow/)
- [Frontend API Contracts](../01-overview/frontend/README.md)

---

**Version**: 2.2  
**Last Updated**: 2026-12-23

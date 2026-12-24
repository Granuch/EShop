# Integration Testing Guide

Integration testing guidance for backend APIs, persistence, and messaging boundaries.

---

## Purpose

Integration tests validate that service components work together correctly under realistic runtime conditions.

---

## What to Cover

Recommended integration targets:
- API request/response behavior
- authentication/authorization behavior for protected routes
- database persistence and retrieval behavior
- Redis/cache interactions (where relevant)
- messaging publish/consume behavior for critical workflows

---

## Test Environment Principles

- Use isolated test configuration per run
- Keep setup reproducible and deterministic
- Prefer realistic infrastructure dependencies for high-value scenarios

Examples:
- in-memory alternatives for fast checks
- containerized dependencies for contract-critical paths

---

## Test Design

Each test should define:
1. initial state/setup
2. operation under test
3. expected external behavior and persisted side-effects

Keep assertions focused on externally observable outcomes.

---

## Auth and Policy Validation

Include integration checks for:
- unauthorized access rejection
- refusal of a caller who holds other permissions, but not the one the endpoint asks for
- access for the owner and for a caller who holds only the permission the endpoint asks for

Issue tokens with `tests/Shared/TestAccessToken.cs`, which is linked into the integration projects of the gateway and
all six services. It signs a token with any roles and any `permission` claims,
including a role name that exists nowhere. Test an admin endpoint with the permission and no role, and with a different
permission: a suite that signs in only as `Admin` cannot tell a permission check from a role check. Identity's suite
signs in for real: its `CustomRoles` helper stores a role with any permissions, and a login then produces the token.
It signs a token itself only for a caller whose token and stored rights differ, or for a long list of permission sets.

What a component does with an expired, unsigned, wrongly signed or misaddressed token is tested in one place,
`tests/Shared/AccessTokenValidationContract.cs`. Each of the seven integration suites derives an
`AccessTokenValidationTests` from it. Give a test host its token settings with `UseSetting`, and never replace
`TokenValidationParameters` in a fixture: the suite would then test the fixture's rules and not the service's.

---

## Data and Messaging Validation

For workflows crossing boundaries:
- verify persisted state transitions
- verify expected event emission/consumption outcomes
- verify failure behavior and retries where relevant

---

## Reliability Rules

- no hidden reliance on previously run tests
- stable teardown/cleanup strategy
- clear fixture setup for each suite

---

## When to Add Integration Tests

Add/update integration tests when changing:
- API contracts
- auth/policy behavior
- persistence model or migration-impacting logic
- cross-service message contracts

---

## Execution

Run integration tests locally for affected services and in CI for protected branches.

---

## Related Documents

- [Testing Strategy](testing-strategy.md)
- [Unit Testing](unit-testing.md)
- [Performance Testing](performance-testing.md)

---

**Version**: 2.1  
**Last Updated**: 2026-12-23

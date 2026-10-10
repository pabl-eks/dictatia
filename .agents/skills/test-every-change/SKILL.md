---
name: test-every-change
description: Implement and verify tests for each Dictatia vertical slice, including domain, API, PostgreSQL, AI provider contracts, authorization and browser workflows; use whenever code changes.
---

# Test Every Change
1. Read the acceptance criteria in `SPECS.md` and define happy path, edge cases, failures and security cases before coding.
2. Domain rules: fast unit tests. API and database: integration tests with PostgreSQL matching production semantics. Cross-module dependencies: architecture tests. Critical UX: focused e2e tests.
3. Mock only external provider boundaries; never require paid LLM/STT calls in CI. Use fake providers and a small fictional golden transcript set for schema extraction, omissions and adversarial instructions.
4. Always test authenticated shared-record access, inactive membership, Member/Admin boundaries, malformed inputs, cancellation, retries/idempotency where relevant and manual fallback when AI fails.
5. For AI prose do not assert exact wording; evaluate structured fields and provenance. Version prompts and fixtures; track regressions.
6. Run relevant tests and lint/build commands; report exact commands, outcomes and uncovered gaps. Never state tests passed without execution.
7. Prefer a small, meaningful suite over inflated coverage. Add regression tests for every confirmed defect.
**Output:** test matrix, executed checks, failures, remaining coverage gaps and release readiness.

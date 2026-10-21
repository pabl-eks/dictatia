# AI-Assisted Development Workflow

This workflow applies to every Dictatia increment. It keeps changes small, reviewable, API-first and explicitly approved.

## Increment lifecycle

1. Confirm the phase, smallest vertical slice, user-visible value, exclusions, acceptance criteria, affected modules and security/privacy impact.
2. Review `AGENTS.md`, `ARCHITECTURE.md`, `SPECS.md`, applicable ADRs and skills, plus the current OpenAPI contract.
3. Resolve decisions that block the increment and record the approved outcome.
4. Present a short implementation plan and obtain explicit human approval.
5. For a planning-only and contract-consolidation task that has explicit human
   authorization, update the planning documents and staged OpenAPI contract on
   `main`; do not modify executable code, migrations or tests. Before runtime
   implementation, create one focused branch, for example
   `feat/mvp-005-shared-customers`.
6. Update and review `contracts/openapi/dictatia-v1.yaml` before API implementation.
7. Define success, validation, failure, authorization, concurrency and abuse tests.
8. Implement the smallest complete backend, persistence and frontend behavior.
9. Run relevant contract, build, lint, unit, PostgreSQL integration, security, frontend, migration and E2E checks.
10. Report behavior, changed files, exact commands/results, demonstration steps, residual risks and documentation impact.
11. Move the backlog item to `IN_REVIEW`; merge only after human review and approval.
12. Mark the item `DONE`, update planning status and stop. Do not begin another increment automatically.

## Branch and pull-request conventions

- Use a branch tied to one backlog ID: `feat/mvp-007-activities`, `fix/mvp-007-stale-update` or `docs/plan-001-governance`.
- Planning and approved contract consolidation may be performed on `main` when
  explicitly authorized, and must remain documentation/OpenAPI-only. The
  implementation branch is created after that documentation commit and before
  executable code, migrations or tests are changed.
- Keep one primary business objective per pull request.
- The pull-request description states the backlog ID, acceptance criteria, security/privacy impact, migration impact, test commands/results and manual demonstration.
- Use Conventional Commits. The backlog provides the suggested primary commit.
- Do not mix opportunistic refactors with a feature unless required for that feature and explicitly explained.

## API-first gate

For every API-facing increment:

1. Add only the paths and schemas required by the approved slice.
2. Review authentication, role/permission requirements, payload bounds, pagination, stable ordering, idempotency, concurrency and Problem Details.
3. Preserve compatibility within `/api/v1`.
4. Implement the endpoint and have the PWA consume the same contract.
5. Validate runtime behavior against OpenAPI and update examples/integration guidance.

Operational health endpoints may remain outside the versioned business API, but must not disclose sensitive details.

## Definition of Ready

- Phase and acceptance criteria agree with the governing documents.
- Prerequisite increments are `DONE`.
- Blocking decisions are approved.
- Module ownership and cross-module calls are identified.
- API operations, data changes, authorization and failure semantics are defined.
- Security/privacy impact and test matrix are documented.
- The work is small enough for one focused review.

## Definition of Done

- OpenAPI was reviewed first and matches runtime behavior.
- Clean Architecture direction and module table ownership are preserved.
- Active workspace membership, role, integration permission and object access are enforced server-side. Technical credentials remain independent from ASP.NET Identity users.
- Database migration and forward/restore impact are verified where applicable.
- Success, validation, failure, collaboration, role/permission, concurrency and abuse paths are tested.
- The web client uses only the documented public API.
- AI-proposed CRM changes remain unpersisted until explicit authorized confirmation.
- Logs, errors, fixtures, examples and documentation contain no secrets or real personal data.
- Relevant checks were executed and exact outcomes reported.
- Manual verification uses fictional data.
- No unjustified framework, service, project, abstraction or infrastructure was added.

## Test and result report

Each implementation handoff includes:

- **Test matrix:** behavior, test level and expected security/failure case.
- **Executed commands:** exact command and exit result.
- **Manual demonstration:** reproducible steps and fictional fixture.
- **Unverified gaps:** checks not run and why.
- **Residual risk:** concrete remaining security, privacy, compatibility or operational risk.

### Integration Tests

PostgreSQL integration tests use Docker and Testcontainers.

If Docker is inaccessible from the Codex sandbox, follow the authorization procedure defined in `AGENTS.md`.

Database-related changes require successful integration tests before the corresponding slice can be marked `DONE`. Tests blocked by infrastructure must be reported as not executed, not as application failures.

## Exceptions and changes

### Defects

Add a regression test that fails for the defect, implement the smallest fix and run the affected suite. Link the fix to its originating increment rather than expanding unrelated backlog work.

### Architectural deviations

Stop before implementation. Explain why the established approach is insufficient, propose the smallest alternative and assess API, security, tests, migration and deployment impact. Continue only after approval, then update `ARCHITECTURE.md` and add or amend an ADR when warranted.

### Newly discovered requirements

Record the requirement in `BACKLOG.md` with dependencies and phase. Do not silently expand the active increment or introduce V1/V2 behavior during MVP.

### Priority changes

A human may reorder `PLANNED` items after dependency review. Do not bypass unfinished prerequisites or mark multiple future increments `READY`.

### Blocked work

Set an item to `BLOCKED` only when a concrete decision, dependency or external condition prevents progress. Record the unblock condition in the backlog and stop rather than guessing an irreversible choice.

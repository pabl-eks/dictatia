# Agent instructions — Dictatia

Always begin every reply calling me by my name.

Read `SPECS.md` before implementing. Treat MVP/V1/V2 boundaries as binding. Use the skills in `.agents/skills/` when relevant: `secure-by-design`, `modular-clean-architecture`, `solid-pragmatism`, `test-every-change`, `api-first-contracts`.

API-first rule: update and review `contracts/openapi/dictatia-v1.yaml` before implementing an endpoint. Keep first-party and third-party clients on the same versioned API; test compatibility, authentication, object-level authorization, idempotency and documented error responses. Do not introduce UI-only business operations.

For every task: (1) state the smallest vertical slice and acceptance criteria; (2) identify security/privacy impact; (3) implement with explicit module boundaries; (4) add automated tests including failure paths; (5) run relevant checks; (6) report results and remaining risks. Do not claim tests passed unless executed.

Never commit credentials, real recordings, personal data or `.env`. Never let LLM output directly mutate persisted CRM data. Avoid new frameworks, queues, services, abstractions or projects without a demonstrated requirement. Keep documentation in sync with decisions.

Dictatia is a single-workspace collaborative CRM. The first user atomically bootstraps the instance as Owner/Admin; later users join through Admin-issued, time-limited, single-use invitations. Customers and contacts are shared workspace records, not private user-owned records. Enforce active membership, role and integration permission server-side; preserve creator/modifier/responsible-user attribution and optimistic concurrency. Technical integration credentials are independent from ASP.NET Identity users and never imply an administrative role. Members may create and update shared CRM data, while user administration, instance settings, physical customer deletion and other protected business-entity deletion remain Admin-only. MVP-005.1 explicitly permits Admins, Members and Bearer integrations with `customers.write` to delete customer addresses under the Customers contract's ETag, object-authorization, CSRF and protected-reference controls; this exception does not permit customer deletion or grant `customers.read`.

## Project Documentation and Architectural Governance

Before proposing, designing, implementing or refactoring functionality, consult `ARCHITECTURE.md` (technical decisions and boundaries), `SPECS.md` (requirements, acceptance criteria and phase), `README.md` (product context), and applicable skills in `.agents/skills/`. Respect accepted ADRs.

### Mandatory rules

- Follow API First, modular monolith, Clean Architecture dependency direction, pragmatic SOLID, Security by Design, automated testing and simplicity.
- Do not implement V1/V2 features during MVP unless explicitly requested.
- Update and review `contracts/openapi/dictatia-v1.yaml` before API endpoint implementation; use the same secured API for first-party and third-party clients.
- Preserve module boundaries and object-level authorization through active workspace membership, role and integration permissions. Never persist AI-proposed changes without user confirmation; integration credentials cannot perform that confirmation.
- Avoid speculative frameworks, layers, services, patterns or abstractions.

### Incremental development and human approval

Follow `docs/planning/BACKLOG.md` and `docs/planning/DEVELOPMENT_WORKFLOW.md`.

- Implement only one approved backlog increment at a time.
- Present the implementation plan and obtain approval before modifying code.
- Include and execute appropriate automated tests for every behavioral change.
- Stop after implementation for human review; never automatically proceed to the next increment.
- Never commit, push, merge or rewrite Git history without explicit authorization.
- Update backlog status only when the workflow conditions are met.
- Use a dedicated feature branch per increment; integrate into `main` only after human review and approval.
- Keep changes strictly within the approved scope; request approval for unrelated refactoring, new dependencies or destructive database migrations.
- Ensure each increment is reproducible and verifiable, with documented setup steps, relevant automated tests and explicit acceptance criteria.

### Architectural changes

When a requested change conflicts with an established architectural decision: identify the conflict, explain why the existing approach is insufficient, propose the smallest viable alternative, assess impacts on API/security/tests/deployment, and request approval before deviating. Once approved, update `ARCHITECTURE.md` and add an ADR if warranted.

## Docker and Testcontainers

Integration tests use PostgreSQL through Testcontainers.

When Docker access fails due to sandbox restrictions (e.g. permission denied on npipe://./pipe/docker_engine):

1. Do not assume Docker is unavailable on the host.
2. Rerun the required command outside the sandbox, using the current user's permissions.
3. Do not modify Docker permissions, Windows groups, system configuration, or sandbox security.
4. Do not use administrator privileges.
5. If escalation is unavailable, report the limitation and provide the exact command for manual execution.
6. Never report integration tests as passed unless they were actually executed successfully.

## Interface localization

- The supported interface locales are English (en) and Castilian Spanish (es-ES). Do not accept arbitrary locale identifiers.
- Put all user-facing interface and system copy in the typed frontend catalog; add the same key to both locales. Use localized messages for controls, accessibility names, statuses, loading/empty states, errors and confirmations. Do not render raw ProblemDetails titles, details or codes.
- Preserve user-entered CRM content, transcripts, evidence, company/product names and AI-generated text in their source language. Do not translate API field names, stable enum values, identifiers or persisted data.
- Format dates, times, numbers and country names with Intl for the selected locale while preserving API UTC values, local-date semantics and timezone behavior.
- Use the ASP.NET resource catalogs for transactional emails. Invitation email locale follows the invitation recipient; recovery email locale follows the account preference.
- Add tests for catalog parity, interpolation, initial browser preference, authenticated preference reconciliation, locale switching, representative screens, date/number formatting and localized email flows when changing localization.

### Documentation and precedence

Keep `SPECS.md` synchronized with requirement changes, `ARCHITECTURE.md` with architectural changes, `README.md` with installation and public capability changes, and OpenAPI with contract changes. Avoid unnecessary edits.

Apply instructions in this order: explicit current request (subject to security constraints), accepted ADRs and `ARCHITECTURE.md` for architecture, `SPECS.md` for functional scope, applicable skills for execution, `README.md` for context. If a conflict cannot be resolved safely, ask before proceeding.

### Before implementation

- [ ] Confirm approved increment, scope, phase, acceptance criteria and affected modules.
- [ ] Check architecture compliance, API contract and authorization boundaries.
- [ ] Plan security/privacy considerations, success and failure tests.
- [ ] Select the simplest maintainable implementation.

### Before completion

- [ ] Verify module and dependency boundaries and contract compatibility.
- [ ] Run relevant tests; report actual results without inventing success.
- [ ] Confirm no needless complexity and update affected documentation.
- [ ] Report limitations, risks and unverified assumptions.

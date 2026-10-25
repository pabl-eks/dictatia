# Dictatia Roadmap

**Status:** Approved plan, incremental execution
**Updated:** 2026-10-21

Dictatia is delivered through small vertical slices, normally one focused Codex task and one pull request. Completion of an increment never authorizes the next increment automatically; a human review moves only the next selected item to `READY`.

The governing product boundaries remain in [SPECS.md](../../SPECS.md), and technical boundaries remain in [ARCHITECTURE.md](../../ARCHITECTURE.md). The collaborative workspace decision is recorded in [ADR-001](../adr/ADR-001-single-workspace-collaborative-crm.md).

## Milestones

| Phase | Objective and business value | Deliverables and dependencies | Main risks | Exit criteria |
|---|---|---|---|---|
| **P0 — Governance alignment** | Establish one consistent source of truth before implementation. | Accepted collaborative ADR; synchronized architecture, specification, README, agent guidance and planning documents. | Agents implementing obsolete per-user isolation; ambiguous approval gates. | Documentation consistently describes the shared workspace, roles, attribution and release boundaries. |
| **MVP-A — Runnable foundation** | Produce a locally runnable and testable system. | .NET 10 API, React/TypeScript/Vite shell, PostgreSQL, Compose, OpenAPI validation, CI, health checks, Problem Details and safe logging. Depends on P0. | Generic foundation work, dependency sprawl and insecure defaults. | A clean checkout starts locally, the web shell reaches the API, PostgreSQL readiness is checked and CI executes real checks. |
| **MVP-B — Identity and shared CRM** | Let a team initialize the CRM and collaborate on shared records. | Bootstrap, sessions, roles, invitations, inbound integration credentials, customer/contact/activity/commitment CRUD, attribution and optimistic concurrency. | Bootstrap races, invite leakage, CSRF, unauthorized administration, credential leakage and lost updates. | Two invited users safely collaborate on the same records; role restrictions, integration permissions and concurrency are tested. |
| **MVP-C — Voice-to-visit workflow** | Deliver Dictatia's differentiating end-to-end workflow. | Basic capture/upload, private storage, persistent AI jobs, fake and real providers, editable draft, explicit confirmation and manual fallback. | Malicious media, sensitive-data leakage, prompt injection, provider cost and duplicate confirmation. | UI and an approved integration credential can submit a note, poll processing and review a draft; explicit confirmation remains interactive and idempotent. |
| **MVP-D — Calendar, map and release** | Make captured information operationally useful and self-hostable. | Calendar, map, privacy-conscious geolocation, hardened Compose deployment, backups, API example and release E2E flow. | Timezone errors, address disclosure, tile terms and incomplete recovery guidance. | All MVP acceptance criteria pass with fictional data and a documented fresh deployment. |
| **V1 — Practical productivity** | Improve recording, reliability, tasks, integrations, briefing and privacy management. | Robust recorder, hardened jobs, reminders, ICS, optional calendar provider sync, cited briefing, export/erase and retention controls. | OAuth and background-processing scope creep; duplicate jobs or calendar entries. | V1 acceptance scenarios pass, including restart-safe processing and cited briefings. |
| **V2 — Customer intelligence** | Add authorized and evidence-backed intelligence without autonomous writes. | pgvector retrieval, cited memory, change insights, opportunities, recap, deterministic routes and optional offline evaluation. | Unauthorized retrieval, unsupported claims, embedding migrations and unnecessary complexity. | AI claims are authorized and cited; deterministic features remain deterministic; suggestions require approval. |

## Phase boundaries

### MVP essentials

- Single-workspace bootstrap, Admin/Member roles and one-time invitations.
- Shared customers, commercial groups, contacts, activities and commitments with attribution and concurrency.
- Inbound `IntegrationCredential` records with per-credential permissions and one versioned public API used by the PWA and approved external applications.
- Manual entry, basic foreground recording, secure audio upload and persistent AI jobs.
- Editable AI draft and explicit, idempotent confirmation.
- Timeline, internal calendar, map, Compose deployment and release verification.

### V1 productivity

- Robust browser recording and durable-job hardening.
- Tasks/reminders, ICS and optional approved calendar-provider integration.
- Cited pre-visit briefing and configurable privacy/export/erase workflows.

### V2 intelligence

- pgvector-backed hybrid retrieval, cited memory and evidence-backed insights.
- Daily recap and deterministic route optimization.
- Offline/native work only after a separate approved feasibility decision.

## Dependencies

```text
PLAN-001
  -> MVP-001 runnable foundation
  -> MVP-002 bootstrap/sessions
  -> MVP-003 invitations
  -> MVP-004 inbound integration credentials
  -> MVP-005..008 shared CRM
  -> MVP-009..012 voice-to-visit
  -> MVP-013..014 calendar/map
  -> MVP-015 MVP release
  -> V1
  -> V2
```

Features may be split further when review risk warrants it, but may not be silently combined across phase boundaries.

MVP-005.1 Customers and Addresses, MVP-005.2 Commercial Groups and MVP-006
Shared Contacts are complete. MVP-005.2 was approved and squash-merged
through PR #12; MVP-006 was implemented, validated and approved at merged
commit `99216f9` (PR #13). Their runtime and contract paths are
release-available in the current `main` history. MVP-007 Manual Activities and
Timeline is also complete at `9e6f7e9` after implementation, PostgreSQL/
Testcontainers, contract/runtime, backend and frontend release validation and
human acceptance. MVP-007.1
AI-generated Activity Summaries is the completed increment and is now
`DONE`: Slices 1-3 implement the reviewed non-persisted proposal API,
provider-neutral application boundary, default-disabled behavior, workspace
authorization, CSRF, rate limiting, optional length/capability metadata, a
server-only OpenAI Responses API adapter with simulated-HTTP coverage and the
explicit Activity-form preview/acceptance flow. Slice 4 automated hardening
was completed, including runtime OpenAPI parity and a terminal provider
status regression fix; Docker-backed PostgreSQL/Testcontainers and the manual
fictional-data provider run were completed and confirmed during human review.
Dashboard /
Home Overview remains future functionality and is not a separate increment at
this stage.

MVP-008 Commitments is the explicitly authorized increment and is now
`DONE`. Its [approved plan](MVP-008-COMMITMENTS.md) and contract define
shared Commitments with a required responsible member, bounded
description/category fields, optional calendar due dates, immutable
Activity/Customer references, terminal completion/cancellation, independent
Bearer permissions, strong ETags and retry-safe creation. Every Activity has a
Customer, and PostgreSQL enforces linked Commitment same-Customer integrity
with a composite FK plus an Activity-requires-Customer CHECK. Slice 1 backend
paths, persistence and tests are complete, including the Docker-backed
PostgreSQL/Testcontainers matrix and runtime enum serialization regressions.
Slice 2 Activity-context integration and Slice 3 workspace UX/release
hardening are complete, including paged list, filters, create/edit/terminal
transitions, ETag/idempotency handling and frontend regression coverage.
Reminders, notifications,
calendar synchronization and AI auto-creation remain outside MVP-008.

MVP-008.1 is now `DONE` after implementation, release validation and human
approval. Its closure hardening keeps
the central guard tied to actual Commitment draft changes and avoids duplicate
customer-scoped Activity searches while preserving stale-response protection.
It adds contextual
Commitments entry points to Customer details and the existing Activity detail,
plus customer-scoped server-side Activity discovery for global creation. The
MVP-008 model, security and lifecycle remain unchanged. No subsequent
increment is authorized automatically by this completion.

MVP-009 — Private Note Capture and Upload is `DONE`: its final design and API
contract are approved, Slices 1-3 provide the owner-private text and audio
runtime plus hardening evidence, and human review approved the GitHub merge of
PR #17 at commit `c0d52fc`.
Its planning baseline treats `PrivateNote` as the primary Recordings-module
resource: a note is private to its owner and may contain text, audio or both,
with foreground capture, supported upload, authenticated playback and manual
text fallback. The audio OpenAPI paths are runtime-available after Slice 2.
The implementation is integrated on `main`; no subsequent increment is
authorized automatically. Final decisions set 10-minute/25-MiB actual-media validation,
MP3/WAV/M4A/WebM-Opus support, owner-editable Customer association, owner-scoped
idempotency and restrictive Customer deletion. App-only technical Bearer
credentials remain denied; a future Bearer request must carry a verifiable user
identity. Multiple independent audio clips remain outside MVP-009 and are
recorded as `READY` MVP-009.1. MVP-010 persistent AI jobs, MVP-011 provider
integration and MVP-012 draft confirmation remain sequenced after MVP-009 and
are not implicitly authorized.

MVP-009.1 - Multiple Audio Clips is `READY`; its approved baseline is
`docs/planning/MVP-009.1-MULTIPLE-AUDIO-CLIPS.md` and its staged authoritative
OpenAPI contract. The increment adds bounded independent clips under the
existing owner-private `PrivateNote` aggregate, parent-ETag Save/Cancel
semantics, legacy endpoint compatibility and nested playback/download. Runtime
endpoints, schema migrations and frontend behavior remain unimplemented until
the separately authorized implementation task. Because Dictatia is still in
development, database recreation is allowed and no production backfill or
historical filename recovery is required.

## Release gates

- The authoritative OpenAPI contract is reviewed before endpoint implementation and matches runtime behavior.
- Approved staged contract paths are not considered available until runtime implementation and contract checks reconcile them.
- Active membership, role, integration permission and object access are enforced server-side.
- Success, validation, failure, collaboration, concurrency and abuse paths are tested.
- AI output remains an untrusted draft until an authorized user confirms it.
- Migrations, deployment, backup/restore and manual demonstrations are verified with fictional data.
- Exact commands and results are reported; no unexecuted check is described as passing.

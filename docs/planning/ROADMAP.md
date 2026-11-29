# Dictatia Roadmap

**Status:** Approved plan, incremental execution
**Updated:** 2026-11-18

Dictatia is delivered through small vertical slices, normally one focused Codex task and one pull request. Completion of an increment never authorizes the next increment automatically; a human review moves only the next selected item to `READY`.

The governing product boundaries remain in [SPECS.md](../../SPECS.md), and technical boundaries remain in [ARCHITECTURE.md](../../ARCHITECTURE.md). The collaborative workspace decision is recorded in [ADR-001](../adr/ADR-001-single-workspace-collaborative-crm.md).

MVP-013 Shared Calendar and MVP-014 Map and Location Correction are `DONE`
after owner acceptance and integration through [PR #29](https://github.com/pabl-eks/dictatia/pull/29).
See the [backlog](BACKLOG.md) for acceptance evidence.

## Milestones

| Phase | Objective and business value | Deliverables and dependencies | Main risks | Exit criteria |
|---|---|---|---|---|
| **P0 — Governance alignment** | Establish one consistent source of truth before implementation. | Accepted collaborative ADR; synchronized architecture, specification, README, agent guidance and planning documents. | Agents implementing obsolete per-user isolation; ambiguous approval gates. | Documentation consistently describes the shared workspace, roles, attribution and release boundaries. |
| **MVP-A — Runnable foundation** | Produce a locally runnable and testable system. | .NET 10 API, React/TypeScript/Vite shell, PostgreSQL, Compose, OpenAPI validation, CI, health checks, Problem Details and safe logging. Depends on P0. | Generic foundation work, dependency sprawl and insecure defaults. | A clean checkout starts locally, the web shell reaches the API, PostgreSQL readiness is checked and CI executes real checks. |
| **MVP-B — Identity and shared CRM** | Let a team initialize the CRM and collaborate on shared records. | Bootstrap, sessions, roles, invitations, inbound integration credentials, customer/contact/activity/commitment CRUD, attribution and optimistic concurrency. | Bootstrap races, invite leakage, CSRF, unauthorized administration, credential leakage and lost updates. | Two invited users safely collaborate on the same records; role restrictions, integration permissions and concurrency are tested. |
| **MVP-C — Voice-to-visit and assistant** | Deliver reviewed voice capture, structured queries and an operational mobile home. | Private audio, persistent fake-provider jobs, one later real provider, recoverable proposals and atomic confirmation; independently, bounded natural-language queries, a progressive Home/dashboard and offline capture with later upload. | Lost recordings, private-data leakage, prompt injection, provider cost and duplicate confirmation. | An authenticated owner can recover audio and proposals, review all proposed writes and confirm them once; authorized queries return CRM-backed answers, and locally queued audio remains until server acknowledgement. |
| **MVP-D — Calendar, map and release** | Make captured information operationally useful and self-hostable. | Calendar and map based on existing CRM entities, privacy-conscious geolocation, then MVP-015 in this order: full English/Castilian Spanish localization with a language selector; optional one-time fictional demo dataset; hardened Compose deployment, backups, API example and release E2E flow. Calendar/map do not depend on AI. | Timezone errors, address disclosure, tile terms, incomplete recovery guidance, translation gaps and demo records mixing with real CRM data. | MVP-015 closes with the integrated functional baseline, documented private deployment and accepted pilot evidence. Public release qualification follows separately. |
| **V1 — Practical productivity** | Improve recording, reliability, tasks, integrations, briefing and privacy management. | Robust recorder, hardened jobs, reminders, ICS, optional calendar provider sync, cited briefing, export/erase and retention controls. | OAuth and background-processing scope creep; duplicate jobs or calendar entries. | V1 acceptance scenarios pass, including restart-safe processing and cited briefings. |
| **V2 — Customer intelligence** | Add authorized and evidence-backed intelligence without autonomous writes. | Conditional pgvector retrieval, cited memory, change insights, opportunities, recap, deterministic routes and optional full offline/native evaluation. | Unauthorized retrieval, unsupported claims, embedding migrations and unnecessary complexity. | AI claims are authorized and cited; deterministic features remain deterministic; suggestions require approval. |

## Phase boundaries

### MVP-015 delivery status

- MVP-015.1 Localization is DONE. It provides the English/Spanish interface and transactional email preferences; it does not close the global release gate.
- MVP-015.2 Opt-in demo data is DONE. It is an explicit Admin action and is limited to an empty workspace.
- Merged implementation follow-ups include PR #27 rate-limit hardening and PR #28 localization completion plus the AI Job retry idempotency CI correction. They do not change the MVP-015 slice numbers.
- The approved unnumbered Conversational Home and Login Experience is integrated. Home keeps compact semantic context in authenticated-session memory, supports Visit/Call follow-ups and direct recording with a browser fallback. Login preserves the existing auth lifecycle, rate limits and localization. The [integration closure](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#integration-closure) records the merge, final CI and owner acceptance.
- The owner accepted MVP-015.3 development and the private ARM64 pilot for technical closure. The increment is `DONE` upon merge of [PR #31](https://github.com/pabl-eks/dictatia/pull/31) and `IN_REVIEW` until integration. The [closure assessment](MVP-015.3-RELEASE-READINESS-PLAN.md#8-closure-assessment) records evidence and limits. [First public release preparation](BACKLOG.md#rel-pub-001--first-public-release-preparation) and [operator follow-up](BACKLOG.md#ops-pilot-001--private-pilot-operational-follow-up) are tracked separately.

### MVP essentials

- Single-workspace bootstrap, Admin/Member roles and one-time invitations.
- Shared customers, commercial groups, contacts, activities and commitments with attribution and concurrency.
- Inbound `IntegrationCredential` records with per-credential permissions and one versioned public API used by the PWA and approved external applications.
- Manual entry, basic foreground recording, secure private audio upload, persistent fake-provider AI jobs and one later approved real provider.
- Recoverable private transcripts and editable multi-record proposals; essential ambiguity resolution and explicit, idempotent, PostgreSQL-transactional confirmation into shared CRM records.
- Bounded natural-language queries over authorized structured CRM data, using text or transcribed voice, with visual linked responses; Visit/Call follow-ups use a small, revalidated semantic context and are not persisted.
- Mobile-first Home with a unified assistant, selectable localized examples, conventional CRM navigation, a direct recording shortcut and deterministic operational indicators; Home may start with conventional CRM data before assistant integration.
- Limited offline audio capture in IndexedDB with later manual upload and local deletion only after server acknowledgement; full CRM offline sync is excluded.
- Timeline, internal calendar, map, Compose deployment and MVP-015 pilot verification. Calendar and map remain MVP requirements independent of AI processing.
- MVP-015 completes full EN/ES localization and the opt-in demo data package, then the approved unnumbered experience work; private deployment and backup/restore follow those tasks in MVP-015.3. First public release preparation follows technical closure.

### V1 productivity

- Robust browser recording and durable-job hardening.
- Tasks/reminders, ICS and optional approved calendar-provider integration.
- Cited pre-visit briefing and configurable privacy/export/erase workflows.

### V2 intelligence

- pgvector-backed hybrid retrieval, cited memory and evidence-backed insights.
- Daily recap and deterministic route optimization.
- Full offline CRM synchronization or native packaging only after a separate feasibility decision; bounded audio capture is already part of MVP.

## Dependencies

```text
Completed CRM foundation: MVP-001..009
  -> MVP-009.1 DONE -> MVP-010 DONE (fake-provider jobs)
      -> MVP-011 DONE (real provider) -> MVP-012 DONE (editable proposals and human-confirmed CRM writes)
          -> MVP-012.1 DONE (recording-aware dates and Customer resolution/creation)
  -> MVP-012.2 DONE bounded structured text/voice queries (CRM reads + intent interpretation)
       + MVP-010/011 transcription for real voice queries; no MVP-012.1 dependency
  -> MVP-012.3 DONE progressive Home/dashboard (CRM baseline + 012.2 assistant integration)
  -> MVP-012.4 DONE offline audio capture (Recordings upload, no full Home dependency)
MVP-007 Activities -> MVP-013 DONE calendar
MVP-007 Activities + MVP-005 Customers -> MVP-014 DONE map
All mandatory MVP increments -> MVP-015 global release gate -> V1 -> V2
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
identity. Multiple independent audio clips were delivered in MVP-009.1 and
accepted as `DONE` on 2026-11-01. MVP-010 persistent AI jobs is `DONE` after
its separate global approval. MVP-011 real-provider integration is `DONE` after
human approval, automated verification and one isolated fictional-data OpenAI
functional run. MVP-012 is implemented and `DONE` after human approval and final
automated verification. Its approved semantic extraction v3, deterministic temporal
projection and confirmation receipt changes remain in the same increment.
MVP-012.1 is `DONE` after implementation, automated verification and human-approved closure on 2026-11-15. It adds editable
recording-date defaults and relative-date resolution from per-clip file,
capture and upload timestamps, then a current-system fallback so every new
Activity proposal has a date. Coherent relative/weekday references can resolve
Activity dates; relative Commitment deadlines use the resolved Activity date
as their anchor. Conflicting cues remain visible, and manual choices retain
precedence. The increment also adds private Customer matching
and new-Customer drafts. Customer creation remains part of the explicit atomic
confirmation transaction. Result document v3 reports when unverifiable
extraction items were omitted while preserving transcripts and grounded items;
historical result v1/v2 readers remain supported. Remaining extraction and temporal
suggestion precision limitations were explicitly accepted for closure; further
quality refinements are deferred.

MVP-009.1 - Multiple Audio Clips is `DONE`; its approved baseline is
`docs/planning/MVP-009.1-MULTIPLE-AUDIO-CLIPS.md` and its staged authoritative
OpenAPI contract. The increment adds bounded independent clips under the
existing owner-private `PrivateNote` aggregate, parent-ETag Save/Cancel
semantics, legacy endpoint compatibility and nested playback/download. Its
runtime endpoints, migration and multi-clip frontend editor are implemented in
Slices 1-3; automated release checks, Docker/FFmpeg smoke and user-confirmed
manual browser review completed on 2026-11-01.
Because Dictatia is still in
development, database recreation is allowed and no production backfill or
historical filename recovery is required.

MVP-010 is `DONE`: it provides persistent jobs, narrow
transcription/extraction ports, versioned recoverable results and deterministic
fake providers without depending on the MVP-011 provider choice. MVP-011 is
`DONE`. MVP-012 through MVP-012.4 are also `DONE`.
Owner-private recording jobs require authenticated user ownership; current
application-only integration credentials cannot access them. MVP-011 adds one
approved real provider. MVP-012 delivers private, recoverable proposals and
explicit transactional confirmation for existing Customers only. MVP-012.1
delivers resolution of unknown/ambiguous Customers, optionally creating
them only during human-confirmed transaction, and always proposing an editable
Activity date with coherent relative inference and a current-system fallback.
MVP-012.2 exposes bounded transient text and voice queries, deterministic
authorized CRM reads, typed answers and clarification; it has no persisted chat,
model-generated SQL or CRM writes. MVP-012.3 provides Home with open/overdue
Commitments, recent Activities, current-owner draft proposals and the integrated
query panel. Its assistant UI depends on the MVP-012.2 API/component and is
reviewed in that order. MVP-012.4 provides a bounded owner-specific IndexedDB
queue using the existing upload endpoint; it remains independent of Home. Local
audio is kept after failures, while uncertain retries stop after the existing
seven-day idempotency window. Browser storage eviction and late capture-time
omission remain documented limitations.
MVP-013 and MVP-014 remain independent CRM-based MVP lines; MVP-015 closes the
global MVP only after all required lines have been accepted and validated.

## Release gates

- The authoritative OpenAPI contract is reviewed before endpoint implementation and matches runtime behavior.
- Approved staged contract paths are not considered available until runtime implementation and contract checks reconcile them.
- Active membership, role, integration permission and object access are enforced server-side.
- Success, validation, failure, collaboration, concurrency and abuse paths are tested.
- AI output remains an untrusted draft until an authorized user confirms it.
- Migrations, deployment, backup/restore and manual demonstrations are verified with fictional data.
- Exact commands and results are reported; no unexecuted check is described as passing.

# Dictatia — Architecture

**Status:** Proposed baseline · **Version:** 0.1 · **Last updated:** 2026-10-11
**Audience:** maintainers, contributors and AI coding agents  
**Related:** `README.md`, `SPECS.md`, `AGENTS.md`, `contracts/openapi/dictatia-v1.yaml`

> **Design intent:** An API-first, secure, testable, self-hostable CRM focused on customer visits and voice-assisted capture. Build a **modular monolith** with Clean Architecture dependency rules, pragmatic SOLID, and the smallest operational footprint that meets current requirements.

## 1. Architecture principles

1. **API first, contract first.** Design and review the OpenAPI 3.1 contract before endpoint implementation. The PWA and external clients use the same secured API; no browser-to-database shortcuts.
2. **Modular monolith.** Deploy one backend application initially; separate business capabilities by module, not by distributed infrastructure.
3. **Clean Architecture.** Business rules do not depend on HTTP, EF Core, database vendors, storage or AI SDKs. Dependency direction points inward.
4. **Pragmatic SOLID.** Introduce interfaces for meaningful external boundaries and proven variation; do not wrap every class in an interface or introduce generic repositories by default.
5. **Secure by design.** Enforce authentication, object-level authorization, least privilege, bounded inputs, privacy controls and safe AI workflows.
6. **AI assists; people approve.** AI-generated interpretations are untrusted drafts. Only explicit user confirmation persists suggested business changes.
7. **Test each vertical slice.** Ship behavior, authorization checks, failure-path tests, documentation and migrations together.
8. **Operational simplicity.** Docker Compose first; no Kubernetes, microservices, service bus or distributed cache for the MVP.

## 2. Scope and evolution

| Area | MVP | V1 | V2 |
|---|---|---|---|
| CRM | Shared customers, contacts, visits, calls and commitments for one collaborative workspace | Improved workflows and reminders | Intelligent commercial insights |
| AI | Dictation/upload, persistent processing, private recoverable proposals, explicit confirmation and bounded structured CRM queries | Visit preparation and advanced job hardening | Semantic memory, RAG, evolution and opportunity detection |
| UI | Responsive React PWA, unified text/voice assistant, progressive mobile Home/dashboard and limited offline audio capture | Enhanced mobile recording and privacy controls | Full offline/native evaluation and advanced assistant UX |
| API | Versioned REST, OpenAPI, inbound integration credentials with per-credential permissions | Webhooks and calendar connectors | Third-party OAuth/OIDC if justified |
| Hosting | Single-instance Docker Compose | Optional dedicated worker | Scale components only when measured |

Out of scope for MVP: multi-tenant SaaS, offline bidirectional sync, custom identity provider, event bus, GraphQL, native mobile app, autonomous AI writes, and Kubernetes deployment.

## 3. System context

```mermaid
flowchart LR
  U[Admin and Members] --> PWA[React PWA]
  E[External integrations] --> API[ASP.NET Core API /api/v1]
  PWA --> API
  API --> PG[(PostgreSQL)]
  API --> FS[(Private audio storage)]
  API --> JOB[Persistent AI jobs]
  JOB --> AI[AI provider adapters]
  AI --> EXT[External AI APIs or local services]
  API --> MAP[Map tiles/geocoding provider]
```

The browser calls the API for all business operations. Each deployment contains one shared CRM workspace: active Members collaborate on business records, while Admin-only operations remain restricted server-side except for explicit resource-level decisions. MVP-005.1 defines a narrow exception for physical address deletion, approved MVP-005.2 defines a shared commercial-group exception, and approved MVP-006 defines a shared-contact exception: active Members and the owning `customers.write`/`contacts.write` integrations may perform those mutations when ETag, object-authorization, CSRF and protected-reference checks pass. Customer deletion remains Admin-only and is additionally restricted while contacts exist; other protected business-entity deletion remains Admin-only unless its owning increment records an exception. Mapping libraries may request public map tiles directly, subject to provider policies. The user-approved Geoapify address-suggestion flow sends only user-entered address text and country code from the API server; it never sends customer names, notes, CRM identifiers or other records. Suggestions remain optional, require explicit user selection, are not logged or cached by Dictatia, and do not replace manual entry. Geoapify credentials stay server-side. Integrations never access the database directly.

## 4. Technology decisions

| Concern | Initial choice | Rationale |
|---|---|---|
| Backend | ASP.NET Core 10 | Modern .NET, built-in security and observability |
| Frontend | React + TypeScript + Vite | Mobile-first PWA and broad ecosystem |
| Data | PostgreSQL + EF Core/Npgsql | Reliable relational persistence and migrations |
| Vector search | pgvector **when V2 requires it** | Avoid extra database; no premature embedding pipeline |
| Maps | Leaflet + optional tiles; server-side Geoapify address suggestions | Portable map UI; isolate external address processing and respect provider limits |
| Calendar | Internal calendar UI | External sync deferred to V1 |
| Audio | Private mounted filesystem | Minimal deployment; abstract storage only when needed |
| Background jobs | PostgreSQL-backed job state + hosted worker | Durable recovery without a broker |
| AI | Replaceable STT and LLM adapters | BYOK and optional local processing |
| Deployment | Docker Compose | Self-hosting with minimal operational burden |
| API contract | OpenAPI 3.1 | Stable machine-readable integration surface |

Avoid binding business entities to EF Core types, HTTP request DTOs or provider-specific AI response objects.

## 5. Logical modules and ownership

| Module | Owns | May call |
|---|---|---|
| Identity | Singleton instance, accounts, memberships, roles, administrative invitations, OTP challenges, password-recovery challenges, sessions, technical integrations, integration credentials and email-delivery ports | Shared security primitives |
| Customers | Customer profiles, addresses and commercial groups | None for core rules |
| Contacts | Contacts and customer association | Customers public application contracts |
| Activities | Planned/completed visits, calls, emails, meetings and messages, timeline | Customers, Contacts contracts |
| Commitments | Actions and completion state | Activities contracts |
| Recordings | `PrivateNote` aggregate, private audio metadata and storage lifecycle | Customers application contract |
| AI Processing (MVP-010 `DONE`) | Owner-private job persistence, create/read/list/retry API, PostgreSQL-backed worker, leases, bounded retries and versioned derived results | Recordings application contract for source ownership and clip selection |
| Assistant Queries (MVP-012.2) | Bounded query-intent interpretation and transient text/voice request/response; no conversation or CRM persistence | Customers, Activities and Commitments read services; AI Processing transient transcription adapter |
| Calendar/Maps | Read models and scheduling views | Activities and Customers contracts |

**Module rules:**

- Each module owns its tables, migrations and business invariants. Other modules must not query or update those tables directly through another module's `DbContext`.
- Business records belong to the shared workspace rather than to their creators. Store creator, modifier, responsible and confirming-user attribution where applicable; assignment does not grant exclusive visibility.
- Prefer in-process application contracts (commands/queries or narrow services) for cross-module use; direct domain-object references across modules are forbidden.
- Cross-module workflows may be coordinated in the application layer. Use one local transaction where feasible; otherwise model explicit intermediate states and retries.
- No distributed events infrastructure in MVP. Introduce durable outbox/webhooks only when V1 integration requirements warrant it.
- Keep read projections simple. Avoid cross-module SQL joins in business logic; add a documented read model if performance demands it.

Shared operation idempotency is a technical application capability with a
single scoped store. The existing PostgreSQL table keeps its physical name and
schema. Coordinators share the scoped context and transaction with module-owned
operations. Their internal results contain identifiers and explicit outcomes.
Identity owns the membership lock used for guarded AI job updates and the
ASP.NET Identity persistence model. [ADR-011](docs/adr/ADR-011-shared-idempotency-and-transaction-participation.md)
records the lock order and replay guarantees.

## 6. Clean Architecture inside each module

```text
Module/
  Domain/             Entities, value objects, invariants, domain events only if needed
  Application/        Use cases, ports for external dependencies, validation
  Infrastructure/     EF mappings, persistence, providers, file adapters
  Api/                Endpoint registration, request/response mapping
```

Dependency direction:

```text
Api ----------> Application ----------> Domain
Infrastructure --> Application --------> Domain
Composition root wires interfaces to implementations
```

- Domain has no dependency on EF Core, ASP.NET Core, HTTP, provider SDKs or frontend code.
- Application owns use-case orchestration and abstractions for outbound dependencies.
- Infrastructure implements persistence, file and AI adapters.
- API translates transport DTOs and authorization context into use-case calls; it does not contain business decisions.
- An application service may use EF Core directly **only** when the agreed module boundaries and testability remain intact; avoid creating repository wrappers solely for stylistic purity. If strict dependency isolation is needed, expose narrow ports rather than leaking EF types inward.

### Proposed repository structure

```text
dictatia/
  README.md
  SPECS.md
  ARCHITECTURE.md
  AGENTS.md
  contracts/
    openapi/dictatia-v1.yaml
  src/
    backend/
      Dictatia.Api/                  # Host, composition root, middleware
      Dictatia.Modules/              # Module folders; one project initially
      Dictatia.Infrastructure/       # Shared technical adapters if truly shared
    frontend/                        # React PWA
  tests/
    Dictatia.UnitTests/
    Dictatia.IntegrationTests/
    Dictatia.ContractTests/
  deploy/
    compose.yaml
  .github/workflows/
  .agents/skills/
```

**Project-count rule:** Start with a small number of .NET projects. Split a module into separate assemblies only when actual coupling, independent release needs or enforcement justify it. Folder boundaries plus architecture tests can be sufficient initially.

### Frontend application structure

The React PWA keeps one authenticated application shell in
`src/frontend/src/App.tsx`. The shell owns responsive sidebar/header navigation,
browser History API routing and the in-memory authenticated session; it does not
persist credentials or CRM drafts in browser storage. The Customers area is
available to every active member at `/customers`, `/customers/new` and
`/customers/{customerId}`. Customer detail uses General and Addresses tabs while
preserving the API's ETag, `If-Match`, CSRF and idempotency requirements.

MVP-012.3 will add a mobile-first Home progressively: conventional authorized
CRM indicators and navigation may arrive before assistant entry, pending
proposals and linked answers. MVP-012.4 makes a narrow exception to browser
storage rules for owner-associated, bounded *pending captured audio* in
IndexedDB. It does not cache server audio, private-note content, credentials
or CRM drafts. Upload is user initiated when connectivity returns; a local
recording is removed only after the server acknowledges durable receipt. An
uncertain upload reuses the original request and idempotency key for seven days;
after that the audio remains local and resend is blocked to avoid duplicates.
The existing recording timestamp validation may omit the capture date after an
offline delay, which the UI discloses. Browser storage can be evicted and cannot
guarantee preservation. Owner-ID partitioning is not cryptographic isolation
from another person with access to the same browser profile or developer tools;
the UI explains this and provides explicit local deletion.
The app shell must already be loaded to capture while offline; no offline
cold-start or browser background synchronization guarantee is provided.

Active Admin members see an Administration submenu with separate
`/admin/users`, `/admin/invitations` and `/admin/integrations` pages. The frontend
only hides or reveals navigation based on the server-provided role; all
authentication, membership, role, scope and object authorization remains
server-side. MVP-005.2 Slices 1-4 add the Customers-owned
`/api/v1/commercial-groups` lifecycle, Customer assignment/filter API and the
`/commercial-groups` PWA view for active Admins and Members. MVP-006 adds the
Contacts-owned nested customer/contact contract and Contacts tab while
reusing the existing PWA controls, navigation guards and API client patterns.
No new UI framework or client-side business API is introduced.

MVP-007 adds an Activities module for shared manual `VISIT`, `CALL`, `EMAIL`,
`MEETING` and `MESSAGE` records. Activities own their table and the
`ActivityContact` join table;
Customer and Contact existence and object authorization are accessed through
narrow application contracts rather than another module's `DbSet`. Each
Activity has exactly one immutable, non-null Customer, a required trimmed Title (maximum 200
characters), optional Contacts from that Customer, attribution, an optional
responsible member and an opaque concurrency token. Historical responsible
references are resolved to display labels through a least-privilege lookup;
unresolved labels never expose UUIDs. Commercial Group scope is resolved through the current Customer
membership; no Activity-to-Group foreign key is introduced.

Customers owns the timeline's existence lookup and Commercial Group membership
projection. The projection exposes only customer IDs from the same scoped LINQ
provider. Activities composes those IDs into its timeline filter, so PostgreSQL
filters, sorts and applies the cursor limit in one command for the group page.
Identity owns active-member validation and locks and historical user display-name
lookups used by Activities and Commitments.

The runtime API has a read-only global activity query plus nested Customer CRUD
routes for the implemented MVP-007 subset. `activities.read` and `activities.write` are independent integration
permissions; `activities.write` covers create, update and delete, while cookie
mutations retain CSRF and Activity PATCH/DELETE retain strong ETags. The PWA
reuses one timeline component for global, Group and Customer scopes, with
independent Upcoming/History opaque keyset-cursor loading. `customerId` and
`commercialGroupId` are mutually exclusive scope selectors. A protected
`timelineReference` fixes `asOfUtc` across both sections for the normalized
scope/filter set for 30 minutes; each section's cursor also carries that
reference and its last ordering key. Cursor/reference conflicts are `400`,
while invalid or expired references are generic `422` validation problems.
Customer/Contact deletion protections use stable 409 reference-conflict codes.
No Activity-to-Group foreign key, generic pagination framework or background
worker is added. The Activities PWA uses one shared timeline component for
global, Group and Customer contexts, strict creation navigation locks,
different dirty-edit confirmation, an accessible searchable-combobox pattern
and the narrow `GET /api/v1/users/active` catalogue for responsible-user
selection. MVP-007 is implemented and accepted at `9e6f7e9`; its final
contract/runtime reconciliation and automated release checks passed. Browser
visual review remains a documented non-blocking manual follow-up.

MVP-007.1 is an optional AI-summary increment. Slices 1-3 implement an
Activities application use case behind the narrow `IActivitySummaryGenerator`
port and a safe unavailable default; it exposes the non-persisted
`POST /api/v1/ai/activity-summary` operation, the optional-length request and a
non-secret capability read, backed by an `IHttpClientFactory` OpenAI Responses
API adapter in Activities/Infrastructure. No AI SDK, migration or persistence
is included. The domain must not depend on provider response types. The
proposal is returned as untrusted data and will be persisted only when an
authorized human accepts it through the existing Activity POST/PATCH and ETag
flow. AI remains disabled by default, provider input is minimized to approved
Activity Notes/context, and integration credentials cannot confirm AI output.
The Activity form now owns the explicit preview/acceptance flow. Slice 4
automated hardening, runtime OpenAPI parity, Docker-backed integration and
manual real-provider validation were completed and human-approved.
The approved policy permits current unsaved Notes, including new Activities,
through an independent proposal endpoint; only the normal Activity POST/PATCH
persists accepted text. Cookie calls retain CSRF and Bearer calls use the
existing `activities.write` permission. Provider deployment parameters remain
implementation details.

MVP-008 adds the approved Commitments vertical slice. The Commitments module
owns a shared Commitment table and application use-cases, and depends only on
narrow Activities, Customers and Identity application contracts. A Commitment
has a required description/category/responsible member, optional calendar due
date and immutable Activity/Customer references; an Activity-linked Commitment
must carry the same Customer as its Activity. PostgreSQL enforces this with the
composite `(ActivityId, CustomerId)` foreign key and
`CHECK (ActivityId IS NULL OR CustomerId IS NOT NULL)`; an incremental migration
fails clearly on legacy inconsistent rows. No module reaches into another
module's `DbSet`. Status is `OPEN`, `COMPLETED` or `CANCELLED`, with one-way
terminal transitions. An Admin may physically delete a Commitment in any status
through the versioned API; this operation requires CSRF and a current ETag, and
Bearer integrations cannot perform it. `commitments.read` and
`commitments.write` are independent Bearer permissions; cookie mutations retain
CSRF, and PATCH uses strong ETags. Creation reuses the existing seven-day,
actor-isolated idempotency canonicalization. Restrictive foreign keys and
transactional checks protect Customer/Activity deletion and same-customer
references under concurrency; no trigger, worker, repository, mediator or
new workspace infrastructure is introduced. Slice 1 implements the reviewed
`/api/v1/commitments` contract and its additive persistence migration. Its
runtime enum serialization, PostgreSQL/Testcontainers FK and concurrency
checks, unit/contract tests and build validation pass. Slice 2 integrates
Commitments into the Activity detail context with filtered pagination,
Activity-derived references, ETag/idempotency handling and frontend
regressions. Slice 3 adds the independent Commitments workspace, bounded
server-side filters/pagination, reference-label loading, local-calendar due
date presentation and the central dirty-navigation guard. The guard tracks
actual Commitment draft changes separately from pending writes, and Activity
selector searches use one state-driven trigger per Customer selection. The complete
increment is implemented and release-validated; no dashboard or new
infrastructure was introduced.

MVP-008.1 reuses the Commitments workspace and Activity commitment section for
global, Customer-detail and Activity-detail entry points. Customer-dependent
Activity selectors use the existing Activities application contract with a
bounded `q` search and protected cursor filter binding; no module reaches into
another module's DbSet and no new persistence is introduced.

### MVP-009 private notes (Slices 1-3 implemented; DONE)

MVP-009 keeps private note ownership in the Recordings module rather than
introducing a parallel Notes module. `PrivateNote` is the primary aggregate and
may contain text, optional associated audio or both; its owner is an
authenticated user identity, never a client-supplied actor. Every query and
mutation checks active membership and the owner, so an Admin cannot bypass
another user's privacy. A narrow Customers application contract validates an
optional owner-editable Customer reference; a Customer with a note is protected by
the `customer_has_private_notes` conflict and no Activity or Commitment
relationship is added.

The PostgreSQL implementation stores bounded text and audio metadata, ownership,
optional Customer association and an opaque concurrency token. The migrations
are additive: Slice 1 creates `PrivateNotes`, and
`20261023192143_PrivateNoteAudioStorage` adds only the four nullable audio
columns. Audio bytes stay outside the webroot in a persistent Compose volume,
with streamed temporary uploads, actual-container validation, atomic
move/metadata commit and bounded reconciliation of failures. Physical paths
and storage keys never appear in the API. Active deletion covers metadata and
bytes, while operator backup retention is documented separately.
No external object store, distributed transaction, worker, event bus, generic
repository or new workspace infrastructure is introduced.

Cookie mutations use CSRF. The approved Bearer `private-notes.read` and
`private-notes.write` permissions are independent, but app-only technical
integration credentials are denied because they do not identify a user;
scopes never bypass owner authorization. The approved multipart atomic create,
non-replacement audio subresource, seven-day idempotency, 10-minute/25-MiB
limits and MP3/WAV/M4A/WebM-Opus validation are implemented. Original audio
remains stored without transcoding; an owner-authorized `format=mp3` download
performs a bounded local FFmpeg conversion into a temporary file and deletes it
when the response stream closes. The PWA reuses
the existing server-state cache with owner/session/query-key isolation and
background revalidation; audio binaries are never put in that cache or browser
storage. ADR-006 records the accepted design. Slice 1 text and Slice 2 audio
paths are runtime available; Slice 3 hardening verifies runtime OpenAPI parity,
Docker-backed PostgreSQL, real FFmpeg conversion, private-volume persistence
and cleanup through `deploy/mvp009-audio-smoke.ps1`. The edit form defers
persisted-audio deletion into the owner ETag-protected PATCH (`removeAudio: true`),
committing PostgreSQL metadata before best-effort physical cleanup; failed
cleanup is handled by the existing bounded reconciliation path and never
restores API-visible audio. Human review approved the implementation and PR #17
merged it at `c0d52fc`; MVP-009 is `DONE`. Multiple independent audio clips
were delivered by MVP-009.1, which is now `DONE`, and are not part of this
increment.

MVP-009.1 is `DONE`; Slices 1-3 implement the approved persistence, API and
frontend editor, and Slice 4 release acceptance is complete. Recordings remains the owner of the `PrivateNote` aggregate and
the `PrivateNoteAudioClip` child table. Parent-ETag multipart Save/Cancel
semantics and the existing private-volume, validation, conversion and
reconciliation boundaries remain authoritative. Clip metadata is embedded in
the note representation and clip bytes use a nested owner-authorized download
route; no clip-level authorization, generic attachment subsystem, worker or
external object store is introduced. The implementation uses an additive EF
Core schema-evolution migration and may recreate development databases because
there are no production installations or historical data requiring backfill.

All entity creation and editing forms use the shared `EntityFormDialog` pattern
unless an explicit architectural exception is documented. The dialog provides
the common centered overlay, responsive `sm`/`md`/`lg` sizing, body scroll lock,
internal scrolling with visible actions, initial-focus and focus-trap behavior,
focus restoration and Escape handling. `ConfirmationDialog` is layered above
it for dirty-edit decisions. Creation forms use the strict navigation lock;
clean edits may close, dirty edits require the central discard confirmation,
and pending mutations block close and navigation. The component contains no
entity-specific business logic and is reused by Customers, Addresses,
Contacts, Activities and Commercial Groups.

## 7. API-first contract

**Source of truth:** `contracts/openapi/dictatia-v1.yaml`. Keep generated runtime OpenAPI aligned with it through automated checks.

- Base path: `/api/v1`.
- Current resources include `/customers`, `/commercial-groups`, `/contacts`, `/activities`, `/commitments`, `/private-notes`, `/private-notes/{id}/audio`, `/private-notes/{id}/audio-clips/{clipId}/audio` and `/ai-jobs`. Proposal, structured-query, dashboard, calendar and map paths are planned only; their final paths and permissions require incremental OpenAPI review before implementation.
- Use stable opaque identifiers; never rely on sequential IDs for authorization.
- UTC ISO 8601 timestamps on the wire; client displays user timezone. Relative AI dates use activity date + explicit locale/timezone.
- List responses support documented pagination, stable ordering and allowlisted filters/sorts. Set bounded page sizes.
- Errors use `application/problem+json` (RFC 9457) with stable codes, field errors and correlation ID; no internal stack traces.
- POST creation returns `201 Created` + `Location`; long-running processing returns `202 Accepted` + job location.
- `Idempotency-Key` on retry-sensitive operations; scope keys to authenticated principal, operation and request fingerprint, with bounded retention.
- Use ETag/If-Match or a version field where concurrent edits could lose changes.
- Maintain backwards compatibility within v1. Document deprecations and migration paths; introduce `/api/v2` for breaking changes.
- Publish machine-readable schema and integration examples. Swagger UI exposure in production is configurable; the schema remains distributable.

### Authentication and authorization

- Browser: secure server-managed session or equivalent proven authentication mechanism; prefer HttpOnly, Secure and SameSite cookies with CSRF protection for state-changing requests.
- External integrations: Admin-managed `Integration` identities with one or more independent `IntegrationCredential` records, displayed once, stored as hashes, revocable and expiring; use `Authorization: Bearer` over HTTPS. Credentials expire after a required lifetime of 1 to 1,825 days, defaulting to 365 days, and the lifetime is immutable after creation.
- Check active workspace membership, **role**, integration credential **permission** and resource access on every protected endpoint and ID-based lookup, including nested resources, downloads and AI jobs. Resource-specific permissions are introduced with the resource increment that owns the endpoint.
- Members may create and update shared CRM data. Physical deletion of customers and other protected business entities, user administration and instance settings are Admin-only except for the explicit Customers-module address, commercial-group and Contact exceptions. Commercial-group reads require `customers.read`; group mutations and customer assignment require `customers.write`; Contact reads require `contacts.read`, while Contact mutations require `contacts.write`; the staged Activities contract introduces independent `activities.read` and `activities.write`, with `activities.write` covering create/update/delete. Each read/write pair remains independent and groups/contacts/activities are not authorization boundaries. Cookie mutations require CSRF, and customer/group/contact/activity edits and deletes use strong ETags. MVP-005.2 Slices 1-4 backend and PWA paths are implemented, approved and merged through GitHub PR #12 at commit `a49d596`; MVP-005.2 is `DONE`. MVP-006 contract decisions, implementation, runtime reconciliation, release validation and human approval are complete; the increment is `DONE` at merged commit `99216f9`.
- Integration and credential management endpoints require an active Admin cookie session and CSRF protection. Bearer credentials cannot manage credentials, invoke interactive-only operations or confirm AI-proposed changes. Integration and credential creation are idempotent within the authenticated Admin/operation/integration scope and a replay never re-exposes a secret; operational replacement is create, configure and revoke, with no rotation endpoint. Repeated revocation or deactivation is successful without a further mutation; `409 Conflict` is reserved for real conflicts.
- Authentication selection gives precedence to an `Authorization` header. An invalid or malformed Bearer credential fails rather than falling back to a valid browser cookie. Deactivating an integration invalidates all of its credentials immediately; the creating Admin is audit metadata and not an authentication dependency.
- MVP-004 exposes only `integration.self.read` through `GET /api/v1/integrations/self`; CRM permissions are introduced by their resource-owning increments. Rate limit technical use at 60 requests per minute per credential and 120 per source IP, and management at 60 operations per Admin and 200 per source IP per fifteen-minute window, with malformed/unknown Bearer attempts charged only to the IP bucket. Cap request sizes and enforce per-user quotas for expensive AI operations.
- Restrict CORS to explicit origins; CORS is not an authorization mechanism.

### Administrative invitations and email OTP

- Identity owns `Invitation` and `OtpChallenge`; no other module may query or update these tables directly.
- An invitation is an administrative authorization for a normalized email address. It does not contain a bearer token and is not represented by a personalized bearer URL. Invitation notifications may carry a non-secret navigation hint in the URL fragment to select the registration form and pre-fill the invited email; the server still requires the normal OTP flow.
- The normal application URL starts an anonymous, CSRF-protected OTP request flow. Public responses remain generic for unknown, expired, revoked, consumed and existing-user addresses.
- `Invitation.ExpiresAtUtc` is fixed when the invitation is created from the per-instance `InvitationOptions.LifetimeDays` value (default 30, range 1..365). Public invitation state is derived from expiration, revocation, consumption and a transactional closure marker; no periodic expiration job is required.
- `OtpChallenge` is a separate lifecycle entity. It stores only an HMAC digest protected by a per-instance secret, expires after `EmailVerificationOptions.CodeLifetimeMinutes` (default 15), permits at most `MaxAttempts` failed verifications (default 5), and enforces a minimum request interval of 60 seconds per normalized email. OTP requests are limited to 20 per email and 60 per source IP in fifteen minutes; the per-code failed-attempt cap remains five. Challenge state is derived from timestamps, counters and delivery markers rather than a persisted status enum.
- Typed options are bound and validated at startup: `Invitations__LifetimeDays` (`1..365`, default `30`), `EmailVerification__CodeLifetimeMinutes` (`1..60`, default `15`), `EmailVerification__MaxAttempts` (`1..10`, default `5`) and `EmailVerification__MinimumRequestIntervalSeconds` (`1..3600`, default `60`). Compose may map these names from `DICTATIA_*` variables or secret-mounted deployment values.
- A new OTP request supersedes the previous challenge. Partial unique indexes and a normalized-email concurrency lock ensure one open invitation per normalized email and one active OTP per invitation; expired or revoked invitations can be replaced without deleting audit rows.
- `IEmailSender` is an application port. Infrastructure provides the MailKit SMTP adapter. The adapter accepts validated `Smtp__Enabled`, `Smtp__Host`, `Smtp__Port`, `Smtp__SecurityMode`, `Smtp__Username`, `Smtp__Password`, `Email__FromAddress`, `Email__FromName` and `PublicAppUrl` configuration and never logs credentials, OTPs or full message content. SMTP failure marks the challenge unusable with bounded delivery markers; MVP does not add an outbox or periodic retry process.
- OTP verification, user creation, active `MEMBER` membership creation and invitation consumption execute in one PostgreSQL transaction. Concurrent submissions must produce at most one account and membership.
- Administrative invitation and user-state operations require an active `ADMIN` membership and CSRF protection for browser writes. Membership deactivation and reactivation rotate the Identity security stamp to invalidate older sessions; active membership is revalidated on every protected request.

### Password lifecycle and account recovery (MVP-003.1)

- Identity owns `PasswordRecoveryChallenge` separately from invitation `OtpChallenge`. The recovery challenge stores only a purpose-bound HMAC digest, UTC lifecycle timestamps, bounded attempt/delivery metadata and concurrency state.
- Password recovery uses a six-digit SMTP OTP on the normal application URL. No personalized link or secret token is placed in a URL, referrer, log or API response. Recovery-code requests are limited to 20 per email and 60 per source IP in fifteen minutes, with the existing 60-second per-email interval; verification attempts remain capped per challenge.
- Syntactically valid requests return the exact generic `202 Accepted` response when within the applicable interval and quotas. Exhausted IP/email buckets return the same `429`/`rate_limited`/bounded `Retry-After` semantics for active, inactive and unknown emails.
- Confirmation does not require `Idempotency-Key`. A normalized-email/advisory lock, PostgreSQL row lock, one-active-challenge constraint and consumed timestamp provide single-use behavior. Failed attempts commit atomically; successful password, security-stamp and challenge-consumption changes share one transaction.
- The crypto component may be generalized only enough to add purpose separation while preserving pending invitation OTP verification and the persisted Data Protection-protected HMAC key.
- All authenticated cookie requests use centralized security-stamp and active-membership validation. Password reset, password change, membership deactivation and membership reactivation reject older tickets. Successful reset or change does not automatically sign the user in.
- Authenticated password change requires the current password. Disabled users, pending invitations and an uninitialized instance cannot use recovery. No post-change notification, outbox, worker, MFA, OAuth/OIDC or advanced session-management UI is introduced.

### Future integrations

V1 may introduce signed webhooks with event IDs, retry policy, delivery logs and an outbox. Calendar sync must define directionality, deduplication, timezone handling and conflict resolution. OAuth 2.0/OIDC for third-party applications is a V2 decision; do not build an authorization server prematurely.

## 8. Voice and AI processing

The following is the approved MVP flow, delivered incrementally. MVP-009 owns
private notes and clips. MVP-010 is `DONE`: AI Processing persists
owner-private jobs, exposes create/read/list/retry operations, and runs the
PostgreSQL-backed fake-provider worker with leases, bounded retries and
versioned results. AI Processing owns jobs and private outputs, while the CRM
modules remain authoritative for shared business records.

```mermaid
sequenceDiagram
  participant C as Client
  participant A as API
  participant S as Private storage
  participant W as Worker
  participant M as STT/LLM
  C->>A: Upload recording (authenticated)
  A->>A: Validate limits, membership, authorization and media
  A->>S: Store private audio
  A-->>C: 201 private note with clip IDs
  C->>A: Create job (owner-private note + ordered clip IDs)
  A->>A: Validate owner and persist PENDING job
  A-->>C: 202 + Location
  W->>A: Claim durable job
  W->>S: Read authorized source through Recordings boundary
  W->>M: Transcribe and extract with narrow ports
  M-->>W: Transcript + structured candidate
  W->>A: Validate schema; persist versioned result
  C->>A: Read job and private proposal; correct/discard items
  A-->>C: One final review with shared-data disclosure
  C->>A: Explicitly confirm edited proposal
  A->>A: Reauthorize and commit selected Customer/Activity/Commitments in one PostgreSQL transaction
  A-->>C: Idempotent confirmed result
```

Structured questions use `POST /api/v1/assistant/queries` or the transient
`/voice` operation. Only a bounded intent and parameters reach the application;
validated parameters enter ordinary authorized CRM query services or narrow
aggregate reads, and the API returns deterministic facts and typed links. Date
phrases resolve to bounded local calendar ranges before the corresponding
Commitment due-date or Activity start-date query. An ambiguous or unsupported
date reference asks for clarification rather than dropping the filter. First-
party summaries and metadata use the selected typed UI locale; CRM titles and
other stored/user-entered values retain their source language. Voice reuses the
existing transcription adapter without creating a Private Note or AI Job.
Responses are uncached and are not persisted. An ambiguous intent or Customer
match asks for clarification. A record instruction opens the existing Private
Notes review workflow and cannot write directly. MVP-012.2 does not depend on
AI-assisted Customer creation. Calendar and map read the existing CRM modules
and have no AI-processing dependency.

### AI boundaries

- `ITranscriptionService` and `IVisitExtractionService` are meaningful provider interfaces; avoid a single universal `IAIProvider` abstraction that hides incompatible capabilities.
- MVP-010 persists exact owner-private source clip UUIDs and a source fingerprint, validates the active owner through Recordings, and exposes create/read/list/retry operations. Its deterministic fake providers, PostgreSQL leases, heartbeat, restart recovery and versioned partial results are complete. The API-hosted worker may process an authorized persisted job after the initiating user's session ends; it rechecks active membership and source ownership before processing but does not impersonate the user or obtain a delegated token. External reads/retries still require current active membership and owner authorization. App-only technical integration credentials have no owner identity and cannot access these jobs.
- MVP-011 adds one approved real provider with server-held installation credentials and basic rate, time, concurrency and cost bounds. Provider selection is not a dependency of MVP-010.
- Model output is **untrusted input**: schema-validate, limit lengths, normalize enums, verify referenced customer/contact IDs against authorized data, and treat quoted speech as data rather than instructions.
- MVP-012/012.1 persist owner-private proposals separately from confirmed records. A proposal may contain an existing or new Customer, visit/Activity, summary and associated Commitments, with corrections, discards, evidence and versioned state. Resolve essential ambiguity once and preserve edits after failures. A small application coordinator reuses owning-module rules, reauthorizes references and atomically writes all selected CRM records and the confirmation result in one PostgreSQL transaction with version/idempotency protection. Existing independent `CreateAsync` transactions cannot simply be chained to claim atomicity. No generic workflow or dynamic-form engine is needed.
- Do not auto-create commitments, opportunities or follow-up visits before explicit confirmation. Record uncertainty and source excerpts; never fabricate missing information.
- Track provider/model, prompt version, schema version, processing time and non-sensitive diagnostics. Do not log raw recordings, secrets or full transcripts by default.
- Define only the job states needed by each approved increment; track attempts, lease/heartbeat, retryability and safe deduplication. Advanced cancellation and cleanup remain V1.
- Handle process crashes, provider timeouts and bounded retries without duplicating results or business entities. Confirmation is a separate authenticated operation.
- Preserve manual entry if AI services are unavailable.
- For RAG (V2), apply membership/role authorization **before** retrieval results reach the model; return links/citations to original activities. SQL remains authoritative for exact dates, counts and statuses.

## 9. Data architecture

- PostgreSQL is the source of truth. Start with one database and module-specific schemas or clear table ownership; avoid separate databases per module.
- Use EF Core migrations committed to source control; test forward migrations and backup/restore.
- MVP-005.1 customer search migrations create PostgreSQL `pg_trgm` and `unaccent`
  idempotently before dependent indexes. Restricted database operators may
  pre-provision them, but the migration must fail clearly when either extension
  is unavailable rather than silently degrading search.
- MVP-005.2 Commercial Groups are Customers-module tables with a unique
  normalized name and a scoped creation-idempotency table. Slice 1 owns the
  group lifecycle migration; Slice 2 adds the nullable customer foreign key and
  index in a separate additive migration with restrict/no-action deletion.
  Assignment locks the target group before the customer mutation, while the
  PostgreSQL FK remains the final integrity authority for delete races.
- MVP-006 Contacts are Contacts-module records with one required immutable
  Customer association, a restrictive/no-action customer reference, UUID and
  opaque concurrency token, existing actor attribution and a seven-day scoped
  creation idempotency record reused through the existing cleanup mechanism.
  Contact deletion is physical and permitted to Admins, Members and
  `contacts.write` integrations; Customer deletion is rejected while Contacts
  exist. No unique index is created for contact names, email or phone.
- Store one singleton Instance record and user memberships; do not add a speculative WorkspaceId to every business table. Enforce active membership, role and integration permission in application authorization. Integration credentials belong to technical identities, not to ASP.NET Identity users; persist only hashes, immutable 1..1,825-day expiration metadata and scoped creation-idempotency data. Do not persist rotation lineage or LastUsedAtUtc for MVP-004.
- Shared business records store creator/modifier attribution and, where applicable, responsible or confirming users. Use optimistic concurrency where collaborative edits could otherwise be lost.
- Store files outside the web root with generated storage keys, strict access control and authenticated download endpoints. Keep audio metadata in PostgreSQL.
- Preserve the existing stage/finalize/metadata-commit/reconcile protocol for file-versus-database inconsistencies; do not claim a distributed transaction. Retain owner-private source audio by default until manual deletion. Define behavior for source deletion during processing, private transcripts/jobs/proposals and confirmed CRM references without leaving dangling file references. Full retention/export/erasure controls remain later work.
- Separate original transcription, AI-generated draft, user edits and confirmed business records; keep enough provenance for traceability without retaining unnecessary sensitive content.
- Keep `creationOrigin` as a read-only, non-sensitive creation-path marker on Activities, Commitments and Customers. `STANDARD` is the default; `HUMAN_CONFIRMED_AI_PROPOSAL` is set only by a human-confirmed proposal transaction. Never expose private AI Job, proposal, note, recording or evidence identifiers through shared CRM records.
- Implement the MVP's manual deletion and private-content lifecycle; advanced configurable retention/export/erasure workflows and embeddings are deferred. Disclose provider-side retention before MVP-011 real processing.
- Introduce pgvector and embedding versioning only with V2 semantic-search requirements. Index authorization-relevant and retrieval filters.

## 10. Security and privacy baseline

Security review uses OWASP Top 10 for web risks, OWASP API Security Top 10 for APIs, and relevant OWASP LLM guidance for prompt injection and unsafe output handling. These are design checklists, **not** claims of certification.

| Threat | Baseline control |
|---|---|
| Broken access control / BOLA | Server-side membership, role, integration-permission and object-access checks on every protected resource |
| Injection | Parameterized EF queries, validated inputs, safe prompt boundaries |
| Authentication failures | Proven identity components, secure cookies and credential handling, rate limits |
| Sensitive data exposure | HTTPS, private storage, secrets outside repo, safe logs |
| SSRF | Do not fetch arbitrary user URLs; allowlist any future remote imports |
| Unsafe uploads | Media sniffing, size/duration caps, decoding limits, isolated processing |
| AI prompt injection | Treat transcripts as untrusted, no direct tool execution or writes |
| Excessive consumption | Upload limits, concurrency limits, quotas, timeouts, cancellation |
| Supply-chain issues | Lockfiles, dependency scanning, image scanning, pinned releases |

For recordings of real people, provide recording notices and consent/legal-basis workflows appropriate to deployment jurisdiction; data protection obligations are a product requirement, not something an LLM provider solves.

## 11. Testing and quality gates

**Unit tests:** domain invariants, date normalization, draft validation, commitment rules, provider-independent use cases.

**Integration tests:** PostgreSQL with disposable test instance, EF migrations, real HTTP endpoints, authenticated file access, job persistence and retry recovery.

**Contract tests:** compare OpenAPI with implemented endpoints; verify schemas, status codes, pagination, errors, backward compatibility and example payloads.

**Security tests:** unauthenticated and inactive users, shared-record access, Member/Admin boundaries, integration-permission restrictions, CSRF (cookie auth), invalid uploads, oversized payloads, prompt-injection samples and secrets in logs.

**Frontend tests:** essential forms, draft review/confirmation, error and loading states, mobile viewport; E2E for the primary visit flow.

CI minimum: format/lint, build, unit tests, integration/contract tests, dependency/security scans and migration validation. Do not assert a test passed unless it ran. Keep flaky external-model calls out of default CI; use deterministic fakes and a separate opt-in provider smoke test.

## 12. Deployment and operations

```text
Reverse proxy / HTTPS
        |
     React PWA
        |
   ASP.NET Core API ---- PostgreSQL (persistent volume)
        |   |
        |   +---- Durable AI job state
        +-------- Private audio volume
        |
        +-------- Optional hosted worker (same codebase)
        +-------- External AI API / local AI endpoint
```

- Compose deployment includes API, frontend/static hosting, PostgreSQL and persistent volumes. Worker can run in the API process initially if leases/recovery are implemented; split into a separate process when long jobs or load justify it.
- Configure all secrets through environment/secret mounts, never commit `.env` or provider keys. Protect backups and restore procedures.
- Recover database state and roles, private audio, Data Protection keys, ingress state and matching configuration/secrets as one coordinated recovery point. Keep exact image references and verify recovery in an isolated deployment. The operator owns backup automation, retention and infrastructure monitoring. See the [production recovery guide](deploy/production/README.md#coordinated-backup-and-recovery).
- Provide `/health/live` and `/health/ready` without exposing sensitive internals. Use structured logs, correlation IDs and basic metrics for API latency, job queues, provider errors and cost.
- Set reverse-proxy body limits, HTTPS, secure headers and network isolation. Do not expose PostgreSQL or private storage publicly.
- Document upgrade steps, database migrations, backup/restore and provider configuration.
- Kubernetes manifests are not part of MVP; evaluate only against measured deployment requirements.

## 13. Decision records (ADRs)

Record meaningful trade-offs in `docs/adr/ADR-NNN-title.md` using: **Context → Decision → Alternatives → Consequences → Revisit trigger**.

Accepted ADR:

- [ADR-007 - Multiple Audio Clips for Private Notes](docs/adr/ADR-007-private-note-multiple-audio-clips.md)

- [ADR-001 — Single-Workspace Collaborative CRM Model](docs/adr/ADR-001-single-workspace-collaborative-crm.md)
- [ADR-002 — Administrative Invitations with Email OTP Registration](docs/adr/ADR-002-email-otp-invitation-registration.md)

The following baseline choices are established here but do not yet have separate ADR files. Assign the next available ADR number only if a choice later needs a fuller decision record.

| Baseline choice | Revisit when |
|---|---|
| Modular monolith | Independent deployment becomes necessary |
| REST + OpenAPI 3.1 | Concrete integration demands another protocol |
| PostgreSQL as sole primary database | Proven scale/operational constraints |
| PWA first | Native background recording becomes essential |
| BYOK + replaceable AI adapters | Provider requirements materially change |
| Docker Compose first | HA or orchestrated deployment is justified |
| Human confirmation for AI changes | Explicit product and risk review permits exceptions |

## 14. Definition of done for every feature

- [ ] Scope and acceptance criteria agree with `SPECS.md` phase.
- [ ] OpenAPI contract updated **before** endpoint implementation (if API-facing).
- [ ] Domain invariants and module ownership respected.
- [ ] Authorization and privacy implications reviewed.
- [ ] Success, validation, failure, shared collaboration and role/permission denial paths tested.
- [ ] UI uses documented API; no hidden privileged endpoint.
- [ ] Database migration and rollback/restore impact considered.
- [ ] Logs/metrics added where operationally useful, without leaking personal data.
- [ ] Documentation and examples updated; no speculative infrastructure added.

## 15. MVP delivery milestone

Deliver **private capture → persistent AI job → recoverable proposal → explicit transactional confirmation → shared CRM records** through small, independently reviewed increments. Develop bounded structured queries, progressive Home/dashboard, limited offline audio capture, calendar and map from their actual dependencies; MVP-015 validates all mandatory lines. Technical integration credentials do not gain access to owner-private AI resources or confirmation. Do not implement the entire milestone in one oversized pull request.

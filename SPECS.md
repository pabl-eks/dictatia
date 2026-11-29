# Dictatia — Product & Technical Specification

**Status:** draft v0.1 · **Audience:** contributors and coding agents · **Language:** English for code/API, Spanish or English UI via i18n.

## 1. Goal and scope
Build a small, self-hostable, mobile-first CRM that makes recording customer visits fast, accurate and searchable for a collaborating team. Each deployment is one shared CRM workspace: customers and contacts are shared records, while active membership, role and integration permissions are enforced from day one. A multi-tenant SaaS, pipeline-heavy CRM and autonomous sales agent are **out of scope**.

### Non-negotiable principles
1. AI output is untrusted and never writes business entities without user confirmation.
2. Workspace-authorized data, least privilege, user attribution, no secrets in source control or logs.
3. A modular monolith with explicit dependency direction and no cross-module database shortcuts.
4. No abstraction without a demonstrated second implementation or an external boundary.
5. Deliver each vertical slice with automated tests and documentation updates.
6. API-first: the OpenAPI contract is reviewed before implementation; web and external integrations use the same secured API.

## 1.1 API-first contract and integration rules (mandatory)
- **Contract-first:** define or update `contracts/openapi/dictatia-v1.yaml` (OpenAPI 3.1) before changing endpoints; review examples, error responses, authorization and backwards compatibility. Keep runtime-generated OpenAPI aligned using CI contract checks. During an approved planning and contract-preparation phase, entries may be staged ahead of runtime implementation only when they are explicitly marked unavailable and reconciled before release.
- **API as product surface:** every core operation available in the UI must have an equivalent documented API workflow; no UI-only business logic or direct browser-to-database access.
- **Versioning:** use `/api/v1` and an explicit deprecation policy. Preserve existing request/response compatibility within v1; breaking changes require `/api/v2` or a documented migration.
- **Resource conventions:** stable opaque IDs; consistent ISO 8601 UTC instants; pagination with stable ordering; validated filtering and sort allowlists; explicit null/optional semantics.
- **Errors:** RFC 9457 `application/problem+json`, stable machine-readable error codes, validation field details and correlation IDs; no stack traces or sensitive content.
- **Security:** authorization on every endpoint and object; inbound integration credentials use `Authorization: Bearer`, least-privilege permissions, expiration, revocation and hashed storage. Do not put credentials in URLs. Apply rate limits, payload size limits, audit logs and CORS allowlists.
- **Write safety:** support `Idempotency-Key` for retryable creation/confirmation operations, with scoped deduplication and expiry; use optimistic concurrency (ETag/If-Match or explicit row version) for edits where lost updates matter.
- **AI:** transcription/extraction are asynchronous jobs where needed: `POST` creates job (`202 Accepted`, `Location`), `GET` polls status; confirmation is a separate authenticated action. Do not expose internal prompts or provider keys.
- **Integration friendliness:** predictable status codes, `Location` on create, API examples, curl walkthrough and machine-readable schema. Avoid premature GraphQL, SDK proliferation or event buses.

## 2. Users and workflows
- **Owner/Admin:** atomically bootstraps the instance, invites or deactivates users, manages instance settings and destructive operations, and may work with all shared CRM records.
- **Member:** views, creates and updates shared customers, contacts, activities and commitments; hard deletion and administrative operations remain restricted to Owner/Admin except for explicit resource-level decisions. MVP-005.2 Commercial Groups and the approved MVP-006 Contacts increment are explicit resource-level exceptions: active Admins and Members may delete those owning-module records, and Bearer `customers.write` or `contacts.write` may mutate them respectively while the corresponding read scopes remain independent.
- **Collaboration:** creators, modifiers, responsible users and confirming users are attributed independently from visibility. Record creators do not exclusively own or hide shared CRM records.
- **Post-visit flow:** dictate/upload audio or enter text → transcribe when needed → interpret into a private, recoverable proposal → resolve essential Customer ambiguity → review/edit/discard elements → explicitly confirm → atomically persist the selected shared Customer, visit/Activity and Commitments.
- **Manual fallback:** every AI-generated field can be entered/edited manually; provider outage must not prevent manual recording.
- **Timeline:** view past and future interactions per customer; filter by date/type; locate geocoded customers and visits on map.

## 3. MVP — acceptance-ready scope
### M0. Public API foundation (MVP)
- Maintain and validate the authoritative OpenAPI 3.1 v1 contract incrementally: each implementation increment adds only the operations it implements while preserving the global API conventions. An explicitly marked contract-preparation task may stage approved paths ahead of runtime; validate the complete MVP surface before release.
- Implement `/api/v1` REST endpoints used by the PWA, including documented pagination/filtering, Problem Details, input validation and authorization.
- Support inbound integration credentials for external applications: an Admin registers each application as an integration, creates one or more API-key credentials with explicit least-privilege permissions, receives each secret only once, and can revoke credentials. Credentials expire after a required lifetime of 1 to 1,825 days, with a default of 365 days; the lifetime is selected at creation and cannot be changed later. Operational replacement is performed by creating a new credential, configuring the external application and revoking the previous credential. Store only a hash, protect management with interactive Admin authentication, and audit usage without recording secrets.
- Contract tests ensure runtime responses match OpenAPI; publish a Swagger UI or equivalent in a controlled configuration.
- Document the approved `Authorization: Bearer` credential format and a minimal authentication-verification example once the MVP-004 contract is approved.

### M1. Authentication, workspace membership and roles
- The first successful registration atomically initializes the singleton workspace and becomes Owner/Admin. Public registration then closes.
- Additional users join through Admin-created, time-limited invitations for normalized email addresses. The recipient uses the normal application URL, or its non-secret invitation-navigation variant that selects the registration form and pre-fills the email in a URL fragment, then requests a six-digit email OTP and completes registration. The fragment is not a credential or invitation token. Invitation lifetime is configurable per instance from 1 to 365 days and defaults to 30 days.
- Email verification uses a six-digit cryptographically generated OTP that expires after 15 minutes by default, allows at most five failed attempts and enforces a 60-second minimum interval between requests for the same normalized email. OTP request quotas are 20 per normalized email and 60 per source IP in each fifteen-minute window. A new request invalidates the previous OTP.
- OTP delivery uses a minimal `IEmailSender` port with a MailKit SMTP adapter. SMTP configuration and credentials are supplied by deployment environment variables or secret mounts; SMTP provider failures produce generic public responses and are recoverable through a later OTP request without periodic retry infrastructure.
- OTP verification, user creation, active `MEMBER` membership creation and invitation consumption are one transaction. Invitation and OTP lifecycle data remain auditable, while expiration is derived from stored UTC timestamps and does not require a periodic cleanup process.
- Authenticated active Members collaborate on shared CRM records. Server-side membership, role and integration-permission checks apply to every protected endpoint and ID-based lookup. Integration credentials never imply a user identity or an administrative role.
- Physical deletion of customers and other protected business entities, user administration and instance settings are Owner/Admin-only. MVP-005.1 explicitly permits active Admins and Members, plus Bearer integrations with `customers.write`, to delete customer addresses under the Customers contract; approved MVP-005.2 permits those active actors to manage Commercial Groups through the Customers contract; approved MVP-006 permits active Admins and Members, plus Bearer integrations with `contacts.write`, to delete Contacts through the nested Contacts contract. Customer deletion remains Admin-only and is additionally rejected while contacts exist. These exceptions require their own ETags, object authorization, CSRF for cookies and restrictive-reference checks; read and write scopes remain independent. Deactivation and reactivation rotate the Identity security stamp to invalidate older tickets; protected requests also revalidate active membership and no advanced session-management UI is introduced. Session and credential handling follow platform security recommendations; HTTPS is required for non-local deployments.

Password lifecycle and account recovery are approved as extension `MVP-003.1`, without reopening the completed MVP-003 acceptance criteria. `POST /api/v1/auth/password-recovery/request` uses a six-digit SMTP OTP on the normal application URL; `POST /api/v1/auth/password-recovery/confirm` consumes it once; and `POST /api/v1/auth/password/change` requires the current password from an authenticated session. No secret is placed in a URL, referrer, log or response. Recovery requests are limited to 20 per normalized email and 60 per source IP per fifteen-minute window, with a separate 60-second per-email interval. For syntactically valid email requests, the service returns the exact generic `202 Accepted` response when within the interval and quotas, or the same `429`/`rate_limited`/bounded `Retry-After` semantics for every email state when limits are exhausted. Confirmation does not require `Idempotency-Key`; PostgreSQL locks, constraints and transactions guarantee single use. All authenticated cookie requests use centralized security-stamp and active-membership validation, and successful reset, change, deactivation or reactivation invalidates older tickets. No post-change notification, MFA, OAuth/OIDC, password history or new infrastructure is included.

Bootstrap, invitation registration, password recovery and password changes apply the same new-password policy. The server accepts 12–128 UTF-16 code units with at least one ASCII uppercase letter, lowercase letter, digit and a character outside the ASCII letter and digit ranges, such as punctuation. The existing-password fields used for authentication remain separate. Public validation feedback never includes submitted password text.

### MVP-003.2 - Invitation email notification

MVP-003.2 implementation is approved within this scope. The increment remains subject to human review; no subsequent increment is authorized by this approval.

- After an Admin invitation transaction commits, the existing `IEmailSender`/MailKit adapter makes one synchronous, best-effort informational email attempt. SMTP failure does not roll back, revoke or otherwise invalidate the invitation, and the public OTP request and invitation acceptance flows remain unchanged.
- The notification contains a non-secret navigation URL that opens the invitation-registration form directly and pre-fills the invited email in the URL fragment, together with expiration guidance. It never contains an OTP, password, bearer secret, personalized token, database identifier or secret-bearing URL. The fragment is a convenience hint only; the server still validates the email through the normal OTP flow. SMTP acceptance means only server acceptance, not mailbox delivery.
- Invitation representations expose optional, nullable latest-attempt metadata. When no notification has been attempted, the notification status is `null`; otherwise the status is derived exclusively from the latest attempt and is one of `PENDING`, `SENT` or `FAILED`. Earlier timestamps are cleared or replaced so the representation cannot describe contradictory attempts.
- An Admin-only resend operation uses cookie authentication, active Admin membership, CSRF protection and a required `Idempotency-Key`. The service compares the key with the latest recorded resend key before evaluating the invitation status. A matching key returns the existing result without another send, including when that result is `SENT`. A new key for an invitation whose notification is already SMTP-accepted returns `409 Conflict`; a new key may attempt delivery only while the invitation is open and its latest notification status is `FAILED` or stale `PENDING`. Resend does not create an OTP, extend expiration, consume or revoke the invitation, or change OTP state.
- Resend idempotency retains only the latest key and result for the invitation. It is a bounded retry aid, not an indefinite guarantee; keys older than the retained latest key are not guaranteed to be recognized after replacement or data retention.
- Invitation creation and resend have separate limits of 30 operations per Admin and 100 operations per IP in each fifteen-minute window. The SMTP operation has an initial 15-second timeout. A `PENDING` attempt older than 60 seconds may be recovered manually; because there is no outbox or queue, that recovery can produce a duplicate email and the UI must warn the Admin.
- No outbox, queue, worker, periodic retry process, delivery receipt, bounce integration or new module boundary is introduced. The approved change is an amendment to ADR-002 and reuses the existing Identity email-delivery infrastructure.

### MVP-004 - Inbound integration credentials

MVP-004 defines inbound credentials for external applications that call Dictatia's REST API; outbound integrations, ERP connectors, scheduled synchronization, webhooks, polling workers and OAuth2 Client Credentials are out of scope.

MVP-004 implements the technical authentication and permission infrastructure only. Resource-specific permissions and resource endpoints are added by the corresponding CRM and AI increments.

- An `Integration` represents one external application or application environment, such as an ERP production instance or a reporting service. It is a technical identity and is never represented by a fictitious ASP.NET Identity user.
- Each integration may have multiple `IntegrationCredential` records. Each credential is a distinct API key with its own identifier, secret, lifecycle, expiration and explicit permission set. Separate applications must not share a credential.
- Only an active `ADMIN` using the interactive cookie session may create, list or revoke integrations and credentials, and deactivate an integration. These management operations remain cookie-authenticated and CSRF-protected; a Bearer credential cannot call them.
- External requests authenticate with `Authorization: Bearer <credential>`. Secrets are generated with a cryptographically secure random source, stored only as a purpose-separated hash, returned only once during creation, and never logged, placed in URLs or returned by list/read operations. Secrets cannot be recovered; if one is lost, the credential is revoked and a new one is created.
- Every credential has a required expiration between 1 and 1,825 days. The default is 365 days, the lifetime can be selected when the credential is created, and it cannot be changed later. Credential status is derived from its lifecycle data and includes active, expired and revoked states. Revocation is effective immediately. Deactivating an integration invalidates all of its credentials immediately, and repeating deactivation is successful without a further mutation. Deactivating or deleting the Admin who created an integration does not invalidate it; creator references are nullable audit metadata rather than authentication dependencies.
- Permissions are a server-side allowlist tied to the credential and mapped only to real API operations. MVP-004 implements only `integration.self.read` for `GET /api/v1/integrations/self`; missing permissions return `403`. No permission grants `ADMIN` access, bypasses object-level authorization or bypasses business rules. Permission names for CRM resources are added only when the corresponding resource endpoint exists.
- Authentication selection gives precedence to an `Authorization` header. An invalid or malformed Bearer credential fails the request and must not fall back to a valid cookie. Interactive-only endpoints, including user administration, password changes, invitation management and AI-draft confirmation, remain unavailable to integrations.
- Integration-facing endpoints initially allow 60 requests per minute per credential and 120 per minute per source IP. Unknown or malformed credentials consume only the bounded IP bucket. Credential management uses 60 operations per Admin and 200 per source IP in each fifteen-minute window, with separate operation buckets; the existing in-process limiter is reused and distributed coordination is deferred until the deployment model requires it.
- Logs and future audit records may include the integration and credential identifiers, authentication kind, permission result and correlation ID, but never the secret, hash, full Authorization header or provider credentials.
- Integration requests must not persist AI-proposed CRM changes without the existing explicit human confirmation flow. A broad integration permission is not a substitute for confirmation or resource authorization.
- Integration creation and credential creation require scoped idempotency. A replay returns existing metadata without re-exposing a secret; a reused key with a different request conflicts. There is no rotation endpoint and no rotation-specific idempotency state: operational replacement is create, configure and revoke.
- The contract defines separate one-time-secret and metadata representations, explicit `401`/`403`/`404`/`409`/`422`/`429` responses, idempotent integration and credential creation semantics and compatibility with the existing cookie-authenticated API. Repeating credential revocation or integration deactivation returns the current safe representation successfully; `409 Conflict` is reserved for real identifier, idempotency-fingerprint or concurrent-state conflicts.

### M2. Customers and addresses (MVP-005.1)
MVP-005.1 is complete. MVP-005.2 Commercial Groups is a separate increment
with Slices 1-4 implemented, approved and merged through GitHub PR #12 at
commit `a49d596`; it is `DONE`.

- Shared Customer CRUD, list, search, filters, stable pagination and
  active/inactive lifecycle, with multiple Address records per customer.
- Customer fields include legal/trade names, optional general tax identifier and
  required country code, contact fields, notes, UTC timestamps, stable creator /
  modifier attribution and an opaque strong concurrency token.
- Addresses require a trimmed `Label` (maximum 80 characters) and
  `AddressLine1` (maximum 200 characters). `AddressLine2` and `AddressLine3`
  are optional up to 200 characters, `Locality` (shown as City in the UI) and
  `Province` are optional up to 120 characters, and `PostalCode` is optional up
  to 32 characters. `CountryCode` is an optional ISO alpha-2 input that defaults
  to `ES`; the technical API property remains `locality`.
- Address records use an optional primary flag with a PostgreSQL partial
  uniqueness constraint. Customer and address writes are transactional. RFC
  7396 patches preserve omitted fields, allow optional fields to be cleared,
  and reject attempts to clear required address fields.
- Spain uses strict NIF/NIE/CIF validation. Other EU countries use a versioned
  structural catalogue for all 27 member states without non-Spanish national
  check-digit algorithms. Non-EU identifiers receive bounded basic validation;
  no VIES or official-verification claim is made.
- Fiscal uniqueness is enforced by PostgreSQL. Duplicate-name checking is
  advisory only and never replaces the fiscal constraint.
- Customer and address creation require scoped `Idempotency-Key` values with
  seven-day retention. Edits use strong `ETag`/`If-Match` and RFC 7396 Merge
  Patch semantics; no-op changes preserve the version and attribution.
- Active Members collaborate on shared records. Customer deletion is
  interactive Admin-only; address deletion is allowed to Admins, Members and
  Bearer integrations with explicit `customers.write`, with the parent ETag,
  CSRF and protected-reference checks.
- Text search uses PostgreSQL `pg_trgm` and `unaccent`, provisioned by the EF
  migration before dependent indexes. The responsive PWA consumes the same
  versioned API as external clients.

### M2.0. Commercial Groups (MVP-005.2)
MVP-005.2 has Slices 1-4 implemented, approved and merged through GitHub PR
#12 at commit `a49d596`. Its group lifecycle, customer assignment, filtering
and PWA entries are available at runtime.

- A Commercial Group has a required name and optional description. The display
  name trims Unicode whitespace, collapses each whitespace run to one ASCII
  space and applies Unicode NFC while preserving casing and accents. Uniqueness
  uses invariant uppercase of that normalized display value; accents remain
  significant and locale/collation do not affect the result.
- A customer belongs to zero or one group through nullable `commercialGroupId`;
  a group may contain many customers. Assignment, replacement and clearing use
  the existing customer create and Merge Patch flows and customer ETags.
- Active Admins and Members may create, read, update and delete groups. Cookie
  mutations require CSRF. Bearer `customers.read` permits group reads and
  Bearer `customers.write` permits group mutations and customer assignment;
  neither scope implies the other, and groups are not an authorization boundary.
- Deleting an assigned group returns `409 Conflict` with
  `commercial_group_in_use` and never auto-clears customer assignments.
  Group creation requires an actor-isolated seven-day `Idempotency-Key`, and
  concurrent identical requests converge on one group.
- Slice 1 owns the group lifecycle and its idempotency persistence. Slice 2
  owns the separate nullable customer foreign-key/index migration and filters
  (`groupId` and mutually exclusive `withoutGroup`), including transactional
  assignment and restrictive deletion behavior. Hierarchies, many-to-many
  membership, group-specific authorization, import and AI assignment remain
  out of scope.

### M2.1. Contacts (subsequent increment)
MVP-006 Shared Contacts is `DONE`; its implementation, release validation and
human approval are complete. Its approved contract and functional
decisions are:
- Contact CRUD is nested under `/api/v1/customers/{customerId}/contacts`;
  each contact has one immutable customer association and no global or
  many-to-many membership.
- Contact fields are UUID `id`, required single-field `name` (maximum 150
  characters), optional `role` (100), `email` (254) and `phone` (40), UTC
  timestamps, creator/modifier attribution and an opaque concurrency token.
  Trim outer whitespace and collapse consecutive whitespace in `name`; allow
  Unicode, one-word names and repeated names. No name/email/phone uniqueness or
  automatic deduplication is required.
- Contacts are shared records with no private creator ownership. Active Admins
  and Members may list, create, update and physically delete contacts with
  cookie CSRF; Bearer `contacts.read` permits reads and `contacts.write`
  permits create/update/delete, independently.
- Contact creation requires actor-isolated seven-day `Idempotency-Key` data
  using the existing canonicalization/cleanup mechanism. PATCH and DELETE
  require strong `If-Match`; stale or missing tags have the standard
  precondition responses.
- A customer with contacts cannot be physically deleted. Customer DELETE
  returns `409 customer_has_contacts` and never cascades to contacts. Contact
  deletion is physical and uses a restrictive customer foreign key/reference
  check; idempotency fingerprint conflicts use the existing
  `idempotency_conflict` code.
- The PWA adds a Contacts tab with bounded search/pagination, accessible CRUD,
  confirmation and the existing draft, navigation, pending-request, late-
  response and focus protections. Contact behavior remains separate from
  activities, commitments, AI, import and synchronization.

### M3. Activities, visits and commitments
MVP-007 Manual Activities and Timeline is `DONE`; its consolidated functional
and contract decisions are approved and Slices 1-4 are implemented and
accepted. The domain, nested CRUD/security, read-only timeline query runtime,
Activities PWA and active responsible-user catalogue passed the final release
validation. It defines one
shared `Activity` entity for `VISIT`, `CALL`, `EMAIL`, `MEETING` and `MESSAGE`, with reversible
`PLANNED`/`COMPLETED`/`CANCELLED` states, one immutable Customer association,
optional same-customer Contacts, UTC instants, attribution, an optional active
responsible user and optimistic concurrency.

- `title` is required for new Activities, cannot be blank after trimming and
  is displayed as the primary card label. Existing rows are given a
  deterministic migration title derived from type and UTC start.
- `startsAtUtc` is required; `endsAtUtc` is optional and cannot precede the start. The PWA exposes a duration editor for VISIT/CALL/MEETING and derives the end instant; EMAIL/MESSAGE are point-in-time activities. No `durationMinutes` field is exposed or persisted.
- Activities may be past or future and may use any approved state; time never changes state automatically.
- `notes` and `summary` are the only textual content fields. Both are optional, and an Activity may contain neither. No `description` or `result` field exists. The approved maxima are 20,000 and 2,000 characters; empty strings remain valid empty strings, omitted fields preserve existing values in Merge Patch and `null` clears optional values.
- `location` is optional free text with a 500-character maximum; maps, geocoding and address selection are out of scope.
- The responsible user remains nullable. New drafts preselect the authenticated
  user ID, while edits preserve the existing value until changed. New
  assignments must target an active member; historical inactive references
  remain valid and are resolved to a display name for accessible Activities.
  An unresolved value is shown as `Unknown user`, never as a UUID. Omitted/null
  means unassigned on create, omission preserves on Merge Patch, null clears,
  and an empty string is invalid.
- Activities are shared records; creator, modifier and responsible-user attribution never grants ownership or visibility.
- `activities.write` authorizes create, update and delete; cookie mutations require CSRF and Activity PATCH/DELETE require a current ETag. The read-only `GET /api/v1/activities` serves global, current Commercial Group and Customer scopes with Upcoming and History sections, overdue planned indicators and independent opaque keyset cursors.
- `customerId` and `commercialGroupId` are mutually exclusive timeline filters; neither is global, exactly one selects its scope, and both produce a `400` RFC 9457 validation problem. A protected `timelineReference` binds scope and normalized type/status/date filters to one fixed server `asOfUtc` across Upcoming and History for 30 minutes; it is not bound to a section and does not grant access. Each section retains an independent opaque cursor containing the reference and last ordering key. Supplying both `cursor` and `timelineReference` returns `400 activity_cursor_reference_conflict`; invalid, mismatched or expired references are generic `422` validation errors. This is limited consistency rather than a database snapshot.
- Customer or Contact deletion blocked by Activity references returns `409` with `customer_has_activities` or `contact_has_activities`; these are resource-state conflicts, not validation errors.
- The PWA edits timestamps in the browser's local zone while the API persists UTC. Activity creation uses a strict central navigation lock from opening until successful save or explicit Cancel; editing retains dirty-draft confirmation and pending mutations block navigation. Activity forms place Notes before the smaller Summary field, load authorized paged catalogues through `GET /api/v1/users/active` and related endpoints, and use an accessible searchable-combobox pattern. Customer, Contact and responsible-user searches use debounced server-side `q` queries with pagination and stale-response guards; selected values remain available outside the current page. Until a creation status is manually selected, VISIT/CALL/MEETING suggest PLANNED and EMAIL/MESSAGE suggest COMPLETED; edits never auto-suggest. Completing a new elapsed VISIT/CALL/MEETING derives duration to the current instant only when it is not before the start and never overwrites an existing end; future starts remain empty. Friendly date validation avoids exposing internal property names. Historical inactive IDs resolve to display labels or `Unknown user`; UUIDs are not shown. Ambiguous repeated local times use the browser's default interpretation because `datetime-local` has no offset selector; non-existent daylight-saving gap values are rejected when the local/UTC round trip detects them.
- All entity creation and editing forms use the shared `EntityFormDialog` pattern unless an explicit exception is documented. Customers, Addresses, Contacts, Activities and Commercial Groups use the centered responsive overlay with internal scrolling, visible actions, body scroll lock, initial focus, keyboard trapping, focus restoration and Escape behavior. `ConfirmationDialog` remains the single discard-confirmation layer above it: creation is strictly locked from opening, clean edits may close, dirty edits require confirmation and pending mutations block close and navigation.
- MVP-007 excludes AI, commitments, reminders, notifications, calendar read models and dashboard aggregation.

MVP-007.1 is a separate completed increment: an explicit user action may propose
`summary` from the current form `notes`, including unsaved notes, but the user
must review and accept any value before the normal Activity POST/PATCH. AI
never writes an Activity automatically.
The planning baseline is documented in
`docs/planning/MVP-007.1-AI-ACTIVITY-SUMMARIES.md`; it is `DONE` after the
Slice 4 automated hardening review, Docker-backed integration and manual
real-provider validation. The independent proposal operation
`POST /api/v1/ai/activity-summary` is now implemented with the reviewed
OpenAPI contract, provider-neutral application port, default-disabled safe
behavior, active-membership/`activities.write` authorization, cookie CSRF and
dedicated rate limiting. Slice 2 adds a server-only OpenAI Responses API
adapter using `IHttpClientFactory`; it sends only Notes and optional
ActivityType with `store=false` and no tools, retries or persistence. The
request may include the optional `length` value `SHORT`, `MEDIUM` or `LONG`,
defaulting to `MEDIUM`; the non-secret capability endpoint only reports whether
the feature is enabled. AI remains disabled by default and startup validation
requires an API key only when enabled. Generation never persists an Activity
or Summary; final persistence remains the normal Activity POST/PATCH with
existing ETag, CSRF and navigation protections. The Activity form now exposes
the explicit preview, edit, accept, discard, regenerate and replacement-
confirmation flow; provider responses must report terminal `status: "completed"`
before their text is accepted. MVP-007.1 does not change the existing Activity
persistence contract.

- MVP-008 Commitments is `DONE`. Slice 1 backend domain, persistence and
  secured API implementation, Slice 2 Activity-context integration and Slice 3
  workspace UX/release hardening passed the rebuilt PostgreSQL/Testcontainers,
  unit, contract, frontend, build, format, migration and diff checks.
  Commitment lists use bounded server pagination and approved filters; creation
  supports independent, customer-only, activity-only and coherent combined
  references; OPEN edits and terminal transitions preserve ETags, idempotency,
  accessibility and the central navigation guard.
  A Commitment is
  a shared record with a required trimmed description (maximum 2,000), one of
  `TASK`, `FOLLOW_UP`, `DELIVERABLE` or `OTHER`, a required responsible active
  member, optional calendar `dueDate`, optional immutable Activity and Customer
  references, UTC timestamps, actor-XOR attribution and an opaque concurrency
  token. Creation defaults to `OPEN`; only `OPEN` -> `COMPLETED` or
  `CANCELLED` is allowed and terminal records remain readable but cannot be
  reopened or patched. Admins may permanently delete a Commitment in any status
  with CSRF and a current ETag; Members and Bearer integrations cannot delete
  Commitments. Activity and Customer references must belong to the
  same workspace and match when both are supplied; an Activity always has a
  non-null Customer and PostgreSQL enforces linked Commitment pairs with a
  composite `(ActivityId, CustomerId)` foreign key plus
  `CHECK (ActivityId IS NULL OR CustomerId IS NOT NULL)`. Restrictive
  deletion and update conflicts preserve history; legacy inconsistent rows
  must be corrected before the integrity migration and are never silently
  rewritten. The API uses independent
  `commitments.read`/`commitments.write`, CSRF, strong ETags and seven-day
  actor-isolated idempotency. The approved Slice 1 paths are implemented and
  reconciled with runtime OpenAPI; `CommitmentMergePatch` keeps
  `description` and `assignedUserId` optional but non-null when present, while
  `dueDate: null` clears the date. Its automated PostgreSQL and final release
  verification have passed. Reminders,
  notifications, calendar synchronization, physical deletion and AI
  auto-creation are out of scope.
- MVP-008.1 is `DONE`. It adds a Customer Commitments tab and keeps the Activity detail
  commitment section as the shared contextual surface. Global creation can
  select an Activity only after selecting its Customer; Activity discovery is
  server-side, bounded, cursor-paged and customer-scoped. Customer changes
  clear Activity selections and stale responses cannot restore an old choice.
- A future Dashboard/Home Overview may summarize activities and commitments; it is not part of MVP-007 or MVP-007.1.

### M4. Dictation, audio upload and AI processing
- Record a **short note** via supported browser media capture while app remains foregrounded; support manual transcript text input if capture is unsupported.
- Upload MP3, WAV, M4A or WebM/Opus subject to the approved size/duration limits; `.webm` and `.weba` are equivalent WebM/Opus filename extensions, and actual container structure, EBML timebases/timestamps and media constraints are validated server-side rather than trusting filenames or client metadata. Browser capture shows a live elapsed-time and microphone-level indicator without adding a second microphone stream.
- MVP-010 first adds PostgreSQL-persisted jobs, explicit states, lease/heartbeat, restart recovery, an API-hosted worker, narrow transcription/extraction interfaces, deterministic fake providers and versioned recoverable outputs. Source references identify the owner-private note and specific ordered clips. Limited safe retries fence expired leases. MVP-010 does not include a real provider, proposal confirmation or the complete assistant.
- An owner may explicitly reprocess the same saved clips from a terminal `FAILED` or `COMPLETED` job. Reprocessing creates a separate AI Job through the existing create operation with a fresh idempotency key, uses the currently deployed provider configuration, and preserves the previous result and any linked proposal. The interface does not offer this action while an AI Job for the note is `PENDING` or `PROCESSING`; the API rejects another active job for the same source. Processing never writes CRM records.
- MVP-011 selects OpenAI as the first real transcription/extraction provider, with deployment-held credentials and bounded time, input size and output tokens. The configurable initial models are `gpt-transcribe` and `gpt-6-luna`; deterministic fakes remain the default in development and tests. Operators disclose external audio/transcript processing and provider retention before enabling the real provider. Local providers remain a later option.
- Extraction fields: short summary and key points plus versioned typed items for customer/contact mentions, visit purpose, customer needs, products, competitor mentions, activities, pending actions, commitments, dates and follow-up. Each item has exact transcript evidence, explicit/uncertain certainty and a source clip reference; the prompt version is recorded separately from the extraction schema version.
- V3 semantic interpretation is optional when the source does not support a safe reading. Missing interpretation is preserved as `NOT_APPLICABLE` semantics; missing or malformed temporal detail stays unresolved while its original item text and evidence remain available for human review. A supported temporal reference may be attached to a standalone `DATE`/`FOLLOW_UP` item or directly to a date-bearing `ACTIVITY`, `VISIT_PURPOSE`, `PENDING_ACTION` or `COMMITMENT` item. The proposal projection resolves only compatible, evidence-backed targets; malformed optional semantic values are normalized or omitted without failing an otherwise usable extraction. Core item evidence, clip ownership and transcription integrity remain mandatory. Validation failures log only a fixed reason category, never transcript or evidence.
- Validate structured JSON against a versioned schema. Every newly generated Activity proposal contains an editable date: prefer an unambiguous absolute date from exact source evidence, then resolve coherent relative dates using the per-clip file-modification timestamp, validated recording timestamp, clip upload timestamp, or finally current system time in the proposal timezone. If no source-backed Activity date resolves, use the best available timestamp in that same order as a default, so ambiguity or conflicting cues never leave the Activity date blank. Resolve relative Commitment dates against the resolved Activity date first, including relative durations and weekday phrases; for `NEXT`, select the next matching local weekday strictly after the Activity date. Require exact source evidence and coherent interpretations, and leave conflicting cues unresolved. Do not invent undated Commitment deadlines. File metadata remains low confidence, clip upload/system time is explicitly labelled fallback provenance, transcript evidence remains visible, spoken Activity times are not replaced by the current clock, and saved manual decisions remain authoritative.
- Preserve deadline bounds when resolving weekdays from the Activity date. For example, `como tarde el lunes que viene` is `ON_OR_BEFORE` the next Monday after the visit date; `antes de una semana` is `BEFORE` the one-week boundary calculated from that Activity date.
- Return a private, persistent, owner-recoverable proposal with transcript, source excerpts, uncertainty and proposed changes. Allow corrections and individual discards, ask only about essential missing or ambiguous facts, and show which accepted records will become shared. MVP-012 uses an existing Customer; MVP-012.1 adds an editable new-Customer draft from source-backed captured data. Do not invent optional values or turn hypothetical remarks into obligations.
- Use existing Customer search and duplicate controls for Customer resolution. Validate proposed IDs against authorized CRM records; a model's confidence does not establish identity. In MVP-012.1, ambiguous duplicates require user selection, and missing required Customer data such as legal name must be requested before confirmation. Optional fields remain blank unless supported by source evidence.
- MVP-012.1 may preselect a unique exact normalized Customer match only when the source mention unambiguously refers to the visit and no user decision is saved; approximate/ambiguous matches remain owner-selected. With no candidates, initialize a private editable new-Customer draft automatically. If only possible matches exist, show them and let the owner explicitly state that none is the intended Customer. Suggest Contacts only within the selected Customer and create none. Recheck duplicates at confirmation, permit explicit acknowledgement of a distinct entity, do not add a shared create lock or name-only uniqueness, and document the accepted residual race. All manual choices persist across save/reopen and outrank new suggestions. See [the MVP-012.1 plan](docs/planning/MVP-012.1-CUSTOMER-RESOLUTION-AND-RECORDING-AWARE-ACTIVITY-DATES.md).
- Only an authenticated user may explicitly confirm a proposal. An application use case reuses owning-module business rules and saves the selected Customer (including a new Customer when confirmed in MVP-012.1), Activity, selected Commitments and confirmation result in one PostgreSQL transaction, with scoped idempotency and concurrency checks. AI output and technical integration credentials never confirm or directly write proposed CRM changes.
- Owner-private jobs, transcripts and proposals require active authenticated user ownership on external access. The internal worker processes persisted jobs without a live user session, impersonation or delegated token. Existing app-only integration credentials do not gain private-recording access. Confirmed CRM records follow ordinary shared-workspace authorization.
- Processing failure is visible; transient errors are retryable under the bounded policy and permanent provider errors are not automatically retried. No silent partial records. Long jobs must not block the HTTP request indefinitely.
- Track provider/model, prompt/schema versions and job status; sanitize errors for logs and retain user correction outcomes when the review flow is implemented.
- MVP-012.1 temporal relationships use the complete extraction array and source-backed action clauses. Unsupported crossed links remain private unresolved references; missing links may be recovered only from a unique supported owner. Propose useful explicit, calculated, contextual and operational approximate dates, retain contradictions and alternatives, and show separate HIGH/MEDIUM/LOW date confidence plus EXACT/CALCULATED/APPROXIMATE classification. Unverified file/system references cap derived confidence; explicit absolute dates remain independent. First-week periods use the first Friday inside the month, early next month uses its first Friday, and a next-two-week window uses reference +14 calendar days. Preserve exclusive boundaries, manual corrections and final human confirmation. No provider/model, extraction-schema version or CRM entity change is required.

- Temporal proposal review messages generated by the application use optional read-only explanation codes and bounded arguments. The frontend localizes them at display time, using existing temporal metadata and localized generic guidance for historical drafts or unknown codes. The legacy English API field remains available to existing clients. Source evidence, transcripts, and model-generated content keep their original wording. Changing language does not regenerate or modify the proposal.

### M4.1. Structured natural-language assistant and Home (MVP-012.2/012.3)
- One assistant accepts text and, after transcription, voice. A bounded set of known intents distinguishes structured CRM questions from record instructions; an ambiguous intent asks for clarification. Record instructions use the private proposal and explicit confirmation flow.
- The backend validates intent parameters, applies the existing CRM authorization policy to personal and team queries and aggregates, and computes exact counts, dates and statuses deterministically. Questions cover pending Commitments, recent Visits and Calls, scheduled upcoming Activities (optionally filtered to Visits or Calls), a named Customer's last Visit or Call and Customer activity gaps. Natural-language date filters support relative days; this/next/previous calendar weeks, months, quarters and years; rolling day/week/month/year windows; and unambiguous absolute dates or ranges up to ten years. Calendar weeks begin Monday and boundaries use the caller's time zone. Rolling past N-day ranges include today and the prior N-1 local dates; rolling next N-day ranges start tomorrow. Unresolved date constraints must ask for clarification rather than returning unfiltered results. Responses combine concise text, typed lists/cards/indicators and links to authorized CRM records. System-generated UI summaries use the selected typed locale; CRM titles, descriptions and other stored/user-entered text retain their source language. No generated SQL, generic tool execution, vector retrieval or RAG is required.
- Keep visual conversation history separate from the semantic context. The authenticated browser keeps both in memory across route navigation and clears them on New conversation, logout, session expiry or account change. Bound semantic context to 8 KiB, five successful CRM exchange summaries, ten active Customer aliases and one pending selection of up to five candidates. Each summary contains intent, scope, result count, truncation and the overdue-only flag. Capability questions, errors and unresolved clarifications preserve the last successful CRM query. A candidate clarification can keep its own criteria alongside that query.
- The intent provider receives only the current question or transcript and the allowlisted projection of the active intent, scope, requested date bounds and range semantics, activity and overdue filters, Customer-filter presence, ordinal aliases, exchange summaries and pending intent/aliases when available. Previous message text, assistant answers, Customer names from earlier questions, record identifiers and full records stay out of that projection. Echoed context is untrusted. Authorization, selected-Customer validation, compatible filter inheritance and date calculation run in the API. Independent questions start with fresh criteria. Related intents can reuse a Customer and compatible periods, even after an empty result. Result counts describe the query that produced them; an overdue count is unavailable unless the previous query counted only overdue commitments.
- Assistant intent v8 distinguishes preserving, replacing, editing and clearing the date filter. An unrestricted completed search checks the full authorized history through now. An unrestricted scheduled search checks planned activities from now onward. Existing defaults apply when the request leaves the period unspecified. Customer inactivity counts the absence of any completed activity, visits, or calls, and defaults to 90 local dates including today. The scan remains capped at 1,000 active customers.
- A standalone request for the latest call returns one completed call in descending start-time order across the authorized history, subject to any period or scope stated in the question. A named or referenced Customer limits the search to that Customer.
- Activity and commitment lists support optional chronological ordering and a result limit clamped to 25. Activities use start time and commitments use due date with undated commitments last. Queries run in PostgreSQL and return the total separately from the displayed subset. The title filter takes up to six whitespace-separated terms and 120 characters. Every term must be a literal case-insensitive substring of the activity title or the commitment description used as its subject. Accent spelling is significant. Context can retain, replace or clear the filter; the provider receives only its presence, never its echoed text. Standalone topics without record type or status require clarification.
- The existing text and voice operations accept older context and expose the new criteria as optional. The default assistant output budget is 2,048 tokens, configurable independently of other AI operations. Incomplete output is never used to run a query. Provider diagnostics include numeric token usage when available and omit question, transcript, response and title text. Use fictional data for manual acceptance with the configured provider.
- Assistant result links use the existing workspace routes and authorized record IDs. A selected commitment or activity is loaded by its detail endpoint and displayed in the normal module, outside list filters and pagination, with its usual read and edit actions. Selection is temporary and marked in text and visually. The customer link opens the existing customer detail. Unavailable records provide a neutral message without discarding conversation context.
- The authenticated session owns the assistant draft, scroll position, requests and visible transcript. Navigation and locale changes preserve them. A submitted request may finish while Home is unmounted; microphone capture stops when Home is left. A result destination can return to Home through Back to conversation, and browser Back and Home use the same session. New conversation clears draft, history, semantic context and scroll position and invalidates pending responses. Sign-out, detected session expiry and identity change invalidate the session. Full browser reload starts a new in-memory conversation. Old cards remain snapshots while new queries read current CRM data.
- Focused frontend tests cover direct selection outside the current list, neutral unavailable messages, browser Back, draft and scroll restoration, and stale responses after reset or identity change. Manual acceptance with demo records remains pending.
- Capability discovery shows selectable example questions in the active locale, including Visit and Call questions. The Home recording shortcut opens the existing Private Notes flow and attempts to start the existing microphone recorder; if browser policy or permission prevents automatic capture, the normal explicit Start recording control remains available.
- A mobile-first Home may begin with conventional pending/overdue Commitments, recent Activities, basic navigation and deterministic dashboard indicators. It incorporates the assistant's text entry, recording, visit shortcut, pending proposals and visual answers without a configurable widget system. Conventional Home work does not require AI-based Customer creation.

### M4.2. Limited offline audio capture (MVP-012.4)
- Pending recordings may be held temporarily in owner-associated, bounded IndexedDB storage while offline. The UI distinguishes device-only audio from server-persisted audio, supports later user-initiated upload and removes the local copy only after an unambiguous server acknowledgement. Reuse upload idempotency and document browser quota/eviction limitations.
- Owner association is application-level isolation, not encryption from another person with access to the same browser profile or its developer tools. The UI must explain this and provide explicit local deletion. The app shell must already be loaded to capture after connectivity drops; offline cold-start and automatic background upload are not guaranteed. This exception concerns only pending captured audio; the existing MVP-009 rule against caching server audio or private-note content in browser storage remains in force. Background Sync, full offline CRM access and bidirectional synchronization are excluded.

#### MVP-009 Slices 1-3 implementation (DONE)

MVP-009 narrows the first voice-to-visit increment to a private `PrivateNote`
owned by the Recordings module. A note may contain text, audio or both and is
visible only to its owner; active membership and owner object authorization are
both required, including for Admins and only user-bound Bearer requests.
Text-only and audio notes, foreground browser capture, supported upload,
authenticated playback and explicit deletion are in scope. The edit form
defers persisted-audio deletion locally and sends `removeAudio: true` with the
text/Customer PATCH, so an audio-only note can add text and remove audio in one
save. Slices 1-3
implement owner-private note CRUD/list/detail, optional owner-editable Customer
association, PostgreSQL persistence, ETags, idempotent multipart creation and
audio attachment, private filesystem storage, bounded reconciliation and the
cached PWA surface. Slice 3 adds reproducible Docker/FFmpeg conversion and
restart/recreation persistence verification. Audio playback defaults to the original stored format; an
owner may request a temporary on-demand MP3 conversion with local FFmpeg,
without changing note metadata or persisting a second audio object.
Transcription, extraction, AI summaries, persistent jobs
and automatic Activity/Commitment creation remain future work.

The note may have an optional owner-editable Customer association through a
narrow Customers application contract. PATCH distinguishes omitted
`customerId` (preserve) from explicit `null` (clear), and a UUID replaces the
association. `removeAudio` omission or `false` preserves audio; `true` removes
the existing audio in the same transaction, subject to the final-state content
invariant. No Activity link is introduced. A Customer
with a note is protected from physical deletion with
`customer_has_private_notes`. Audio bytes remain in private storage outside the
webroot; PostgreSQL keeps metadata and opaque references. The existing
frontend server-state cache is reused with owner and query isolation; server
audio binaries are never cached or persisted in browser storage. The later
MVP-012.4 exception applies only to pending audio captured on the device.

The approved policy is a 10-minute/25-MiB maximum, actual-media validation for
MP3, WAV, M4A and WebM/Opus, no automatic expiration, explicit owner deletion,
owner-editable Customer association, atomic multipart creation, separate non-
replacement audio attachment, seven-day scoped idempotency and independent
`private-notes.read`/`private-notes.write` scopes. Bearer access additionally
requires an unambiguous authenticated user identity; app-only integration
credentials remain denied. MVP-009 is `DONE`: Slices 1-3 are runtime
available and validated, including the isolated Docker/FFmpeg smoke path;
human approval and GitHub merge completed PR #17 at `c0d52fc`. Multiple
independent audio clips remain outside this increment and are planned as
MVP-009.1.

#### MVP-009.1 Multiple Audio Clips (DONE)

MVP-009.1 is `DONE`: Slices 1-3 implement the approved persistence, API and
frontend editor, and Slice 4 release acceptance is complete. It keeps `PrivateNote` owner-private and introduces a bounded
`PrivateNoteAudioClip` collection with stable UUIDs. The approved defaults are
12 clips per note, 60 aggregate minutes and 200 MiB aggregate audio, while
retaining the MVP-009 10-minute/25-MiB per-clip limits. New clips and explicit
clip removals use one parent-ETag multipart Save so PostgreSQL metadata remains
atomic and Cancel does not mutate persisted state. Existing single-audio paths
must never choose a clip implicitly; ambiguous legacy operations return the
documented `private_note_multiple_audio_clips` conflict.

Dictatia remains in development with no production installations or historical
customer data. MVP-009.1 used an additive EF Core schema evolution; development
databases may be recreated and no production backfill, compatibility window or
historical filename recovery was required.

### M5. Map and calendar
- The Customer map plots only the explicitly primary address when it has valid coordinates; secondary locations remain available in address management. Fit the initial Customer-map view to the server-calculated bounds for the matching primary addresses and active filters.
- Customer address forms may request Geoapify suggestions from partial street/locality text. The API server sends only that text and the country code to Geoapify; the user must select a candidate before it fills address fields and coordinates. Saving remains an explicit Customer-address operation, and manual entry remains available when Geoapify is unavailable or unconfigured. Geoapify credentials are server-only and suggestions are rate-limited, uncached and never logged.
- Map tiles are optional. A production deployment may set one HTTPS tile origin and visible attribution at runtime. The same setting applies to the main map and coordinate editors. Missing or invalid settings disable tiles while retaining accessible records and coordinate entry.
- Allow filtering visits by date and opening the activity/customer card.
- Missing coordinates must not prevent customer creation; provide manual location correction.
- Calendar has month/week/day or equivalent, starts weeks on Monday and ends on Sunday, shows past/future Activities and due-date Commitments, permits creating/updating planned visits and uses local timezone correctly. Commitments are optional all-day events controlled by a visibility toggle; date-only due dates remain local calendar dates, and undated Commitments are omitted.
- Cancelling an Activity started in Calendar restores the original date, view and filters after any unsaved-changes confirmation. Creation from Activities and successful saves keep their existing navigation.
- Calendar event cards have animated expanded mouse-hover/keyboard-focus previews on desktop and a dismissible mobile long-press preview; previews are read-only and never write CRM data.
- External calendar sync is **not** required in MVP.

### M6. MVP-015 localization, demo data and release readiness
MVP-015 covers MVP development closure. MVP-015.1 localization and MVP-015.2 demo data are `DONE`. The owner accepted the MVP-015.3 development and private-pilot evidence under the [revised closure criteria](docs/planning/MVP-015.3-RELEASE-READINESS-PLAN.md#8-closure-assessment). MVP-015.3 is `DONE` upon merge of [PR #31](https://github.com/pabl-eks/dictatia/pull/31) and `IN_REVIEW` until integration. The first public release requires separate [qualification and approval](docs/planning/BACKLOG.md#rel-pub-001--first-public-release-preparation). The integrated Conversational Home and Login Experience has no separate increment number.

Sign-in displays feedback from the active authentication flow. Workspace notices and email progress are cleared at session boundaries, and responses from a previous authenticated session cannot repopulate them.
- Provide complete English and Castilian Spanish translations with an accessible language selector on authentication/onboarding and authenticated application screens. Persist a user's preference, localize transactional emails for the recipient, and format dates/numbers for the selected locale without changing UTC/timezone or API semantics. Translate interface/system messages only; do not translate stored CRM text, transcripts or AI output.
- After the first Owner/Admin initializes the workspace, permit an explicit Admin choice to load an optional, versioned, entirely fictional demo dataset. It contains two CommercialGroups with three Customers each, four ungrouped Customers, two Contacts and two Commitments per Customer, and 100 Activities: two of each Activity type per Customer, one historical `COMPLETED` and one `PLANNED` with a past or future start. Date-seeded variation relative to load day must spread completed visits across multiple past months, include both overdue and upcoming planned Activities for every type, and distribute each Customer's Commitments across past and future dates over several months. Demo Activities and Commitment due dates are restricted to Monday-Friday. VISIT and MEETING titles and summaries and Commitment descriptions use distinct fictional customer-specific scenarios. Loading is atomic, one-time and idempotent; it is refused for a non-empty workspace. Skipping leaves the workspace unchanged. Do not seed during startup or migrations. Customer `creationOrigin` is read-only, defaults to `STANDARD`, and reports `HUMAN_CONFIRMED_AI_PROPOSAL` only when an authorized human confirms an AI-proposed Customer.
- Then complete the documented Docker Compose deployment with API, web and PostgreSQL; the worker is optional until background processing demands a separate process.
- Verify private-pilot persistence, health, migrations, restricted HTTPS, local owner setup, installation, representative fictional flows and coordinated backup/restore. Retain controlled Swagger, the scoped credential walkthrough, remaining end-to-end flows, mobile/accessibility and AI-outage fallback in [first public release qualification](docs/planning/BACKLOG.md#rel-pub-001--first-public-release-preparation).
- Local development is documented through reproducible commands; no production secrets appear in examples.

### MVP release acceptance

These scenarios define the MVP functional baseline and the evidence to complete before public release. Private-pilot closure uses the owner-approved [MVP-015.3 criteria](docs/planning/MVP-015.3-RELEASE-READINESS-PLAN.md#8-closure-assessment).
- A user can create a customer, dictate or upload a visit note, correct the extracted fields and save a complete activity.
- The user can recover private audio, transcripts and edited proposals after interruption; essential Customer ambiguity is resolved once before a unified final review, and confirmed related CRM records are committed atomically without duplicates.
- Text or transcribed voice can request supported, authorized structured CRM answers with links. The mobile Home offers one assistant, conventional navigation and deterministic operational indicators.
- A recording captured offline remains visibly device-only until later upload is acknowledged by the server; failures remain retryable without deleting the local recording.
- All activities appear in customer timeline and calendar; geocoded activities/customers appear on map.
- Automated integration tests prove shared access between active Members and denial of inactive, anonymous, insufficient-permission and Member-to-Admin operations.
- Failure of AI provider leaves manual CRUD operational.
- The user can switch the application between English and Spanish, and the selected language is retained across sessions; transactional emails use the recipient's preferred language.
- On a fresh workspace, the Admin may explicitly load 10 fictional Customers and 100 correctly dated Activities once; retry/concurrency does not create duplicates and an existing CRM is not modified.
- CI runs unit, integration, architecture-boundary and frontend smoke tests; critical security checks pass.
- End-to-end demo uses fictional customer data and no live personal data.

## 4. V1 — practical productivity
- **Longer in-app recordings:** start/pause/stop, permission UX, upload progress, interruption recovery where platform permits; document iOS/PWA limitations and consent reminders.
- **Job hardening:** advanced bounded backoff, cancellation, retention cleanup and job metrics beyond the MVP's persisted state, limited safe retries, lease fencing and restart recovery; separate Worker only when justified.
- **Task management:** due dates, filters, reminders and confirmed completion; detect untracked commitments but never mark them completed automatically.
- **Calendar interoperability:** first ICS export/import or subscription, then optionally Google/Microsoft OAuth sync with conflict handling; native device calendar access only through suitable platform adapters.
- **AI visit briefing:** on-demand summary of previous interactions and open commitments, each claim linked to source activity.
- **Privacy settings:** per-user audio retention, delete source audio while keeping approved transcript/summary, export and erase workflow.

### V1 release acceptance
- Restarting the worker does not lose an accepted audio job; retry does not create duplicate visits.
- Calendar export uses valid timezones and stable identifiers.
- Briefing cites original records and distinguishes facts from suggestions.

## 5. V2 — customer intelligence
- **Customer memory:** hybrid structured SQL + pgvector semantic retrieval; source-level citations, membership/role-authorized retrieval before prompt construction, explicit 'insufficient evidence' behavior.
- **Change detection:** compare dated, sourced claims about customer needs, blockers, competitor status and purchasing intent; label inferred changes as hypotheses.
- **Opportunity suggestions:** human-reviewed, evidence-backed proposals, no automatic opportunity creation.
- **Daily recap:** outstanding commitments, unlogged planned visits and upcoming follow-ups.
- **Route planning:** deterministic geospatial/optimization engine (e.g., OR-Tools), optional AI explanation; no LLM-generated distances.
- **Optional full offline/native:** evaluate complete CRM synchronization or Capacitor/mobile packaging based on actual user needs; design sync and conflict resolution before implementation. MVP already supports limited local audio capture.

### V2 release acceptance
- RAG answers cite only authorized source activities; tests cover inactive membership, restricted administrative data and prompt injection.
- Change insights show supporting timestamps and permit dismissal/correction.
- Route optimizer produces deterministic results for fixed inputs.

## 6. Architecture
### Stack
- React + TypeScript + Vite PWA; ASP.NET Core .NET 10 REST/OpenAPI; EF Core + PostgreSQL.
- Leaflet/OpenStreetMap with explicit tile-provider usage policy; calendar component chosen for license compatibility.
- Pluggable STT, LLM and (V2) embedding providers; Ollama/faster-whisper optional adapters, not mandatory runtime dependencies.
- Docker Compose as reference deployment; no Kubernetes, broker, distributed tracing platform or dedicated vector DB in MVP.

### Dependency rule
`API -> Application -> Domain`; `Infrastructure -> Application/Domain` through interfaces. Domain references neither EF Core, HTTP, LLM SDKs nor filesystem APIs. API composes modules; modules communicate via narrow application contracts, not by directly querying another module's tables. Keep shared code minimal.

### Suggested layout
```text
apps/web/
src/Api/
src/Modules/Customers/{Domain,Application,Infrastructure}/
src/Modules/Activities/{Domain,Application,Infrastructure}/
src/Modules/AI/{Application,Infrastructure}/
src/Modules/Calendar/{Application,Infrastructure}/
src/Shared/
src/Worker/                 # when needed
 tests/{Unit,Integration,Architecture,E2E}/
```
A module may use folders rather than separate assemblies until an enforced boundary is needed. Avoid generic repositories, mediator frameworks and event buses unless justified by measured complexity.

### AI ports
`ITranscriptionService`, `IVisitExtractionService`, `IEmbeddingService` (V2); typed request/response contracts, timeouts, cancellation, error classification, retry policy and explicit provider selection. Schema validation occurs in Application; never trust model-produced customer IDs or tool instructions.

### Data and provenance
Current core tables cover Instance, Users, Memberships, Invitations, OtpChallenges, PasswordRecoveryChallenges, Integrations, IntegrationCredentials, Customers, DemoDataSeedRecords, CommercialGroups, CommercialGroupCreationOperations, Contacts, Activities, ActivityContacts, Commitments, PrivateNotes, PrivateNoteAudioClips and AIJobs. MVP-010 adds only the job and private transcript state needed by its approved contract; MVP-012 adds the private proposal and confirmation-idempotency state needed by its approved contract. MVP-015.2 adds only its versioned demo seed marker. No `AIAnalyses` table is mandatory merely because it appeared in an earlier outline. Use one singleton Instance record; do not add a speculative WorkspaceId to every business table. Include UUID keys, creator/modifier/responsible-user attribution as applicable, timestamps, concurrency tokens and required FK/indexes. Integration creator references must be nullable and must not cascade authentication state from the creator user. Integration credentials require an immutable expiration selected at creation between 1 and 1,825 days, defaulting to 365 days. Store only credential hashes and bounded lifecycle metadata; never persist a recoverable API-key secret. Persist only the scoped idempotency data needed for integration, credential, customer and commercial-group creation; no rotation-specific state or `LastUsedAtUtc` is required. Invitations retain normalized email, expiration, closure, revocation and consumption timestamps plus creator attribution; public lifecycle state is derived rather than stored as a status enum. OtpChallenges and PasswordRecoveryChallenges retain only protected purpose-bound digests, bounded attempt/delivery metadata and lifecycle timestamps; challenge state is derived from those values. Enforce one open invitation per normalized email, one active OTP per invitation and one active recovery challenge per normalized email with the approved PostgreSQL constraints and transactional state changes; derive expiration from UTC timestamps rather than a periodic expiration worker. Commercial-group names use a unique normalized value; the customer group foreign key is nullable and restricts deletion. Keep AI proposals separate from confirmed activities and record the confirming user. Activities, Commitments and Customers expose only the read-only, non-sensitive `creationOrigin` values `STANDARD` and `HUMAN_CONFIRMED_AI_PROPOSAL`; the latter is set only by a human-confirmed proposal transaction. Store provider/model, prompt/schema versions and source references in the smallest justified AI persistence model. Use soft deletion only where retention/business requirements justify it; otherwise use explicit cascade/restrict rules.

For MVP-006, the approved Contact creation flow is an additional scoped
idempotency use-case and intentionally extends the idempotency inventory in the
preceding data rule: retain only the seven-day actor/operation/customer/
fingerprint data needed for safe retries, reusing the existing canonicalization
and cleanup mechanism. Contact and customer foreign keys follow their approved
restrictive deletion rules.

### API outline (indicative)
Current `/api/v1` resources include Customers, Contacts, Commercial Groups, Activities, Commitments and Private Notes with audio clips. Calendar Activity and due-date Commitment read operations and Map read operations are documented in the current OpenAPI contract. Other planned surfaces such as AI jobs, proposals/confirmation, structured queries and dashboard must have their paths reviewed in OpenAPI before implementation. Document request/response schemas, paging, authorization and problem details incrementally; do not present planned paths as runtime operations.

## 7. Security, privacy and AI threat model
- Align with OWASP Top 10 (web), OWASP API Security Top 10 and ASVS as verification checklist; use OWASP LLM Top 10 for AI-specific risks. Review against current published versions during implementation.
- Threats: broken object-level authorization, injection, malicious audio/media, unsafe upload paths, exposed API keys, provider data leakage, prompt injection, excessive model cost, unauthorized semantic retrieval and retention mistakes.
- Controls: active-membership, role and integration-permission authorization; explicit cookie/Bearer authentication separation; parameterized EF queries; server-side validation; optimistic concurrency; allowlisted uploads with randomized storage keys outside webroot; anti-CSRF for cookie auth; rate/size limits; secure headers; secret stores/environment injection; least-privilege DB user; dependency scanning and secure logging.
- AI content is **data**, never executable instructions. No model-generated SQL, unreviewed external calls or automatic customer communication.
- Require explicit disclosure of cloud processing and provider-side retention before MVP-011 real processing. MVP keeps original audio private until manual deletion and defines the lifecycle of transcripts/jobs/proposals; configurable retention/export/erasure belongs to V1. Assess GDPR and local recording rules before real-world use.

## 8. Test strategy / definition of done
For **each vertical slice**: unit tests for business rules and extraction normalization; integration tests for PostgreSQL persistence, authorization and API contracts; architecture tests for module boundaries; UI tests for critical user flow; provider contract tests with fake adapters; at least one negative/security case for new externally reachable surfaces.

CI minimum: build, formatting/lint, tests, dependency/secret scanning, Docker image build on release. Never require live paid AI API calls in CI. Maintain a small anonymized golden dataset for AI evaluation (expected fields, omissions, date handling and adversarial transcripts). Model quality is probabilistic: evaluate extraction precision/recall on this dataset instead of asserting exact prose.

A feature is done only when its acceptance criteria, tests, error paths, docs and security considerations are complete. Prefer the smallest solution that satisfies them.

## 9. Non-functional targets (initial, validate empirically)
- Usable mobile layout at 360px width; keyboard and screen-reader accessible controls.
- Normal CRUD API target p95 < 500 ms under light local load, excluding AI/network latency.
- AI processing shows status immediately and does not hold an HTTP connection for full transcription.
- User-configurable upload limit; default conservative cap set after provider/platform testing.
- All timestamps persisted in UTC, with explicit user timezone for display and relative-date interpretation.
- Graceful degradation without configured AI provider.

## 10. Explicit non-goals and deferred decisions
Not in MVP: Kubernetes, microservices, message broker, event sourcing, CQRS framework, multi-tenant SaaS, autonomous agents, advanced RBAC, bidirectional calendar sync, full offline CRM sync, route optimization, persisted cross-session conversation and vector retrieval. Limited offline audio capture, shared calendar and map are mandatory MVP scope. Reconsider deferred capabilities only when a documented requirement and a failing simpler approach justify them.

## 11. Suggested delivery sequence
1. Repository skeleton, local Compose, identity and test harness.
2. MVP-005.1 Customers and Addresses CRUD, shared collaboration, fiscal rules,
   attribution, role/scope and concurrency tests; Contacts follow in a separate
   increment.
3. MVP-005.2 Commercial Groups lifecycle, customer assignment/filtering and
   responsive management UI, after explicit decision reconciliation.
4. Complete Activities, Commitments and the private audio/clip foundation; calendar and map can proceed from CRM entities without AI.
5. Add persistent AI jobs with fake providers, then one approved real adapter and private reviewed proposals with transactional confirmation.
6. Independently add bounded structured queries, a progressive Home/dashboard and limited offline audio capture from their actual CRM, interpretation and recording dependencies.
7. Complete the calendar and map MVP lines and use MVP-015 to verify every mandatory capability, deployment and recovery scenario.

## 12. Open product decisions
- Final project name and trademark/domain availability.
- Deployment-level spend limits and policies beyond the bounded per-job controls in MVP-011.
- Geocoding provider and tile usage terms.
- Provider-side transcript/audio retention and any configurable retention policy beyond the approved MVP manual-deletion and media-size limits.
- Third-party dependency license compatibility review
  (project license: Apache-2.0).

## API evolution by release
### MVP — contract and external access
- Contract-first OpenAPI 3.1; `/api/v1`; first-party PWA is an API consumer.
- MVP-004 establishes inbound Bearer credentials and per-credential permission evaluation. Customer, contact, activity, recording and AI operations become available to integration credentials only in the increments that introduce those resources; explicit human confirmation remains interactive-only and cannot be performed by an integration credential.
- MVP-005.2 adds the commercial-group lifecycle, nullable customer assignment/filter contract and PWA group/customer experience. Slices 1-4 are implemented, approved and merged; MVP-005.2 is `DONE`.
- Deterministic errors, pagination, validation, idempotent retries for critical creates, API contract and authorization tests.

### V1 — outbound integrations
- Optional signed webhooks for `activity.created`, `activity.updated`, `commitment.created` and similar domain events; HMAC signing, retries with exponential backoff, event IDs, delivery logs and replay protection.
- Calendar sync via adapter; OAuth authorization-code flow with PKCE when integrating third-party user accounts.
- Document webhook payload schemas and API deprecation lifecycle; add an integration troubleshooting view.

### V2 — ecosystem
- Optional OAuth 2.0/OIDC authorization for third-party applications if demand warrants; no custom authorization server without strong justification.
- Optional bulk import/export and change-feed endpoints, with cursor semantics and retention policy; only after real integration use cases appear.
- Public SDKs, GraphQL, MCP servers and event brokers are **not** default requirements: add only against documented needs.

### API-first acceptance gates
1. Each resource increment provides a contract-tested script using an inbound integration credential with only that increment's explicit permissions. Confirming an AI-generated record remains an interactive human operation.
2. The web UI uses no privileged private endpoints for these workflows.
3. CI rejects breaking contract drift and tests `401`, `403`, `404`, `409`, `412`, `422` and `429` where applicable, including inactive membership, role/permission denial and shared-record collaboration.
4. Retries cannot duplicate confirmed visits or commitments.

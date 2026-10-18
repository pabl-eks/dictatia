# MVP-007 - Manual Activities and Timeline

**Status:** `DONE - implementation, release validation and human acceptance complete`
**Scope:** MVP-007 only
**Depends on:** MVP-006 Shared Contacts (`DONE`)
**Owner module:** Activities, with narrow Customers and Contacts application contracts
**Date:** 2026-10-18

This document consolidates the approved functional and contract decisions for
manual commercial activities and the cross-customer timeline. Slices 1-4 are
implemented, integrated in the current `main` history and accepted after the
final release review. The implementation includes the domain, persistence,
nested CRUD/security, read-only timeline queries, the protected shared
`timelineReference` anchor, the Activities PWA and the active-member
responsible-user catalogue endpoint. MVP-007.1 is not included.

## 1. Planning evidence and governance

The current repository records MVP-006 Shared Contacts as `DONE`, merged on
`main` at commit `99216f9` and documented by commit `60487cf`. MVP-007 is
integrated on `main` at `9e6f7e9` (the current `HEAD` and `origin/main`), and
the working tree was clean before this documentation-only closure update.
The authoritative contract and generated runtime document were checked during
release validation.

The implementation should be delivered as one vertical increment and one
focused pull request. Internal backend, persistence, frontend and release
activities do not create separate product increments.

The existing shared-workspace, API-first, modular-monolith and human-approval
rules remain binding. Activities must not introduce private ownership,
multi-tenancy, granular RBAC, a generic repository, a worker, a queue or a new
frontend framework.

## 2. Approved functional decisions

The following 24 decisions are consolidated from the approved MVP-007
definition rounds. They are the functional baseline. Additional approved
transport and policy decisions D25-D35 are recorded below.

### D-01 - One Activity entity

Visits, calls, emails, meetings and messages use one `Activity` entity with a
`type` value of `VISIT`, `CALL`, `EMAIL`, `MEETING` or `MESSAGE`. Separate
tables are not introduced.

### D-02 - Opaque identity

Each Activity has a server-generated UUID. Names, summaries, dates and contact
labels are never identifiers.

### D-03 - Required immutable customer association

Every Activity belongs to exactly one existing Customer. `customerId` is
required and immutable after creation.

### D-04 - Shared workspace visibility

Activities are shared CRM records. Creator, modifier and responsible user are
attribution or responsibility data, not ownership or visibility boundaries.

### D-05 - Activity types

The approved activity types are `VISIT`, `CALL`, `EMAIL`, `MEETING` and
`MESSAGE`. They share the same API and persistence model.

### D-06 - Activity states

The only states are `PLANNED`, `COMPLETED` and `CANCELLED`.

### D-07 - Reversible state changes

State transitions are reversible. MVP-007 does not introduce terminal-state
machinery or a complex workflow engine.

### D-08 - Required start, optional end

The start instant is required. The end instant is optional and, when present,
must be equal to or later than the start. There is no maximum duration.

### D-09 - Date/state independence

Past and future activities are allowed, and any approved state may be chosen
for any date. The server does not change state automatically based on time.
The UI may show non-blocking warnings for unusual combinations.

### D-10 - UTC persistence and local editing

Instants are persisted and transported in UTC. The PWA displays and edits them
in the browser's local time zone, including daylight-saving and ambiguous or
non-existent local times. Per-user time-zone configuration is out of scope.

### D-11 - Notes is the long-form content field

`notes` is an optional, manually editable free-text field for observations,
agreements, needs and other commercial context. It is the source text for the
future AI summary increment.

### D-12 - Summary is the short-form content field

`summary` is an optional, manually editable brief synthesis. Future AI work
may propose a Summary, but MVP-007 never requires or invokes AI.

### D-13 - No Description or Result field

Activity has no independent `description` or `result` field. Creating an
Activity with both `notes` and `summary` empty is valid.

### D-14 - Free-text location

`location` is optional free text, useful for visits. MVP-007 does not require
a customer address, map, geocoding or a location provider.

### D-15 - Optional responsible user

The responsible user is optional and persisted as nullable. A new draft
preselects the authenticated user ID, while the server remains the authority
and accepts an explicit `null`. Editing an existing Activity preserves its
responsible user until the user changes it. On merge patch, omission preserves
the current value, `null` clears it and a UUID replaces it only when the target
member is active. If a responsible user is later deactivated, the historical
reference remains and can be reassigned.

### D-16 - Multiple same-customer contacts

An Activity may reference zero, one or many Contacts. Every referenced Contact
must belong to the Activity's Customer. The relation is represented by a
deduplicated join table and is validated atomically.

### D-17 - Cross-workspace and cross-customer isolation

Guessed Customer or Contact identifiers must not expose or mutate an Activity.
An Activity cannot reference a Contact belonging to another Customer.

### D-18 - Three shared timeline scopes

The product provides one reusable timeline experience in three scopes:

1. global workspace timeline;
2. Commercial Group timeline resolved through current Customer membership;
3. Customer-detail Activities timeline.

There is no direct Activity-to-CommercialGroup relationship.

### D-19 - Current group membership

Group-scoped queries resolve membership through Customers and Commercial
Groups at query time. A customer changing groups is reflected in subsequent
queries. Groups with no customers and customers with no activities return
empty states, not errors.

### D-20 - Upcoming and historical sections

The timeline has two independently loaded sections:

- **Upcoming:** `PLANNED` activities whose start is at or after the server
  reference instant.
- **History:** every other activity, including overdue `PLANNED` activities.

An overdue planned activity remains `PLANNED` and displays a visible overdue
indicator; it is never completed or cancelled automatically.

### D-21 - Deterministic section ordering

Upcoming activities are ordered by start ascending and then UUID. History is
ordered by start descending and then UUID. The UUID tie-break makes cursor
progress deterministic.

### D-22 - Independent cursor loading

Upcoming and history use independent opaque cursors, bounded batches and
independent loading/error/end states. The UI does not expose traditional page
numbers for these lists.

### D-23 - Stable temporal reference

The server supplies the temporal reference for a cursor sequence. A cursor
binds the active filters, section, reference instant and last ordering key.
Changing filters, Customer, Group or section starts a new sequence. A refresh
starts a new reference instant so activities can move between sections as time
passes without automatic state mutation.

### D-24 - Integrated editing and navigation protection

Create and edit forms are integrated into the timeline cards or Activities
tab, not separate edit pages. Activity creation uses the central strict
navigation lock from the moment the clean form opens until a successful save or
explicit Cancel; it disables route, Customer, Group, filter, menu and history
navigation without opening a discard dialog. Activity editing retains the
existing dirty-draft confirmation, while any pending mutation blocks all
navigation. All confirmations are custom accessible dialogs, never native
browser dialogs. The browser cannot prevent a user from closing the tab or
typing a new URL; `beforeunload` remains the last-resort protection where
applicable.

### D-25 - Text bounds and patch semantics

`notes` is optional and bounded to 20,000 characters, `summary` is optional
and bounded to 2,000 characters, and `location` is optional and bounded to
500 characters. There are no `description` or `result` fields. Create may
omit or send `null` for each optional text field; an empty string is valid and
remains an empty string after bounded validation. No additional text
transformation is introduced. Over-limit values are validation errors. Merge
Patch omission preserves the current value, while `null` clears an optional
text field. The limits are explicit `maxLength` constraints in OpenAPI.

### D-26 - Responsible-user assignment

The UI preselects the current authenticated user only for a new draft, but the
API keeps the assignment nullable and edits preserve existing values. New
assignments and replacements must target an active member. Historical
references are resolved to a display name through a least-privilege lookup
for the IDs referenced by accessible Activities; an unresolved value is shown
as `Unknown user`, never as a UUID. Existing historical references can be
cleared or replaced. The omitted/null semantics are those defined in D-15 and
are identical for cookie and Bearer callers; an empty string is an invalid UUID
and is not treated as an explicit clear.

### D-27 - Activity mutation permissions and deletion

`activities.write` authorizes Activity creation, update and physical deletion;
there is no separate `activities.delete` permission. Active Admins and
Members may delete through cookies after active-membership and CSRF checks;
Bearer callers with `activities.write` may delete as well. The UI requires an
accessible confirmation, and the API requires the current strong `If-Match`.

### D-28 - Global timeline endpoint

`GET /api/v1/activities` is the read endpoint for global, Commercial Group and
Customer timelines. Customer-nested routes remain the creation and detail
mutation surface. All scopes use the same timeline classification, ordering,
cursor and authorization rules.

### D-29 - Timeline scope selection

`customerId` and `commercialGroupId` are mutually exclusive. Neither selects
the global timeline; only `customerId` selects a Customer timeline; only
`commercialGroupId` selects a Group timeline. Supplying both is a `400 Bad
Request` RFC 9457 validation problem, not an intersection query. The rule is
explicit in the OpenAPI contract.

### D-30 - Cursor consistency policy

Timeline pagination uses opaque keyset cursors with deterministic ordering.
The server supplies one authoritative fixed `asOfUtc` reference for each
incremental sequence, and each cursor is bound to its scope, filters, section,
reference and last ordering key. This is limited consistency, not a strict
database snapshot. Inserts, deletes, status/date/group changes may affect
later results; the client invalidates or resets the affected sequence when the
query context changes or a mutation occurs. An explicit refresh starts a new
sequence and reference instant. Invalid or mismatched cursors are validation
errors. Cursor values do not expose persistence details.

### D-31 - Protected-reference conflicts

Customer or Contact deletion while Activities reference them returns `409
Conflict` with RFC 9457 Problem Details and the stable code
`customer_has_activities` or `contact_has_activities`, respectively. These are
resource-state conflicts, distinct from `422` input validation errors. No
Activity links are silently cleared or cascaded.

### D-32 - Shared timeline reference

Each successful timeline response returns an opaque protected
`timelineReference` (bounded to 2,048 characters), including the first page and cursor continuations. When
neither a cursor nor a reference is supplied, the server creates a new
reference with a bounded 30-minute lifetime and fixes `asOfUtc` for that
scope and normalized filter set. A client may reuse the same reference for
Upcoming and History; the reference is deliberately not bound to a section.
It is bound to Customer/Group scope and the type, status and date filters.
Each section still has an independent cursor. `cursor` and
`timelineReference` are mutually exclusive and produce the stable
`activity_cursor_reference_conflict` `400` Problem Details response. Invalid,
tampered, truncated, context-mismatched or expired references are generic
`422` validation errors. Possessing a reference never bypasses authentication,
active-membership or integration-scope checks.

### D-33 - Required Activity title

Every new Activity requires a trimmed, non-blank `title` of at most 200
characters. It is the primary identifier shown on cards and appears first in
create and edit forms. Existing rows are backfilled deterministically from
their type and UTC start (`TYPE — yyyy-MM-dd HH:mm UTC`) before the column is
made non-null; the migration does not overwrite other fields.

### D-34 - Creation UX and searchable selectors

Business-entity creation forms use the central strict creation lock, including
Customers, Contacts, Addresses, Commercial Groups and Activities. Invitations,
Users and Integrations remain administration workflows: their mutation state
blocks duplicate submits and preserves errors, while their existing admin
navigation behavior is unchanged. Activity selectors use the shared accessible
combobox pattern. Static enums are filtered locally; customer, Contact and
responsible-user catalogues use authorized paged endpoints and load every page
needed to avoid silently hiding options. Typing uses the same endpoints' bounded
server-side `q` search with debounce, pagination and stale-response guards;
selected values remain available when they fall outside the current result page.
The initial full-catalogue load remains a documented trade-off, while the
interactive search path avoids limiting users to the first 100 options.

### D-35 - Activity types and duration UX

`VISIT`, `CALL` and `MEETING` expose a required start and an optional duration
editor in the PWA. `EMAIL` and `MESSAGE` are point-in-time activities and do
not require a duration. The API and database persist only `startsAtUtc` and
nullable `endsAtUtc`; duration is derived from those UTC instants and is not a
wire or persistence field. A duration change recalculates the end from the
start, while editing non-temporal fields preserves the exact existing end
instant, including sub-minute precision. Clearing duration sends a null end.

New creation forms start without a selected type. Until the user manually
selects a status, `VISIT`/`CALL`/`MEETING` suggest `PLANNED` and
`EMAIL`/`MESSAGE` suggest `COMPLETED`; editing never applies this suggestion.
Completing a new elapsed activity without a duration proposes elapsed time to
the current instant. A future start leaves duration empty and reports a clear
validation message; email and message activities never receive this proposal.
The backend accepts every status/type combination and remains the final
validation authority.

## 3. Approved Activity model

The domain model contains only fields required by the approved behavior:

| Field | Approved rule |
|---|---|
| `id` | Server-generated UUID |
| `customerId` | Required and immutable UUID |
| `title` | Required trimmed text, maximum 200 characters |
| `type` | `VISIT`, `CALL`, `EMAIL`, `MEETING` or `MESSAGE` |
| `status` | `PLANNED`, `COMPLETED` or `CANCELLED` |
| `startsAtUtc` | Required UTC instant |
| `endsAtUtc` | Nullable UTC instant, not before start |
| `notes` | Nullable text, maximum 20,000 characters |
| `summary` | Nullable text, maximum 2,000 characters |
| `location` | Nullable text, maximum 500 characters |
| `responsibleUserId` | Nullable active-member reference; historical values remain after deactivation and resolve to a display label |
| attribution | Existing actor-XOR creator/modifier fields |
| `createdAtUtc` / `updatedAtUtc` | Server-generated UTC timestamps |
| `concurrencyToken` | Opaque strong-concurrency token |

`ActivityContact(ActivityId, ContactId)` is the only additional relationship
required for the approved multiple-contact behavior. The join row also stores
the non-public `CustomerId` integrity discriminator. Its duplicate-preventing
primary key remains `(ActivityId, ContactId)`, while composite foreign keys
`(ActivityId, CustomerId)` and `(ContactId, CustomerId)` bind both references
to the same Customer.

## 4. Reviewed contract staged for implementation

The following paths are approved in the authoritative OpenAPI document. The
read-only timeline paths, nested CRUD/detail paths and active-user catalogue
are runtime-implemented; the PWA consumes these same versioned operations.

```text
GET    /api/v1/activities
GET    /api/v1/customers/{customerId}/activities
POST   /api/v1/customers/{customerId}/activities
GET    /api/v1/customers/{customerId}/activities/{activityId}
PATCH  /api/v1/customers/{customerId}/activities/{activityId}
DELETE /api/v1/customers/{customerId}/activities/{activityId}
GET    /api/v1/users/active
```

The global GET is read-only. Creation from the global UI selects a Customer
and then uses the nested POST, so there is one creation operation and one
authorization path.

Approved global query parameters:

```text
customerId
commercialGroupId
type
status
fromUtc
toUtc
section=upcoming|history
cursor
timelineReference
limit
```

`customerId` and `commercialGroupId` are mutually exclusive. Neither selects
the global timeline; exactly one selects the corresponding scope. Supplying
both returns `400 Bad Request` with a stable RFC 9457 validation problem. The
Customer-nested endpoint derives its scope from the parent identifier and does
not permit a conflicting filter.

A successful list response contains `items`, `nextCursor`,
`timelineReference`, `hasMore`, `asOfUtc` and `section`. The same protected
reference can initialize either section, while each section has its own
opaque cursor. A cursor continuation returns the same reference and binds
section, filters, `asOfUtc` and the last ordering tuple; no generic cursor
framework is required. References expire after 30 minutes.

Mutation headers and responses follow existing API conventions:

- `ETag` on detail and successful mutation responses;
- required `If-Match` for PATCH and DELETE;
- cookie CSRF for POST/PATCH/DELETE;
- required 16-128 character `Idempotency-Key` for POST, with seven-day actor,
  operation, customer and payload scope;
- `201 Created` plus `Location` for a new Activity;
- `200 OK` for an identical idempotent replay;
- `204 No Content` for successful deletion;
- RFC 9457 responses for `401`, `403`, `404`, `409`, `412`, `422`, `428` and
  `429` as applicable.

Stable conflict codes are `idempotency_conflict`, `customer_has_activities`,
`contact_has_activities` and `activity_cursor_reference_conflict`. Invalid
assignees, foreign Contacts, malformed filters and invalid cursor/reference
context are `422` validation errors. The global filter conflict
(`customerId` plus `commercialGroupId`) and the mutually exclusive
`cursor`/`timelineReference` combination are documented `400` validation
problems.

## 5. Authorization and integrity baseline

The following security behavior reuses the existing architecture:

| Operation | Active Admin cookie | Active Member cookie | Bearer `activities.read` | Bearer `activities.write` |
|---|---:|---:|---:|---:|
| Global/customer activity read | Allow | Allow | Allow | Does not imply read |
| Create/update activity | Allow + CSRF | Allow + CSRF | Deny | Allow |
| Delete activity | Allow + CSRF | Allow + CSRF | Deny | Allow |

Every protected request revalidates active membership. Bearer authentication
has precedence over cookies and invalid Bearer credentials never fall back to
the browser session. Object authorization checks the Customer, Activity and
every Contact reference server-side.

Customer deletion is blocked while Activities exist. Contact deletion is
blocked while an ActivityContact reference exists. Neither operation silently
cascades or clears historical associations. All reference checks and Activity
mutations are transactional.

Activities are owned by the Activities module. Customer and Contact existence
and access use narrow application contracts; Activities does not reach into
another module's `DbSet` or UI state.

`GET /api/v1/users/active` is the minimal responsible-user catalogue. Active
cookie members may read it, and Bearer callers require `activities.read`;
`activities.write` alone does not imply read access. It returns only active
workspace users with identifier, display name and email. Activity responses
also resolve only the responsible IDs referenced by the returned Activities
through an authorized, least-privilege lookup that includes retained inactive
user rows. During loading the UI uses a neutral placeholder; an unresolved
value is displayed as `Unknown user`, never as a UUID, and is never silently
reassigned.

## 6. Timeline and PWA behavior

The main navigation includes an `Activities` entry. The same timeline component
is parameterized by scope:

- global scope identifies the Customer on every card;
- Group scope shows the current Group filter and Customer on every card;
- Customer scope is fixed to the active Customer and may omit the repeated
  Customer label.

The component renders Upcoming and History as separate vertical card lists.
Each list has independent loading, retry, empty and end-of-results states.
Appending a page never duplicates an existing UUID. Changing scope, filters,
Customer, Group or section clears both loaded sequences and starts fresh
cursors.

Cards show the required Title as the primary label, plus a type-specific
Lucide icon, status, local date/time, Customer where relevant, Summary or an
excerpt of Notes, responsible user when present, linked Contacts and an
overdue indicator. A duration is shown only when both instants exist.
Expanding a card reveals full Notes and Summary without creating a separate
edit page.

The create form uses the existing Contacts form patterns. From a Customer
scope the Customer is fixed; from global or Group scope a Customer is selected
before the nested POST is issued. A Group never substitutes for the required
Customer association.

The form protects all exits using the existing central navigation mechanism:
tab changes, Customer and Group selection, filter changes, list navigation,
logout and other actions that would unmount the draft. Activity creation is
strictly locked from opening (even while clean) until a successful save or an
explicit Cancel; controls are disabled and no discard dialog is opened for
blocked navigation. Activity editing retains the dirty-draft confirmation.
A pending save blocks navigation and cancellation until the mutation reaches
a safe state. No native `alert` or `confirm` is introduced.

All MVP-007 entity creation and editing forms use the shared frontend
`EntityFormDialog` pattern also used by Customers, Addresses, Contacts and
Commercial Groups. It provides the centered responsive overlay, `sm`/`md`/`lg`
variants, body scroll lock, an internally scrollable form body with visible
actions, initial focus, keyboard trapping, focus restoration and Escape
handling. `ConfirmationDialog` is the single higher-priority layer for dirty
discard decisions. Creation remains strictly locked from opening; clean edits
may close, dirty edits require confirmation and pending mutations block close
and navigation. This is a UI convention only and does not change Activity API,
persistence or authorization behavior.

When a new `VISIT`, `CALL` or `MEETING` transitions to `COMPLETED` with no
duration, the UI proposes elapsed time to the current instant if it is not
before the start; an existing end value is preserved exactly. A future start
leaves the duration/end blank and shows a clear validation message. `EMAIL` and
`MESSAGE` never receive a duration proposal. The server remains free of
automatic completion behavior.

The PWA edits `datetime-local` values in the browser's local time zone and
persists UTC instants. The browser's default interpretation is used for the
ambiguous repeated hour at a daylight-saving transition; `datetime-local`
cannot select between the two occurrences. A local time that does not exist in
a daylight-saving gap is rejected when the browser round-trip detects it.

## 7. Persistence and migration proposal

The additive migration should create, in dependency order:

1. `Activities` with the required bounded `Title` (maximum 200 characters),
   UUID key, timestamps, attribution and concurrency token. Existing rows are
   deterministically backfilled from `Type` and `StartsAtUtc` before the
   column becomes non-null;
2. restrictive Customer foreign key and indexes for timeline ordering;
3. `ActivityContacts` with its duplicate-preventing composite key, technical
   CustomerId discriminator and restrictive composite foreign keys to both
   Activity and Contact ownership keys;
4. indexes for Customer, Contact, type, status and start time.

The incremental `ActivityTypes` migration expands the existing PostgreSQL type
check constraint to the five approved values without changing existing rows or
adding a duration column.

No direct Activity-to-CommercialGroup foreign key or automatic data backfill is
introduced. CustomerId on `ActivityContacts` is an integrity discriminator,
not a public relationship or a second Activity ownership model. The composite
foreign keys use restrictive/no-action deletion and update behavior: a direct
CustomerId change on an Activity or Contact referenced by a link is rejected.
A reverse migration removes only the new tables, constraints and indexes in
dependency order.

## 8. Implementation plan by vertical slice

MVP-007 remains one functional increment, but implementation is organized into
four reviewable vertical slices. Each slice must leave the repository
buildable and must reuse the existing Customers/Contacts, authentication,
Problem Details, ETag, idempotency and frontend navigation patterns. No slice
changes the approved OpenAPI surface without a documented contract review.

### Slice 1 - Activities foundation and persistence

**Objective:** establish the shared Activity domain and durable integrity
rules without exposing incomplete HTTP behavior.

**Scope and affected modules:** add `Activities/Domain/Activity.cs` and
`ActivityContact.cs`, application validation for type/status/date/text bounds,
and EF mapping in `Identity/Infrastructure/DictatiaDbContext.cs`; add one
additive migration under `Identity/Infrastructure/Migrations/` for Activities
and the restrictive `ActivityContact` relationship. Reuse the existing
canonical JSON/idempotency model and cleanup host rather than introducing a
generic operation subsystem; store the activity id and customer target in the
existing scoped operation record only after confirming its fields remain
semantically safe for `activity.create`.

**Dependencies:** MVP-006 Contacts and Customers application contracts,
existing singleton database, active-membership authorization primitives and
the staged Activity schemas.

**Contract surface:** no new operation beyond the staged `Activity`,
`CreateActivityRequest`, `ActivityMergePatch`, `ActivityTimelineResponse`,
`ActivityType`, `ActivityStatus` and `ActivitySection` schemas.

**Acceptance:** valid shared Activities persist with UUID identity, immutable
Customer, nullable optional fields and actor-XOR attribution; invalid dates,
bounds, duplicate Contact ids, foreign Contacts and cross-customer references
fail atomically; restrictive foreign keys prevent orphaned links and customer
or contact deletion while referenced.

**Tests and validation:** domain tests for bounds, dates, reversible states
and omitted/null/empty semantics; PostgreSQL migration-from-empty and upgrade
tests; FK/index and duplicate-join tests; transaction rollback tests; build,
format and contract tests.

**Risks and finish condition:** the main risk is accidentally reaching into a
Customers or Contacts `DbSet` from Activities. The slice finishes only when
module boundaries, migration `Up`/`Down`, indexes and rollback behavior are
verified against PostgreSQL and no runtime endpoint is exposed prematurely.

**Implementation record (2026-10-17):** Slice 1 is implemented in the
Activities domain and Identity persistence boundary. `Activity` and
`ActivityContact` enforce the approved value bounds, UTC instants, immutable
Customer identity, reversible type/status values, actor-XOR attribution and
duplicate-safe association identity. `ActivityContact.CustomerId` is a
technical discriminator. `DictatiaDbContext` maps composite alternate keys
and restrictive composite foreign keys so PostgreSQL, rather than
caller-supplied IDs alone, is the final cross-customer integrity authority.
Direct updates to the CustomerId of a referenced Activity or Contact are
rejected by the restrictive composite keys. Migration
`20261017085941_ManualActivitiesFoundation` is additive and reversible.
Activities does not query Customers or Contacts `DbSet`s. Unit and PostgreSQL
integration tests cover the domain limits, migration upgrade, persistence,
duplicate and missing references, direct SQL and EF cross-customer rejection,
restrictive deletion and update behavior, optimistic concurrency and
concurrent association/reference changes. No HTTP endpoint, authorization
handler, idempotency operation or frontend path is runtime available in this
slice.

### Slice 2 - CRUD, references and security

**Status:** Implemented and accepted. The nested create, detail, update and
delete operations are runtime-available. The two collection GET operations
were intentionally deferred to Slice 3 and are implemented by the timeline
query foundation described below.

**Objective:** deliver the complete nested Activity lifecycle with shared
authorization, idempotent creation and optimistic concurrency.

**Scope and affected modules:** add `Activities/Api/ActivityContracts.cs` and
`ActivityEndpoints.cs`, application commands/services and narrow Customers/
Contacts existence/authorization ports. Implement nested `GET/POST` and
`GET/PATCH/DELETE` routes, Contact association replacement, optional
responsible-user assignment, Problem Details mapping and the existing CSRF/
Bearer-vs-cookie precedence.

**Endpoints and schemas:**

- `POST /api/v1/customers/{customerId}/activities`;
- `GET|PATCH|DELETE /api/v1/customers/{customerId}/activities/{activityId}`;
- `CreateActivityRequest`, `ActivityMergePatch` and `Activity`;
- `Idempotency-Key` for POST, `ETag` on reads/mutations and required
  `If-Match` for PATCH/DELETE.

**Dependencies:** Slice 1, existing `CustomerActor`/active-membership checks,
Contact ownership contract, idempotency canonicalization/cleanup and RFC 9457
middleware.

**Acceptance:** Admins and Members can create/update/delete shared Activities
with cookie CSRF; Bearer `activities.write` can create/update/delete while
`activities.read` is independently required for reads; write-only callers
cannot read. Replays converge, conflicting fingerprints return
`idempotency_conflict`, stale/missing ETags return `412`/`428`, and invalid
responsible or Contact references produce no partial write. Customer and
Contact deletion returns the documented `409` reference codes.

**Tests and validation:** positive Admin/Member and two-member collaboration
tests; inactive/anonymous/insufficient-scope and invalid-Bearer-fallback
tests; CSRF, malformed-id, payload-bound and safe-error tests; sequential and
concurrent idempotency replay/conflict tests; ETag and no-partial-write tests;
OpenAPI operation/security/header tests; full backend build and unit suite.

**Risks and finish condition:** object-level authorization must be checked for
the route Customer, Activity and every Contact, not inferred from labels or
creator attribution. The slice finishes when all nested lifecycle paths pass
the contract and PostgreSQL integration matrix without exposing PII or SQL
constraint text.

**Implementation record:** `Activities/Application/ActivityService.cs` owns
the transaction boundary, contact-reference validation and idempotent create;
`Activities/Api/ActivityEndpoints.cs` maps cookie and Bearer authorization,
CSRF, Problem Details and strong ETags. Activity references reuse the existing
Customers idempotency operation store with the `activity.create` operation
scope. Composite `ActivityContact` foreign keys remain the final
cross-customer integrity guarantee. Customer and Contact deletion checks now
return `customer_has_activities` and `contact_has_activities` without
cascading links. Runtime OpenAPI metadata is reconciled for the implemented
mutation/detail and collection GET operations. Activity scalar and
Contact-association changes share
the same persisted `ConcurrencyToken`: contact-only replacements rotate the
strong ETag in the Activity transaction, and stale updates or deletes are
rejected without partial changes. PostgreSQL integration coverage exercises
exclusive replacement, concurrent Member updates, scalar/contact ordering and
stale mixed-patch atomicity.

### Slice 3 - Timeline queries and cursor consistency

**Objective:** expose one reusable query implementation for global, Customer
and current Commercial Group timelines with deterministic incremental loading.

**Scope and affected modules:** add `Activities/Application/ActivityQueryService.cs`
and query contracts; implement the read-only global route and the nested
Customer list route using one query pipeline. Add filters for type, status and
UTC date range, Upcoming/History classification, a protected shared
`timelineReference`, opaque query-bound keyset cursors and stable UUID
tie-break ordering.

**Endpoints and schemas:**

- `GET /api/v1/activities` with optional mutually exclusive `customerId` or
  `commercialGroupId`;
- `GET /api/v1/customers/{customerId}/activities` with equivalent timeline
  semantics;
- `ActivityTimelineResponse` with `timelineReference`, `ActivitySection` and
  cursor/filter parameters.

**Dependencies:** Slices 1-2, indexed Activity/Contact/Customer data and the
Commercial Group membership application contract; no Activity-to-Group FK.

**Acceptance:** no scope filter means global, exactly one filter selects its
scope and both return `400` RFC 9457 Problem Details. Upcoming is planned and
not before `asOfUtc`; History contains all other records, including overdue
planned Activities. Ordering is deterministic, each section has independent
cursors, and cursor reuse with changed scope/filter/section is rejected.
Concurrent inserts, deletes, status/date/group changes are documented as
limited consistency; explicit refresh starts a new sequence. A shared
reference can initialize both sections while section cursors remain
independent.

**Tests and validation:** query unit tests for filter exclusion, classification
and ordering; PostgreSQL pagination and index tests; global/customer/group
object-authorization and empty-state tests; cursor tamper/context mismatch,
late-response and duplicate-prevention tests; concurrent mutation tests;
Redocly and contract/runtime comparison checks; runtime comparison is now
covered for the implemented query and mutation/detail subset.

**Risks and finish condition:** keyset cursor encoding must remain opaque and
must not leak persistence details. The slice finishes when both endpoints use
the same query semantics and all cursor, scope and concurrent-change tests are
green.

**Implementation record:** `Activities/Application/ActivityQueryService.cs`
executes both timeline routes through one PostgreSQL query pipeline. It applies
Customer and current Commercial Group scope filters, type/status/date filters,
Upcoming/History classification and keyset predicates before materialization.
Cursors and timeline references are versioned, query-bound and protected with
separate ASP.NET Data Protection purposes. A reference carries the fixed
`asOfUtc`, normalized scope/filters and a bounded 30-minute expiry; it is not
bound to a section. Cursors carry the reference and their last
`(StartsAtUtc, Id)` position. The response fetches at most `limit + 1` rows,
never uses OFFSET, and returns an opaque continuation cursor when more rows
exist. Independent section cursors remain separate, while requests using one
reference preserve the same `asOfUtc` across Upcoming and History. Invalid,
tampered, context-mismatched and expired references are generic validation
errors; authentication and scope checks run on every request. No migration or
new index was needed:
the existing Activity `(CustomerId, StartsAtUtc, Id)`, `StartsAtUtc` and status
indexes, together with the Commercial Group customer index, support the
bounded predicates without materializing the collection or introducing an
Activity-to-Group relation.

### Slice 4 - Activities PWA experience (implemented and accepted)

**Objective:** make the approved Activity lifecycle and timeline usable from
the same API without introducing a second business path or navigation model.

**Scope and affected modules:** `src/frontend/src/Activities.tsx` provides the
shared timeline/cards and integrated create/edit/delete forms; `App.tsx` and
`styles.css` add the main Activities entry, Customer Activities tab, filters
and independent Upcoming/History loading. It reuses the existing navigation,
CSRF/ETag/idempotency, focus and icon/accessibility conventions.

**Endpoints and schemas:** consume only the runtime-reconciled global and
nested Activity routes plus `GET /api/v1/users/active`; the browser sends
opaque IDs, ETags, If-Match, CSRF and Idempotency-Key headers and never performs
authorization decisions locally.

**Dependencies:** Slices 2-3, existing Customers/Contacts/Groups UI and
navigation/draft isolation protections; no new framework or dependency.

**Acceptance:** the main and Customer-detail timelines share rendering and
query semantics; cards identify the Customer where needed, show status/overdue
state and support accessible expand/edit/delete confirmation. Loading, empty,
validation, authorization, network, stale-ETag and rate-limit states preserve
the correct draft and route. Changing scope, filters or customer resets both
cursor sequences; pending saves block navigation and late responses cannot
overwrite another Customer's Activity.

**Tests and validation:** focused React Testing Library/Vitest coverage covers
the shared timeline reference, independent cursor loading, activity creation,
type/date handling and navigation protection. The complete release matrix is
recorded below; all automated checks pass.

**Implementation record:** the PWA code and focused regression tests are
integrated in `main`. Automated validation found no draft or response
contamination between Customer routes. Browser-based responsive review was
not available in the execution environment and remains a non-blocking manual
follow-up.

### Cross-slice release gate

The increment is complete: all four slices are integrated on `main`,
Testcontainers verified migrations from an empty PostgreSQL database and the
integration suite passed, the runtime OpenAPI activity surface was checked
against the authoritative contract, security and abuse tests passed,
frontend/backend checks passed and `git diff --check` is clean. The local
persistent PostgreSQL migration history could not be queried because no
server was listening on `127.0.0.1:5432`; this does not affect the
Testcontainers evidence. No slice authorizes MVP-007.1 AI summaries or
Dashboard/Home Overview.

## 9. Approved acceptance criteria

These criteria are the approved release-review target. Slices 1-4 provide the
corresponding runtime and PWA paths, and the final validation and human
acceptance are complete.

1. Active Admins and Members can create, list, retrieve, update and delete
   manual `VISIT`, `CALL`, `EMAIL`, `MEETING` and `MESSAGE` activities
   according to the approved deletion matrix.
2. A second active Member sees and updates an Activity created by the first.
3. Type and status values are bounded, and all approved status transitions are
   reversible.
4. The PWA derives optional duration from UTC start/end instants for
   VISIT/CALL/MEETING, treats EMAIL/MESSAGE as point-in-time activities,
   preserves exact existing ends on non-temporal edits and adds no duration
   field to the API or database.
5. `title` is required, trimmed, non-blank and at most 200 characters; it is
   visible as the primary Activity label and existing rows receive a
   deterministic migration title.
6. `startsAtUtc` is required; `endsAtUtc`, when present, is not earlier than
   the start; past and future dates are accepted.
7. UTC persistence and local browser editing handle daylight-saving,
   ambiguous and non-existent local times without changing the stored instant.
8. Activities may be created with empty Notes and Summary; no Description or
   Result field exists.
9. Notes, Summary and Location enforce maxima of 20,000, 2,000 and 500
   characters respectively, with the approved omitted/null/empty semantics.
10. Responsible users are nullable; creation preselects the authenticated user,
   editing preserves the existing value, and new assignments require an active
   member while inactive historical values resolve to a display name.
11. Multiple Contacts can be attached only when every Contact belongs to the
   Activity's Customer; invalid references produce no partial write.
12. Global, Group and Customer timelines use the same reusable component and
    reflect current Customer-to-Group membership.
13. Upcoming and History classify activities using the server reference
    instant; overdue planned activities remain planned and are visibly marked.
14. Upcoming ordering is ascending and History ordering is descending, each
    with a UUID tie-break.
15. Each section supports bounded independent cursor loading, retry, end state,
    duplicate prevention and stale-response isolation.
16. Changing filters, Customer, Group or section resets cursors and loaded
    state without leaking another scope's activities.
17. Timeline references retain a fixed server `asOfUtc` across both sections
    for the same scope and normalized filters, expire after a bounded lifetime,
    are opaque and query-bound, and do not grant access.
18. Cursor sequences remain independent per section, retain the shared
    reference and last ordering key, and document limited (not snapshot)
    behavior under concurrent inserts, deletes and mutations.
19. POST creation is actor-isolated and idempotent; an equivalent replay does
    not create a duplicate and a conflicting fingerprint returns `409`.
20. PATCH and DELETE require the current strong ETag and reject missing or
    stale tags without side effects.
21. Cookie mutations require CSRF; Bearer read and write scopes remain
    independent; inactive, anonymous and insufficient callers are denied.
22. Customer and Contact protected-reference rules return `409` with
    `customer_has_activities` or `contact_has_activities` and prevent silent
    cascades or orphaned Activity links.
23. Creator, modifier and responsible-user attribution is retained without
    becoming an authorization boundary.
24. The PWA provides integrated creation/editing, required Title cards,
    Notes before the smaller Summary field, accessible expandable cards,
    responsive layouts, strict creation locks, differentiated edit confirmation
    and custom deletion confirmation. Selectors expose the shared accessible
    searchable-combobox behavior.
25. Customers, Contacts, Addresses, Commercial Groups, sidebar behavior and
    session reset behavior have no regressions.
26. Empty, loading, validation, authorization, network, stale-ETag and rate
    limit states are exposed through RFC 9457-compatible UI handling, including
    the friendly end-date validation message.
27. Runtime OpenAPI, PostgreSQL migrations, backend tests and frontend tests
    match the approved contract; the responsive manual demonstration remains
    a non-blocking follow-up because no browser session was available.

## 9.1 Final release validation (2026-10-18)

The closure checks were executed from source on `main`:

- `dotnet build Dictatia.slnx --configuration Release` — passed with zero
  warnings and errors.
- `dotnet test Dictatia.slnx --configuration Release` — passed: 13 contract,
  71 unit and 132 PostgreSQL/Testcontainers integration tests.
- `dotnet format Dictatia.slnx --verify-no-changes --no-restore` — passed.
- `dotnet ef migrations has-pending-model-changes --project
  src/backend/Dictatia.Api --configuration Release --no-build` — no pending
  model changes. The migration list includes the Activities foundation,
  title and type migrations. A persistent local migration-history query was
  unavailable because `127.0.0.1:5432` was not listening.
- `npx --yes @redocly/cli@latest lint contracts/openapi/dictatia-v1.yaml` —
  passed. Contract tests and the integration OpenAPI endpoint test cover the
  Activity paths, parameters, schemas, security alternatives and responses;
  no runtime contract incompatibility was found.
- `npm test -- --run` — passed: 4 files and 100 tests.
- `npm run lint` and `npm run build` — passed.
- `git diff --check` — passed; no whitespace errors.

Docker Desktop was available and the PostgreSQL/Testcontainers suite passed.
No browser session was available for a visual responsive demonstration; this
is recorded as a non-blocking manual follow-up and not as an automated pass.

## 10. Required test matrix

### Backend and contract

- Unit tests for normalization, bounds, nullable content, date validation,
  transitions, cursor parsing and filter combinations.
- Contract tests for operations, schemas, security alternatives, headers,
  cursor responses and Problem Details.
- Authorization tests for Admin, Member, inactive membership, anonymous,
  `activities.read`, `activities.write` and invalid Bearer fallback.
- ETag, idempotency replay/conflict and concurrent mutation tests.

### PostgreSQL/Testcontainers

- Empty and upgrade migrations.
- Restrictive Customer and Contact references.
- Duplicate ActivityContact prevention.
- Customer/Contact deletion conflicts.
- Concurrent Activity creation, update, deletion and reference changes.
- Stable cursor ordering and scope/filter isolation.

### Frontend

- Global, Group and Customer timeline loading and empty states.
- Independent upcoming/history cursor loading and retry.
- Filter reset, Customer/Group changes and late-response isolation.
- Activity create/edit/delete, stale ETags and duplicate submits.
- Navigation protection, draft preservation, accessible cards and keyboard
  operation.
- Local/UTC conversion across daylight-saving boundaries.
- Regression coverage for Customers, Contacts, Addresses, Groups and sidebar.

## 11. Explicit exclusions and future increments

### MVP-007.1 - AI-generated Activity Summaries

MVP-007.1 is a separate increment depending on MVP-007. It proposes `summary`
from the current form `notes`, including unsaved Notes, only after the user
explicitly requests it. The user reviews, edits, accepts or discards the
proposal; AI never writes a business record automatically. Slices 1-2 now
implement the reviewed non-persisted API/application boundary and a
server-only OpenAI Responses API adapter with AI disabled by default. The
Activity-form/PWA flow, provider retention disclosure, cost review and final
release hardening remain pending for that increment.

MVP-007 does not add an AI button, endpoint, SDK, provider credential, worker
or generation service.

### Future Dashboard / Home Overview

The dashboard is a future product capability, not MVP-007 or MVP-007.1. It may
later summarize upcoming, overdue and recently completed activities,
commitments and other commercial indicators. No dashboard page, aggregation
endpoint, metrics infrastructure or reporting model is introduced here.

## 12. Approved decisions and remaining implementation details

Decisions D25-D31 above are explicitly approved. No functional or public
contract decision remains blocking. The exact operation IDs, cursor encoding,
database indexes and frontend wording remain implementation details and must
preserve the approved behavior; they do not authorize runtime work by
themselves.

## 13. Definition of Ready and implementation boundary

MVP-007 moved to `DONE` after the functional and contract decisions were
approved, Slices 1-4 were integrated, the release matrix passed and the user
approved closure. The authoritative OpenAPI document is reconciled with the
runtime Activity paths and the implementation remains within the approved
scope.

MVP-007.1 is `IN PROGRESS` with Slices 1-2 implemented outside this MVP-007
baseline; its Activity-form/PWA slice and release review remain pending. The
Dashboard remains a future planning item and was not started.

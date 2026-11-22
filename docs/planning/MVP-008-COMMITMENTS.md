# MVP-008 - Commitments

**Status:** `DONE - Slices 1-3 implemented, validated and accepted`
**Scope:** MVP-008 only
**Depends on:** MVP-007 Manual Activities and Timeline (`DONE`)
**Owner module:** Commitments, with narrow Activities, Customers and Identity
application contracts
**Date:** 2026-10-18

This document is the approved functional, security, persistence and API-first
baseline for shared Commitments. The explicit human approval recorded for this
increment moved it to `READY`; Slices 1-3 are implemented and the complete
release validation has passed. The backend domain, runtime endpoints, EF model,
additive migration and workspace UX are implemented. MVP-008 is one functional
increment; the implementation steps below are internal vertical slices and do
not create separate product increments or approval gates.

## 1. Scope and governance

Commitments are shared workspace records that make concrete follow-up work
trackable. They may be created independently or associated with an existing
Activity and/or Customer. A Commitment is never private to its creator, and a
technical integration credential does not gain authority beyond its explicit
permission.

The approved increment includes:

- shared Commitment create, list, retrieve and update operations;
- assignment to an active workspace member, with historical attribution;
- optional due dates, Activity association and Customer association;
- bounded deterministic queries, strong ETags and retry-safe creation;
- Activity/customer UI integration and the required accessibility/error
  states;
- PostgreSQL persistence, contract tests, authorization tests and release
  reconciliation.

It excludes reminders, notifications, calendar synchronization, automatic or
AI-created commitments, recurring work, private ownership, soft-delete
semantics, a new workspace model and speculative infrastructure. A user-approved
post-acceptance correction adds Admin-only physical deletion of a Commitment in
any status, with CSRF and a current ETag; Members and Bearer integrations remain
unable to delete.

The authoritative OpenAPI file contains the reviewed Commitments paths and
schemas, and the generated runtime document exposes the same backend surface.
The release review recorded the contract/runtime, migration, PostgreSQL,
security and frontend checks described below.

## 2. Approved domain decisions

### D-01 - Shared Commitment model

Each Commitment has a server-generated UUID, required trimmed `description`
(maximum 2,000 characters), required `category`, required `assignedUserId`,
optional calendar `dueDate`, a `status`, optional immutable `activityId`,
optional immutable `customerId`, UTC timestamps, actor-XOR creator/modifier
attribution and an opaque concurrency token. The singleton deployment model
remains authoritative; no public `workspaceId` is added to every row.

Categories are `TASK`, `FOLLOW_UP`, `DELIVERABLE` and `OTHER`. No category
hierarchy or custom taxonomy is introduced in this increment.

### D-02 - Status lifecycle

The only statuses are `OPEN`, `COMPLETED` and `CANCELLED`. Creation always
starts in `OPEN`; status is not accepted as a create override. `OPEN` may
transition once to either terminal status. `COMPLETED` and `CANCELLED` are
terminal: they remain readable, but PATCH is rejected with the stable
`commitment_terminal` conflict and cannot reopen or mutate the record.

Due dates do not change status automatically. Past due dates are valid and do
not create reminders, notifications or background work.

### D-03 - Responsible member

`assignedUserId` is required and must identify an active member at assignment
time. The responsible member may differ from the creator. Authorized Admins
and Members may assign or reassign a Commitment through PATCH. If a member is
later deactivated, the historical reference is preserved and resolved to a
safe display label when possible; it is never silently cleared. An authorized
update may assign a different active member.

### D-04 - Activity and Customer relationships

Both references are optional and immutable after creation. Each supplied ID
must identify an accessible object in the singleton workspace. Every Activity
has exactly one Customer; an Activity-linked Commitment must carry that same
Customer. When `activityId` is supplied and `customerId` is omitted, the server
derives the Customer association from the Activity. A mismatch, or an Activity
with a null Commitment Customer, returns the stable
`commitment_customer_mismatch`/reference conflict without a partial write. A
Commitment may have neither reference, or may reference a Customer without an
Activity.

Commitments do not duplicate Activity or Customer fields. The Contacts module
is not referenced by this increment.

### D-05 - Shared visibility and attribution

Commitments are collaborative records. Creator, modifier and responsible-user
fields provide audit or workflow context and never create ownership or a
visibility boundary. List and detail reads expose the persisted IDs and the
resolved assigned-user display label without revealing unrelated records.

### D-06 - Validation and dates

The server trims outer whitespace and rejects blank descriptions. Category,
status, UUIDs, patch members, filters and page bounds are validated server-side.
`dueDate` is an RFC 3339 calendar `date`, not a timestamp; no timezone
conversion is performed. `dueDateFrom` and `dueDateTo` are inclusive bounds.
`withoutDueDate` is mutually exclusive with either bound.

## 3. Authorization and security

The independent integration permissions are `commitments.read` and
`commitments.write`.

| Operation | Active Admin cookie | Active Member cookie | Bearer `commitments.read` | Bearer `commitments.write` |
|---|---:|---:|---:|---:|
| List/get | Allow | Allow | Allow | Does not grant read |
| Create/update/reassign/complete/cancel | Allow + CSRF | Allow + CSRF | Deny | Allow |
| Physical delete | Admin cookie only + CSRF + If-Match | Deny | Deny | Deny |

Every cookie request revalidates active membership server-side. Invalid Bearer
credentials never fall back to a cookie. Object authorization is applied to
the Commitment and every supplied Activity, Customer and responsible-member
reference. Inaccessible objects use the repository's generic authorization or
not-found behavior and do not enumerate unrelated data. Existing request-size,
rate-limit, Problem Details and safe-logging controls remain in force.

Cookie mutations require the existing CSRF header. No new role, workspace,
scope implication or browser-only business operation is introduced.

## 4. Persistence and concurrency

The future additive EF Core/PostgreSQL migration is owned by Commitments and
uses the existing singleton `DictatiaDbContext`. The table contains the
approved fields and indexes for deterministic filtering and ordering:

- UUID primary key and opaque concurrency token;
- required description/category/assigned-user columns and nullable due date;
- a nullable restrictive Customer FK and a composite restrictive FK from
  `(ActivityId, CustomerId)` to `(Activities.Id, Activities.CustomerId)`;
- `CHECK (ActivityId IS NULL OR CustomerId IS NOT NULL)` so PostgreSQL cannot
  accept an Activity reference without its Customer;
- attribution and UTC timestamp columns;
- indexes for status/category/assigned user, due date and immutable relation
  filters as justified by the query plan.

No cascade or silent nulling is permitted. The composite FK also blocks direct
or concurrent changes to an Activity Customer while a linked Commitment
exists. The incremental integrity migration validates legacy rows and fails
with a remediation message if inconsistent Activity/Customer pairs already
exist; it never rewrites those rows. A Customer or Activity with a
referenced Commitment remains undeletable and returns a stable protected
reference conflict (`customer_has_commitments` or `activity_has_commitments`)
without changing either side. The final SQL FK and transaction behavior, not
an application pre-check alone, is authoritative under races. Direct changes
to immutable relation columns are rejected by the application contract and the
database relationship remains restrictive; no trigger is required.

PATCH and all terminal transitions require a strong `If-Match` ETag. Missing
and stale tags use the existing `428` and `412` Problem Details responses and
leave no partial mutation. Transactions update the record, attribution and
concurrency token atomically.

## 5. Retry-safe creation

`POST /api/v1/commitments` requires `Idempotency-Key` with the existing
16-128 character bounds and seven-day retention. The operation scope is the
authenticated actor, `commitment.create`, canonical request payload and the
relevant immutable references. Equivalent sequential or concurrent retries
return the original safe representation; a different payload under the same
scope returns `409 idempotency_conflict`. Actor isolation is mandatory.

Existing canonicalization and cleanup mechanisms are reused. No generic
operation subsystem or Commitment-specific speculative infrastructure is
introduced.

## 6. Approved API contract

The authoritative OpenAPI 3.1 contract defines only these Commitment paths:

```text
POST  /api/v1/commitments
GET   /api/v1/commitments
GET   /api/v1/commitments/{commitmentId}
PATCH /api/v1/commitments/{commitmentId}
```

There is intentionally no DELETE operation. Cancellation is the approved
alternative to deletion.

### 6.1 List and ordering

List queries use the existing bounded `page`/`pageSize` parameters (maximum
100) and stable ordering: `dueDate` ascending with nulls last, then
`updatedAtUtc` descending, then UUID ascending. Filters are `status`,
`category`, `assignedUserId`, `customerId`, `activityId`, `dueDateFrom`,
`dueDateTo` and `withoutDueDate`. There is no unbounded full-text or overdue
filter in this increment.

### 6.2 Requests and responses

`CreateCommitmentRequest` requires `description`, `category` and
`assignedUserId`; `dueDate`, `activityId` and `customerId` are nullable or
omittable. The response includes the persisted fields, attribution, UTC
timestamps, nullable relationship IDs and the resolved
`assignedUserDisplayName`; the strong ETag is returned in the `ETag` header.

`CommitmentMergePatch` follows RFC 7396. Omitted members are preserved,
`dueDate: null` clears the date, and relationship IDs are not patch members.
`description` and `assignedUserId` are optional but non-null when supplied;
explicit null values are invalid. Required resulting fields cannot be cleared.
Status changes are limited to the approved `OPEN` to terminal transitions.

The contract uses the existing cookie/Bearer security alternatives, CSRF,
`If-Match`, `Idempotency-Key`, RFC 9457 Problem Details and bounded `413`,
`415`, `422`, `429`, `401`, `403`, `404`, `409`, `412` and `428` responses.
Stable Commitment conflict codes are `idempotency_conflict`,
`commitment_customer_mismatch` and `commitment_terminal`.

## 7. Implementation boundaries and vertical slices

MVP-008 is one increment and one review. The following slices are an
implementation order, not separate approval gates.

### Slice 1 - Domain, persistence and API

Add the Commitments domain/application vertical slice, additive migration,
authorization, validation, references, pagination, ETags, idempotent POST,
PATCH state transitions and OpenAPI/runtime tests. Use PostgreSQL for FK,
transaction and concurrency coverage; do not add a DELETE endpoint.

**Implementation status:** `DONE`. Backend domain/application code, runtime
endpoints, OpenAPI metadata, unit/contract tests and the additive
`CommitmentsFoundation` migration are implemented. Docker-backed PostgreSQL
verification passed through Testcontainers, including enum response
serialization, concurrent idempotent creation, invalid-reference rejection
and restrictive Customer/Activity foreign keys. The runtime uses the approved
textual enum values in POST, replay, GET, list and PATCH responses.

### Slice 2 - Activity and customer integration

Expose create/update and list affordances from the existing Activity and
Customer flows. Resolve responsible-member labels through the existing narrow
catalogue contract, preserve navigation/draft/late-response protections and
verify that cross-customer references cannot be submitted by the UI.

**Implementation status:** `DONE`. The Activity detail context now lists
filtered Commitments with real bounded pagination, supports creation with the
Activity/Customer references derived from the Activity and a stable
Idempotency-Key, and supports OPEN edits plus one-way terminal transitions
using per-resource ETags. Terminal commitments are view-only; stale,
unauthorized and failed requests preserve the relevant state and draft.
Frontend regression coverage includes pagination, terminal-state controls,
creation payload/idempotency, stale ETag preservation and existing Activity
regressions.

### Slice 3 - Workspace UX and release hardening

Add the shared workspace list/filter/create/edit experience, accessible
terminal-state and error messaging, then run the complete backend, PostgreSQL,
contract, security, frontend, migration, lint/build and diff checks. Reconcile
the generated runtime OpenAPI with this staged contract and document the
fictional-data release review.

**Implementation status:** `DONE`. The main navigation exposes an independent
Commitments workspace with responsive cards, bounded server pagination, stable
filter query names, stale-response protection, local-calendar overdue
presentation, independent/customer-only/activity-only/both creation paths,
strong-ETag editing, one-way terminal transitions, idempotent POST handling,
reference labels, authorization/error states and the existing central dirty
navigation guard. Activity-context Commitments remain covered by Slice 2.

## 8. Acceptance criteria

1. Active Admins and Members can create, list, retrieve and update shared
   Commitments; a second Member sees the same record. The later approved
   correction permits only Admins to physically delete a Commitment in any
   status with CSRF and a current ETag; Members and Bearer integrations are denied.
2. Description/category/responsible-member validation enforces the approved
   bounds, trimming and requiredness; due dates are optional calendar dates.
3. Creation defaults to OPEN; only OPEN -> COMPLETED/CANCELLED is allowed and
   terminal PATCH attempts return `commitment_terminal` without side effects.
4. Optional Activity/Customer references are immutable, same-workspace and
   consistent; invalid references and mismatches produce no partial write.
5. Responsible assignment requires an active member, preserves historical
   attribution after deactivation and supports authorized reassignment.
6. Cookie CSRF, active membership, independent Bearer read/write scopes and
   object authorization are enforced, including safe denial paths.
7. PATCH requires a current strong ETag; missing/stale tags return `428`/`412`
   without mutation and successful changes advance attribution/version once.
8. POST idempotency is actor-isolated, seven-day, canonical-payload scoped and
   concurrency-safe for equivalent replays and conflicting fingerprints.
9. List filters are bounded and deterministic, including the date/undated
   mutual exclusion and stable pagination order.
10. Restrictive references prevent Customer/Activity deletion while a
    Commitment exists; concurrent failures leave no orphan or partial write.
11. Attribution, UTC timestamps and concurrency tokens follow existing
    Customers/Activities conventions.
12. Activity/customer UI integration preserves existing navigation, draft,
    accessibility and late-response protections.
13. Authoritative OpenAPI and generated runtime behavior match exactly before
    release; staged paths are not represented as runtime availability.

## 9. Documentation and release governance

`BACKLOG.md`, `ROADMAP.md`, `SPECS.md`, `ARCHITECTURE.md` and `DECISIONS.md`
record MVP-008 as `DONE` after Slices 1-3 and the release review passed. The
closure hardening retained that historical status while adding the incremental
composite Commitment Activity/Customer FK and regression coverage. MVP-008.1
has completed its corrective validation and human review and is now `DONE`. The status
is not a claim that a later MVP has started.

Release evidence: `dotnet build Dictatia.slnx --no-restore`, 108 unit tests,
151 PostgreSQL/Testcontainers integration tests, 15 contract tests,
`dotnet format --verify-no-changes`, `dotnet ef migrations has-pending-model-changes`,
frontend TypeScript/lint, 118 Vitest tests, frontend production build and
`git diff --check` all passed. Runtime OpenAPI checks cover the Commitment
response relationships, textual enum values, Merge Patch nullability,
headers and security metadata. The incremental integrity migration was also
applied through the integration suite, including its deterministic legacy-row
failure path; no Docker or database result was simulated.

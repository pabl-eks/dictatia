# MVP-006 — Shared Contacts

**Status:** `READY — implementation complete; release review pending`
**Scope:** MVP-006 only
**Depends on:** MVP-005, including the completed MVP-005.2 Commercial Groups increment
**Owner module:** Contacts, with the existing Customers application boundary
**Date:** 2026-10-16

This document consolidates the nine approved MVP-006 decisions and records the
implementation of the approved OpenAPI surface. The explicit human approval
recorded for this increment moved it to `READY`; implementation is complete,
but release review and human acceptance are still required before `DONE`.
MVP-006 is one functional increment; internal engineering steps do not create
separate increments or approval gates.

## 1. Planning evidence and governance

MVP-005.2 is complete in the current repository state:

- the checked-out branch is `main`;
- `HEAD` and `origin/main` are both `b3bd016`;
- `a49d596` (MVP-005.2 Slice 4 and PR #12) is an ancestor of `HEAD`;
- the working tree was clean before the MVP-006 implementation changes;
- the MVP-005.2 plan records `DONE`, and the backlog, specification and
  architecture record the approved merge.

The repository workflow requires explicit human authorization before a planned
increment moves to `READY`; that approval has now been given. The reviewed
contract below is implemented by the Contacts vertical slice. Runtime and
authoritative-contract comparison, full PostgreSQL verification and release
review remain required before the increment can move to `DONE`.

## 2. Approved functional decisions

### D-01 — Contact model

Each Contact has a server-generated UUID, required single-field `name`,
optional `role`, optional `email`, optional `phone`, immutable `customerId`,
UTC creation and modification timestamps, existing actor-XOR creation and
modification attribution, and an opaque concurrency token. `name` is how the
user knows the person; it is not required to be a legal full name. Given/family
name fields are not introduced.

### D-02 — Customer relationship and sharing

Each contact belongs to exactly one existing customer. A customer may have any
number of contacts, including zero. The association is required and immutable;
there are no many-to-many or global contacts. Contacts are shared workspace
records and creators do not receive private ownership or visibility.

### D-03 — Authorization

| Operation | Active Admin cookie | Active Member cookie | Bearer `contacts.read` | Bearer `contacts.write` |
|---|---:|---:|---:|---:|
| List/get contacts | Allow | Allow | Allow | Does not grant read |
| Create/update contacts | Allow + CSRF | Allow + CSRF | Deny | Allow |
| Delete contacts | Allow + CSRF | Allow + CSRF | Deny | Allow |

Bearer scopes remain independent; a credential with both scopes can perform
all contact operations. Active membership is revalidated server-side for every
cookie request. Invalid Bearer credentials never fall back to a valid cookie.
Existing Customers, Addresses and Commercial Groups permissions are unchanged.

### D-04 — Physical deletion and references

Contact deletion is physical and requires a current `If-Match` ETag. Admins,
Members and integrations with `contacts.write` may delete. There is no soft
delete or contact cascade. A customer with one or more contacts cannot be
deleted; the existing customer DELETE returns `409 Conflict` with the stable
`customer_has_contacts` problem code and leaves both customer and contacts
unchanged.
The restriction remains enforced under concurrent contact/customer operations
using the existing transaction, ETag and restrictive-reference patterns.

### D-05 — Creation idempotency

Contact POST requires `Idempotency-Key` with the existing 16–128 character
header bounds and seven-day retention. The key is scoped to actor, operation,
target customer and canonical payload. Equivalent retries return the original
safe representation; a different payload under the same key returns the
existing stable `idempotency_conflict`; actors cannot replay one another's
operation. Existing idempotency
canonicalization and cleanup are reused; no Contacts-specific infrastructure is
introduced.

### D-06 — API surface

Only these versioned paths exist:

```text
GET    /api/v1/customers/{customerId}/contacts
POST   /api/v1/customers/{customerId}/contacts
GET    /api/v1/customers/{customerId}/contacts/{contactId}
PATCH  /api/v1/customers/{customerId}/contacts/{contactId}
DELETE /api/v1/customers/{customerId}/contacts/{contactId}
```

The contract uses OpenAPI 3.1, RFC 9457 Problem Details, strong ETags,
`If-Match` for PATCH/DELETE, bounded deterministic pagination, `q` search
across name and email, and explicit RFC 7396 omitted/null semantics. The list
ordering proposal is normalized display `name` followed by UUID as a tie-break;
it adds no uniqueness constraint. No global contact endpoint or additional
search capability is introduced.

### D-07 — Validation and normalization

| Field | Required | Maximum |
|---|---:|---:|
| `name` | Yes | 150 characters |
| `role` | No | 100 characters |
| `email` | No | 254 characters |
| `phone` | No | 40 characters |

Trim outer whitespace and collapse consecutive whitespace in `name`; accept
valid Unicode characters. Optional fields follow existing nullable/trimmed
conventions. No uniqueness, deduplication or unnecessarily restrictive name
format is required.

### D-08 — PWA behavior

The customer-detail PWA gains a **Contacts** tab for listing/searching,
creating, editing and deleting contacts with confirmation. It exposes loading,
empty, validation, authorization, network and concurrency states, reusing
existing components and API patterns. General and Addresses behavior remains
unchanged. Existing navigation guards, pending-request protection, draft
preservation, late-response isolation, accessibility and focus management are
preserved. No new navigation or form framework is introduced.

### D-09 — Names are not identifiers

`name` is not unique. The API and database must allow repeated names within
one customer and across customers, one-word names, names with any number of
family names, and equal name/email/phone values. Contacts are identified only
by UUID. No unique index or lookup based on name is permitted; the wire and UI
field names are `name` and `Name`, not `fullName`.

## 3. Approved acceptance criteria

These criteria are now the approved MVP-006 review target:

1. Admins and Members can create, list, retrieve, update and delete shared
   contacts for an existing customer; a second Member sees and updates a
   contact created by the first.
2. Cookie mutations require CSRF; Bearer `contacts.read` controls reads and
   `contacts.write` controls create/update/delete independently.
3. Every contact has exactly one immutable existing customer association;
   invalid or unauthorized references produce no partial write.
4. Names up to 150 characters are trimmed/whitespace-normalized, one-word and
   repeated names are accepted, and no name/email/phone uniqueness is applied.
5. Contact lists support bounded `page`/`pageSize`, deterministic ordering and
   a bounded `q` search over name and email.
6. Contact creation is retry-safe with the scoped seven-day idempotency key;
   equivalent replays converge and conflicting fingerprints return `409`.
7. PATCH and DELETE require a current strong ETag; stale or missing tags
   return the standard `412`/`428` responses without side effects.
8. A customer with contacts cannot be deleted; customer DELETE returns
   `409 customer_has_contacts` and never cascades.
9. Attribution, UTC timestamps and concurrency tokens follow existing
   Customers conventions, and concurrent operations leave no orphan or partial
   mutation.
10. The Contacts tab preserves draft/route identity, pending-request and focus
    protections and provides accessible lifecycle/error states.
11. Existing Customers, Addresses and Commercial Groups behavior is unchanged.
12. The authoritative OpenAPI and runtime behavior match exactly before
    release approval; runtime availability is limited to the implemented
    contract and remains subject to the final release review.

## 4. Contract status and summary

`contracts/openapi/dictatia-v1.yaml` remains the authoritative definition of
the five approved operations and the `contacts.read`/`contacts.write`
permission values. It defines:

- nested customer/contact path and UUID parameters;
- `q`, `page` and `pageSize` query parameters;
- `Contact`, `ContactListResponse`, `CreateContactRequest` and
  `ContactMergePatch` schemas with the approved bounds and nullable fields;
- conditional CSRF, strong ETag/If-Match and required contact idempotency
  headers;
- cookie/Bearer security alternatives and independent scopes;
- `201` + `Location`, idempotent `200`, `204`, `401`, `403`, `404`, `409`,
  `412`, `413`, `415`, `422`, `428` and `429` responses where applicable;
- the customer DELETE description and `customer_has_contacts` conflict
  response covering contacts.

The five paths are now runtime-available through the Contacts API and are
backed by the additive Contacts migration. The generated runtime document was
checked for the nested paths, operation IDs, security alternatives and
conditional headers, and the complete runtime-vs-authoritative comparison is
recorded in the release-review evidence below.

## 5. Architecture and persistence

Contacts owns its domain rules and application use-cases in the existing
modular monolith. Its transport contracts remain separate from the domain;
the domain does not depend on EF Core, ASP.NET Core or React. Customer
existence and object authorization use the simplest existing Customers
application boundary; no generic repository, mediator, event bus, new service,
cross-module DbSet access or speculative interface is introduced.

Persistence is implemented through an additive EF Core/PostgreSQL migration
with a Contact table, required customer foreign key using restrictive/no-action
deletion, customer/query indexes, UUID key, attribution, UTC timestamps and
opaque concurrency token. Existing idempotency canonicalization and cleanup
are reused rather than adding a Contacts-specific operation subsystem.

## 6. Implementation unit and delivery strategy

MVP-006 is one functional increment and should normally be delivered as one
implementation review and one PR. Codex may organize backend, persistence,
frontend, security and regression work internally, but those steps are not
separate product slices and do not change backlog status independently.

The implementation must include the approved API, migration, authorization,
concurrency/idempotency behavior, Contacts tab and all relevant unit,
contract, PostgreSQL, security and frontend tests. A single release review
must compare runtime OpenAPI with the staged contract and verify no MVP-005.2
regression or MVP-007 functionality has been introduced.

## 7. Security and privacy impact

Contact email and phone are customer PII. Server-side active-membership,
role, Bearer-scope and nested object authorization are mandatory. Problem
Details and logs must not reveal unrelated contacts, customer data, SQL text,
tokens or full request bodies. Cookie writes retain CSRF, all requests retain
existing rate/size limits, and integration credentials remain technical
identities rather than users. AI output and external integrations cannot
silently bypass the contact API or human-confirmation boundary.

Threat coverage must include guessed contact/customer IDs, invalid Bearer
fallback, write-only scope escalation, customer-reference enumeration,
duplicate idempotency keys, stale writes, concurrent customer/contact deletion,
PII leakage and rapid mutation abuse.

## 8. Verification to perform during implementation

The implementation adds tests alongside the behavior. Required coverage
includes:

- field normalization/bounds, nullable and omitted Merge Patch semantics;
- shared Admin/Member access, inactive membership, Bearer scope separation,
  CSRF, malformed IDs and safe errors;
- empty/upgrade migrations, restrictive foreign key and duplicate names;
- create replay/conflict/actor isolation, stale ETags and concurrent writes;
- stable search/pagination and customer-delete conflict;
- Contacts-tab loading, drafts, navigation identity, focus/accessibility,
  conflicts, errors and duplicate-submit protection;
- generated runtime OpenAPI compared to this authoritative contract.

The implementation adds the required unit, contract, PostgreSQL integration
and frontend regression coverage. Full build, runtime and integration results
are recorded in the release-review evidence below; PostgreSQL/Testcontainers
checks remain environment-dependent when Docker is unavailable.

## 9. Definition of Ready evaluation

The functional and contractual Definition of Ready is satisfied by the nine
approved decisions, the consolidated plan, the updated specification and the
staged OpenAPI surface. No functional blocker remains in this task.

The explicit human approval moved MVP-006 to `READY`. Implementation is now
complete within the single-increment scope, and contract/runtime parity has
been verified; human release review and approval are still required before it
can move to `DONE`.

## 10. Documentation impact

The following documents are synchronized with the approved decisions:

- `docs/planning/MVP-006-SHARED-CONTACTS.md` — consolidated plan and criteria;
- `docs/planning/BACKLOG.md` — scope, permissions and deletion wording;
- `SPECS.md` — M2.1 contact behavior and data constraints;
- `ARCHITECTURE.md` — Contacts ownership, permissions and restrictive
  customer-reference boundary;
- `docs/planning/DECISIONS.md` — contact decision and staged-contract note;
- `contracts/openapi/dictatia-v1.yaml` — authoritative v1 contract, with only
  the Contacts metadata corrections recorded in the release evidence below.

The implementation adds the Contacts domain/application/API, additive EF
migration, authorization and idempotency integration, Contacts tab and
regression tests. The approved OpenAPI behavior remains unchanged; only the
Contacts metadata needed for runtime parity was corrected.

## 11. Implementation evidence

- Backend: `Contacts/Domain`, `Contacts/Application` and `Contacts/Api`, with
  nested CRUD/list operations, active-membership and independent Bearer
  scopes, CSRF, ETags, RFC 7396 patching and idempotent creation.
- Persistence: additive `SharedContactsFoundation` migration with restrictive
  customer reference, attribution constraints and non-unique query indexes.
- Frontend: customer-detail Contacts tab with search, pagination, lifecycle
  forms, confirmation and route/draft identity protection.
- Automated coverage: Contact domain tests, OpenAPI contract assertions,
  integration tests for CRUD/idempotency/authorization/migration behavior and
  Vitest coverage for lifecycle and dirty-draft navigation.

## 12. Release review evidence (2026-10-17)

The implementation was revalidated from source without changing the approved
behavior or migration. `dotnet restore` and Release build completed with zero
warnings or errors; `dotnet format --verify-no-changes` passed; 52 unit tests,
10 contract tests and 103 PostgreSQL/Testcontainers integration tests passed.
Redocly validated the authoritative OpenAPI document. The generated runtime
OpenAPI was compared for the Contacts paths, operation IDs, parameters,
headers, security alternatives, response codes and schemas. That comparison
found and corrected the Contacts contract/runtime metadata mismatches: response
DTOs now generate the approved `Contact` schema (and no `ContactResponse`
component), the contact `If-Match` header is required, rate-limit responses
declare `Retry-After`, and list integer formats match the generated runtime.
These corrections preserve the approved behavior and do not add operations.

The frontend checks also passed from source: 81 Vitest tests, TypeScript lint
and the production Vite build. `git diff --check` is clean apart from the
repository's existing LF-to-CRLF advisory messages. MVP-006 remains `READY`;
human review and PR approval are still required before `DONE`.

# MVP-009 — Private Note Capture and Upload

**Status:** `READY — design and staged API contract approved; runtime not implemented`
**Scope:** MVP-009 only
**Depends on:** MVP-008 and MVP-008.1 (`DONE`)
**Owner module:** Recordings, with a narrow Customers application contract
**Date:** 2026-10-23

This document is the approved planning baseline for the private-note
increment. The product, security and API decisions below are final for
MVP-009. The OpenAPI paths remain staged and are not runtime-available until
implementation, migration, security and release validation are complete.
This task changes no executable code, migration, dependency or deployment
configuration.

## 1. Governance and repository evidence

- The checked-out branch is `main`; the current baseline is `00ebfdf`.
- MVP-008 and MVP-008.1 are complete.
- The existing frontend server-state cache is the only cache used by this
  increment. Private-note keys must include the workspace/session and owner
  context; audio bytes must never enter that cache or browser storage.
- The explicit product-owner approval dated 2026-10-23 resolves the design
  blockers recorded in the earlier planning baseline and moves MVP-009 to
  `READY`.
- Runtime implementation requires one focused feature branch created after
  the documentation consolidation. No runtime work starts in this task.

## 2. Approved domain, privacy and security decisions

### D-01 — PrivateNote and ownership

`PrivateNote` is the primary Recordings aggregate. It contains text, audio or
both, with at least one meaningful content type. Each note has exactly one
owner: the authenticated user identity. The owner is derived server-side and
is never accepted from the client. Notes are strictly private, including from
workspace Admins; a Customer association never grants another user access.

Every protected operation requires active membership and an owner check.
Missing, guessed and cross-owner identifiers use the existing generic
unauthorized/not-found behavior and do not disclose whether another user's
note exists.

Cookie requests use the existing session and cookie mutations require CSRF.
Bearer access requires the independent `private-notes.read` or
`private-notes.write` permission as appropriate, **and** a token that
identifies one authenticated user unambiguously. Existing application-only
integration credentials are technical identities without a user claim and
are rejected for private-note operations; scopes never bypass ownership.
No new authentication mechanism is introduced by MVP-009. A future runtime
implementation must fail closed unless the established authentication layer
provides the required user identity.

### D-02 — Customer association

A note may reference one Customer or no Customer. The reference is immutable
after creation, must belong to the singleton active workspace and must be
accessible to the authenticated owner. Recordings calls the narrow Customers
application contract; it does not access another module's DbSet. The
association is not an authorization boundary and no Activity or Commitment
association is introduced.

Customer deletion is restrictive: a Customer with a PrivateNote reference
cannot be physically deleted. The existing customer delete operation returns
the stable `customer_has_private_notes` conflict and leaves the customer and
notes unchanged. Backup retention is separate from active-data deletion.

### D-03 — Audio policy

- Maximum duration is 10 minutes.
- Maximum uploaded file size is 25 MiB (26,214,400 bytes).
- Accepted formats are MP3, WAV, M4A and WebM/Opus.
- The server validates actual content/container characteristics and decoded
  duration and size, never only a filename or declared MIME type.
- Malformed, spoofed, unsupported, oversized and over-duration files return
  stable Problem Details and are not exposed or persisted.
- No transcoding is introduced. Browser `MediaRecorder` output depends on
  capability detection; the client chooses a server-supported MIME/codec and
  keeps manual text entry available when capture is unsupported.
- MVP-009 introduces no automatic expiration or retention cleanup. Owners
  explicitly delete notes; deployment backup policy governs historical copies.

Each note has at most one audio object. Audio replacement is not supported in
MVP-009. A separate audio upload attaches audio only to a text-only note; an
existing audio object returns `409 private_note_audio_exists`. Audio deletion
is allowed only when text remains.

### D-04 — Transport, idempotency and concurrency

Note creation uses one atomic `multipart/form-data` request with optional
`text`, optional `customerId` and optional `audio`; text-only, audio-only and
combined notes are valid, while an empty request is not. The server validates
and stores the complete request before exposing the note.

`POST /{noteId}/audio` is the only separate audio-attachment operation and
also uses `multipart/form-data`. It requires a current `If-Match`, as do
PATCH and DELETE operations. Audio replacement is not a hidden alternative.

Note creation and audio upload require the existing 16–128 character
`Idempotency-Key` convention with seven-day retention. Keys are scoped to the
authenticated user, operation, target note/customer where applicable and
canonical request fingerprint. Equivalent retries, including concurrent
retries, converge on one result; conflicting fingerprints return the stable
`idempotency_conflict`. Idempotency records contain fingerprints and safe
metadata only, never raw audio bytes. A storage failure does not reserve a
successful result, so a safe retry can complete after cleanup.

## 3. Persistence and storage consistency

PostgreSQL stores note metadata, owner user ID, optional immutable Customer ID,
text, audio metadata, timestamps, concurrency token and an opaque storage
reference. The Customer foreign key is restrictive/no-action. Physical audio
paths and storage keys never cross the API boundary.

Audio bytes are stored outside the webroot in the existing private persistent
Compose volume. The application uses this deterministic sequence:

1. Stream the upload to a private temporary file under the configured storage
   root, enforcing the byte bound while receiving it.
2. Inspect actual media/container data and decoded duration. Reject and remove
   the temporary file on any validation failure.
3. Move the validated file to an unpredictable final key using an atomic file
   operation, then commit the note metadata in the database transaction.
4. If metadata persistence fails, remove the final file. If removal is
   interrupted, the file is not referenced or owner-visible; a bounded,
   retry-safe reconciliation pass during later storage operations removes
   unreferenced final files. Temporary files are likewise age-bounded and
   cleaned during that pass.
5. If the binary move or database commit fails, no successful note/audio
   representation is returned and the idempotency record remains retryable.

Deletion first commits removal of the metadata, making the note inaccessible
under owner queries, and then removes active audio. If binary deletion fails,
the API returns the stable retryable `private_note_storage_failure`; the note
is already unavailable and a bounded reconciliation pass removes the now
unreferenced file. Repeated cleanup is idempotent and no old audio is served
through the API after metadata deletion. This is an application-level
consistency protocol, not a distributed transaction, event bus or dedicated
worker. Historical backup copies may retain deleted bytes until the
deployment's normal backup retention expires.

## 4. Approved API surface (staged, not runtime)

Only these OpenAPI 3.1 paths are approved:

```text
POST   /api/v1/private-notes
GET    /api/v1/private-notes
GET    /api/v1/private-notes/{noteId}
PATCH  /api/v1/private-notes/{noteId}
DELETE /api/v1/private-notes/{noteId}
POST   /api/v1/private-notes/{noteId}/audio
GET    /api/v1/private-notes/{noteId}/audio
DELETE /api/v1/private-notes/{noteId}/audio
```

The contract defines owner-scoped cookie/Bearer alternatives, the existing
CSRF header for cookie mutations, strong ETags and `If-Match`, required
idempotency headers, bounded `page`/`pageSize`/`q`/`customerId` filters and
stable ordering by `createdAtUtc` descending then UUID. Responses expose only
safe note/audio metadata; binary playback is authenticated inline output with
server-selected content type and no path disclosure.

Problem Details use stable codes for validation, unsupported/invalid media,
`private_note_empty`, `private_note_audio_exists`, `customer_has_private_notes`,
`idempotency_conflict`, stale/missing ETags and retryable storage failure.
Unimplemented paths are explicitly marked planning-only in the contract and
must not appear in runtime OpenAPI until implementation is complete.

## 5. Frontend and cache boundary

The PWA reuses the existing server-state cache. List/detail keys include the
singleton workspace, authenticated owner/session context, customer filter,
search and pagination. Create, text update, audio attach/delete and note
delete invalidate the affected owner-scoped detail and list entries while
keeping resolved data visible during background revalidation. Route and owner
identity guards ignore late responses; logout, user switch and session
invalidation clear or namespace private-note metadata. Audio bytes are fetched
only for an explicit authenticated playback/download action and are never
cached or persisted in browser storage.

The UI remains a small responsive entry point with accessible text, capture,
upload, playback, delete, cancel, empty, loading, error and manual text
fallback states. It does not add a form framework or navigation system.

## 6. Measurable acceptance criteria

1. Text-only, audio-only and combined notes are accepted; blank notes are
   rejected without metadata or file persistence.
2. Only the owning active member can list, read, play, update or delete a
   note. Admin role alone and app-only Bearer credentials cannot bypass this.
3. Cookie mutations require CSRF; user-bound Bearer scopes are independent;
   missing user identity is denied generically.
4. Customer references are optional, immutable, workspace-valid and
   restrictive; customer deletion returns `409 customer_has_private_notes`.
5. Actual media content, decoded duration and byte size are validated against
   10 minutes and 26,214,400 bytes for MP3, WAV, M4A and WebM/Opus.
6. Note creation and audio attachment are idempotent under sequential and
   concurrent equivalent retries; conflicts return `409` and no raw audio is
   stored in idempotency records.
7. PATCH, note DELETE and audio DELETE/attach require current strong ETags and
   leave no partial metadata/file mutation on stale or failed requests.
8. Storage failures, interrupted uploads and deletion failures are retryable,
   do not expose partial audio and are covered by bounded orphan cleanup.
9. Audio playback is authenticated, owner-scoped and absent from query or
   browser caches; backups are documented as a separate retention domain.
10. The PWA preserves owner/workspace cache isolation, background revalidation,
    stale-response guards, accessible cancellation and responsive error states.
11. PostgreSQL/Testcontainers, contract, security, frontend and migration
    tests cover the negative cases, and existing CRM behavior remains green.

## 7. Implementation slices (authorized increment, not started)

### Slice 1 — Private Notes foundation

Implement the Recordings domain, additive persistence, owner authorization,
Customer contract, text-only CRUD/list/detail, idempotency and the basic
cached PWA surface. Verify user-bound Bearer rejection, cookie CSRF, ETags,
restrictive Customer deletion and cross-owner isolation.

### Slice 2 — Audio capture and storage

Implement private temporary/final storage, actual media and duration
validation, atomic multipart create, audio attachment/playback/delete and
foreground MediaRecorder/manual fallback. Verify format variance, spoofed and
corrupt media, limits, cancellation, partial failures and retry cleanup.

### Slice 3 — Hardening and release review

Compare runtime OpenAPI with this staged contract, verify migration/restore
and backup wording, cache/logout isolation, security and accessibility
regressions, and run the complete CRM regression matrix. Human review is
required before MVP-009 can move to `DONE`.

## 8. Definition of Ready and remaining implementation risks

The product decisions, module ownership, API operations, authorization,
privacy, persistence, media, deletion, idempotency and test expectations are
approved. MVP-009 therefore satisfies the repository Definition of Ready and
is `READY`.

The following are implementation acceptance prerequisites, not unresolved
product decisions:

- the existing Bearer handler must provide a verifiable user identity before
  any Bearer private-note operation is enabled; current app-only integration
  credentials remain fail-closed;
- actual media/container and duration libraries must be selected within the
  existing dependency policy and tested against the approved formats;
- application-level orphan reconciliation must be bounded, observable and
  safe across restart/restore without becoming a new worker subsystem.

No runtime endpoint, migration, dependency, Compose change or frontend
implementation is claimed by this planning task. MVP-010 durable AI jobs,
MVP-011 provider integration and MVP-012 draft confirmation remain future
increments and are not authorized by MVP-009.


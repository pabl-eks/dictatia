# MVP-009 — Private Note Capture and Upload

**Status:** `DONE — Slices 1-3 implemented, validated and merged through PR #17`
**Scope:** MVP-009 only
**Depends on:** MVP-008 and MVP-008.1 (`DONE`)
**Owner module:** Recordings, with a narrow Customers application contract
**Date:** 2026-10-23

This document is the approved planning baseline and implementation record for
the private-note increment. The product, security and API decisions below are
final for MVP-009. Slices 1-3 are runtime-implemented, validated and merged;
the increment is now `DONE`. The implementation adds only the approved
Recordings runtime, additive migration, private filesystem storage and cached
PWA surface; it does
not add a generic attachment subsystem or external media service.

## 1. Governance and repository evidence

- The implementation was developed on `feature/mvp-009`; the approved design
  baseline is recorded in the preceding documentation commit.
- Human review and GitHub squash-and-merge completed PR #17. The checked-out
  `main` and `origin/main` both point to `c0d52fc` (`feat(recordings): implement
  private notes and audio support (#17)`).
- MVP-008 and MVP-008.1 are complete.
- The existing frontend server-state cache is the only cache used by this
  increment. Private-note keys must include the workspace/session and owner
  context; audio bytes must never enter that cache or browser storage.
- The explicit product-owner approval dated 2026-10-23 resolves the design
  blockers recorded in the earlier planning baseline and moves MVP-009 to
  `READY`.
- Slices 1-2 remain confined to the Recordings vertical slice and additive
  migrations; transcription, providers and AI work are not included.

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

A note may reference one Customer or no Customer. The owner may associate,
replace or clear the reference through the existing ETag-protected PATCH;
omitting `customerId` preserves it and explicit `null` clears it. Every target
must belong to the singleton active workspace and be accessible through the
narrow Customers application contract. Recordings does not access another
module's DbSet. The association is not an authorization boundary and no
Activity or Commitment association is introduced.

Customer deletion is restrictive: a Customer with a PrivateNote reference
cannot be physically deleted. The existing customer delete operation returns
the stable `customer_has_private_notes` conflict and leaves the customer and
notes unchanged. Backup retention is separate from active-data deletion.

### D-03 — Audio policy

- Maximum duration is 10 minutes.
- Maximum uploaded file size is 25 MiB (26,214,400 bytes).
- Accepted formats are MP3, WAV, M4A and WebM/Opus. WebM/Opus accepts both
  `.webm` and `.weba` filename extensions; both extensions undergo the same
  content-based validation and MIME parameters such as `codecs=opus` are
  normalized rather than trusted.
- The server validates actual content/container characteristics, container
  duration metadata and size, never only a filename or declared MIME type.
  WebM/Opus validation walks the EBML `Info`, `Tracks` and `Cluster` elements,
  applies the nanosecond `TimecodeScale`, and derives a bounded duration from
  audio timestamps when finalized `Duration` metadata is absent. Stable
  validation codes distinguish `invalid_audio`, `audio_duration_exceeded` and
  `audio_duration_unknown`.
- Malformed, spoofed, unsupported, oversized and over-duration files return
  stable Problem Details and are not exposed or persisted.
- Original audio remains stored without transcoding. Browser `MediaRecorder` output depends on
  capability detection; the client chooses a server-supported MIME/codec and
  keeps manual text entry available when capture is unsupported. While a
  recording is active, the PWA shows a reduced-motion-aware recording LED,
  elapsed timer and RMS-based microphone level meter using the same
  `MediaStream` as `MediaRecorder`; all tracks, animation frames, audio nodes,
  contexts and object URLs are released when capture ends or the form unmounts.
- The authenticated audio endpoint defaults to the original stored bytes and
  accepts `format=mp3` for a bounded, on-demand local FFmpeg conversion. An
  already-MP3 source is streamed directly. Conversion uses a temporary file
  outside the webroot, a 30-second timeout, one FFmpeg worker thread and a
  two-request concurrency limit; converted bytes are never persisted as note
  metadata or a second attachment. Conversion failures return retryable
  Problem Details and leave the original unchanged.
- The New and Edit forms enforce the single-audio rule consistently: a pending
  upload or recording disables the other input until the user explicitly
  discards it, while persisted audio must be explicitly marked for deletion
  before another audio can be attached. Delete audio is local form state only;
  Undo removal restores the persisted controls, Cancel discards the pending
  deletion, and Save sends the explicit `removeAudio: true` instruction with
  the text and Customer changes. The final-state content invariant rejects an
  audio-only note unless meaningful text is supplied in the same save. Text and
  Customer drafts remain unchanged when pending audio changes are discarded.
- MVP-009 introduces no automatic expiration or retention cleanup. Owners
  explicitly delete notes; deployment backup policy governs historical copies.

Each note has at most one audio object. Audio replacement is not supported in
MVP-009. A separate audio upload attaches audio only to a text-only note; an
existing audio object returns `409 private_note_audio_exists`. The immediate
audio DELETE operation remains available for API clients and is allowed only
when text remains. The edit form uses deferred deletion through the
transactional PATCH so an audio-only note may add text and remove audio in one
save.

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

PostgreSQL stores note metadata, owner user ID, optional mutable Customer ID,
text, audio metadata, timestamps, concurrency token and an opaque storage
reference. The Customer foreign key is restrictive/no-action. Physical audio
paths and storage keys never cross the API boundary. The incremental
`20261023192143_PrivateNoteAudioStorage` migration adds only the four nullable
audio metadata columns to the existing `PrivateNotes` table.

Audio bytes are stored outside the webroot in the existing private persistent
Compose volume. The application uses this deterministic sequence:

1. Stream the upload to a private temporary file under the configured storage
   root, enforcing the byte bound while receiving it.
2. Inspect actual media/container data and duration metadata. Reject and remove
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

The edit-form removal path locks the owner row, validates the ETag, Customer
reference and final content invariant, detaches audio metadata in the same
PostgreSQL transaction as text/Customer changes, commits, and only then removes
the old binary. A database failure therefore cannot lose the referenced file;
a physical cleanup failure leaves no API-visible audio and the existing
bounded reconciliation pass retries the unreferenced file during later storage
operations. Repeated cleanup is idempotent. The immediate audio DELETE and
whole-note DELETE retain their existing API behavior. This is an
application-level consistency protocol, not a distributed transaction, event
bus or dedicated worker. Historical backup copies may retain deleted bytes
until the deployment's normal backup retention expires.

## 4. Approved API surface (Slices 1-2 runtime available)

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
server-selected content type and no path disclosure. The audio endpoint accepts
optional `format=original|mp3` (default `original`); `mp3` is an on-demand local
conversion with no permanent output.

The RFC 7396 PATCH accepts `customerId` and `removeAudio` as optional members:
omission preserves the current value, a UUID replaces it and explicit `null`
clears the association. `removeAudio` omission or `false` preserves audio;
`true` removes the existing audio as part of the same update. The owner must
supply the current ETag, and a customer reference is validated before the note
mutation is committed.

Problem Details use stable codes for validation, unsupported/invalid media,
including `audio_duration_exceeded` only when the calculated WebM duration is
over the limit and `audio_duration_unknown` when no reliable bounded duration
can be established; other stable codes cover
`private_note_empty`, `private_note_audio_exists`, `customer_has_private_notes`,
`idempotency_conflict`, stale/missing ETags and retryable storage failure.
All eight operations above are runtime available. Runtime OpenAPI exposes the audio
subresource operations, multipart headers, concrete binary media types and
safe audio metadata schema; no storage key or filesystem path is returned.

## 5. Frontend and cache boundary

The PWA reuses the existing server-state cache. List/detail keys include the
singleton workspace, authenticated owner/session context, customer filter,
search and pagination. Create, text update, deferred audio removal, audio
attach and note delete invalidate the affected owner-scoped detail and list entries while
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
4. Customer references are optional, owner-editable, workspace-valid and
   restrictive; customer deletion returns `409 customer_has_private_notes`.
5. Actual media content, container duration metadata and byte size are validated against
   10 minutes and 26,214,400 bytes for MP3, WAV, M4A and WebM/Opus.
6. Note creation and audio attachment are idempotent under sequential and
   concurrent equivalent retries; conflicts return `409` and no raw audio is
   stored in idempotency records.
7. PATCH, note DELETE and audio DELETE/attach require current strong ETags and
   leave no partial metadata/file mutation on stale or failed requests. PATCH
   can remove audio only when the intended final state still has meaningful
   content.
8. Storage failures, interrupted uploads and deletion failures are retryable,
   do not expose partial audio and are covered by bounded orphan cleanup.
9. Audio playback and format downloads are authenticated, owner-scoped and absent from query or
   browser caches; backups are documented as a separate retention domain.
10. The PWA preserves owner/workspace cache isolation, background revalidation,
    stale-response guards, accessible cancellation and responsive error states.
11. PostgreSQL/Testcontainers, contract, security, frontend and migration
    tests cover the negative cases, and existing CRM behavior remains green.

## 7. Implementation slices (authorized increment; Slices 1-2 complete)

### Slice 1 — Private Notes foundation — DONE

Implement the Recordings domain, additive persistence, owner authorization,
Customer contract, text-only CRUD/list/detail, idempotency and the basic
cached PWA surface. Verify user-bound Bearer rejection, cookie CSRF, ETags,
restrictive Customer deletion and cross-owner isolation.

Slice 1 is implemented and validated. Its focused validation covers the
editable association, owner isolation and the text-only runtime foundation.

#### Slice 1 validation evidence

- `dotnet build Dictatia.slnx --no-restore` passed with zero warnings/errors.
- PostgreSQL/Testcontainers `PrivateNoteIntegrationTests`: 18/18 passed,
  including migration, owner isolation, active-membership denial, app-only
  Bearer rejection, Customer deletion restriction, association clearing and
  replacement, ETag rotation and concurrent writers. The full integration
  suite passed 169/169 in three consecutive runs with normal parallelism.
  `ActivityIntegrationTests` passed 18/18 in three consecutive class runs,
  and the previously intermittent tampered-cursor test passed 30/30 in a
  sequential focused run after its deterministic byte-level tampering fix.
- Unit tests: 111/111 passed. Contract tests: 16/16 passed.
- Runtime OpenAPI integration validation passed for the text operations,
  security alternatives, query/header metadata, ETags, response schema bounds
  and the implemented audio paths.
- Frontend Vitest: 9 files, 141 tests passed; TypeScript lint and production
  build passed.
- `dotnet ef migrations has-pending-model-changes` and `git diff --check`
  passed. Redocly CLI was not available in the environment; repository
  contract tests and the runtime OpenAPI test were used instead.

### Slice 2 — Audio capture and storage — DONE

Slice 2 implements private temporary/final storage, actual media and duration
metadata validation, including WebM/Opus EBML timebase and Cluster timestamp
fallbacks for MediaRecorder files without finalized duration metadata, atomic multipart create, audio attachment/playback/delete,
foreground MediaRecorder/manual upload fallback, `.webm`/`.weba` round-trip
compatibility and a live recording level indicator, plus bounded orphan cleanup.
The audio download action also lets an owner choose the original representation
or a temporary on-demand MP3 conversion. FFmpeg is installed in the API runtime
image; conversion is owner-authorized, bounded and never persisted.
The focused PostgreSQL, runtime OpenAPI and frontend tests cover supported
format variance, spoofed/corrupt media, WebM duration units and timestamp
fallbacks, limits, cancellation, partial failure cleanup, concurrent/idempotent
retries and cache invalidation. No browser-generated binary fixture is checked
into the repository; the WebM regressions use bounded EBML/Opus fixtures and a
manual Chrome MediaRecorder upload remains a documented browser-specific
release check rather than a checked-in fixture.

The default storage path is `private-data/private-note-audio` under the
application base directory. Compose deployments bind the persistent
`dictatia-private-note-audio` volume at `/var/lib/dictatia/private-note-audio`;
the current Compose project names the Docker-managed volume
`deploy_dictatia-private-note-audio`. `docker volume inspect` reports the
Linux mountpoint `/var/lib/docker/volumes/deploy_dictatia-private-note-audio/_data`;
Docker Desktop's host-side VM backing path is not exposed as a Windows path by
this environment. Operators must include the named volume and PostgreSQL
metadata in backup and restore procedures, restoring both consistently.

### Slice 3 — Hardening and release review — DONE

Slice 3 completed the release hardening checks without changing the approved
API or persistence design. The reproducible `deploy/mvp009-audio-smoke.ps1`
path starts an isolated PostgreSQL/API Compose project, generates a synthetic
real WebM/Opus fixture with the API image's FFmpeg, creates and reads a note
over HTTP, verifies byte-identical original downloads, performs on-demand MP3
conversion, validates the MP3 with `ffprobe`, checks private-storage and
temporary-file cleanup, and verifies persistence after API restart and
recreation without deleting volumes. The script removes only its own
disposable project and volumes unless `-KeepResources` is supplied.

Release evidence:

- `dotnet build Dictatia.slnx --no-restore`: passed, 0 warnings/errors.
- PostgreSQL/Testcontainers integration: two consecutive complete runs passed
  178/178; the focused audio-deletion regressions passed 7/7.
- Unit tests: 111/111 passed. Contract tests: 16/16 passed.
- Frontend Vitest: 9 files, 150/150 passed; TypeScript lint and production
  build passed outside the sandbox because esbuild requires access denied by
  the sandbox's path resolver.
- `dotnet ef migrations has-pending-model-changes --no-build`: no pending
  model changes. `dotnet format ... --verify-no-changes` and `git diff --check`
  passed. Compose configuration and the API image build passed.
- Real Docker smoke: WebM/Opus upload, original download, MP3 conversion,
  valid `audio/mpeg` output, unchanged original bytes, no permanent MP3,
  empty conversion-temp directory, HTTP 404 for direct static access, and
  successful restart/recreation persistence checks.

The generated fixture is representative FFmpeg WebM/Opus, not a Chrome
MediaRecorder capture. Browser-specific acceptance of a recording produced by
the exact target Chrome version remains a manual release check; the parser
regressions cover missing Duration, EBML timebase units, unknown-size segments,
cluster timestamps and `.weba` handling. Human review and merge completed
through PR #17, and the release evidence recorded above closes MVP-009.

## 8. Definition of Done and remaining implementation risks

The product decisions, module ownership, API operations, authorization,
privacy, persistence, media, deletion, idempotency and test expectations are
approved. MVP-009 satisfies the repository Definition of Done and is now
`DONE` after completion of Slices 1-3, release validation, human approval and
merge.

The following are implementation acceptance prerequisites, not unresolved
product decisions:

- the existing Bearer handler must provide a verifiable user identity before
  any Bearer private-note operation is enabled; current app-only integration
  credentials remain fail-closed;
- browser-specific Chrome MediaRecorder acceptance remains a manual check for
  the deployed browser version because no browser-captured binary fixture is
  checked into the repository;
- application-level orphan reconciliation remains bounded, observable and
  safe across restart/restore without becoming a new worker subsystem.

Slice 1 and Slice 2 runtime endpoints, migrations, storage and frontend surface
plus Slice 3 hardening are implemented. MVP-009.1 is a separate `DONE`
follow-up for multiple independent audio clips and is not part of this release.
MVP-010 durable AI jobs is now `DONE` through its separately approved
increment. MVP-011 provider integration and MVP-012 draft confirmation remain
future increments and are not authorized by MVP-009.

## 9. Closure and follow-up scope

MVP-009 is closed at merged commit `c0d52fc` (PR #17). The delivered scope
matches the approved API, privacy, storage, concurrency, idempotency and PWA
decisions. Multiple independent audio clips per PrivateNote are explicitly
deferred to [MVP-009.1 - Multiple Audio Clips](MVP-009.1-MULTIPLE-AUDIO-CLIPS.md)
(`READY`). Its architecture and staged OpenAPI contract are approved, while
runtime implementation remains a separate task; this follow-up does not
change MVP-009 or its implemented API.


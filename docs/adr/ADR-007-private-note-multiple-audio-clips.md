# ADR-007: Multiple Audio Clips for Private Notes

- **Status:** Accepted; MVP-009.1 Slices 1-3 implemented; release review remains
- **Date:** 2026-10-25

## Context

MVP-009 deliberately stores at most one optional audio object on the
owner-private `PrivateNote` aggregate. Users need to retain several
independent recordings without weakening owner privacy, Customer association,
optimistic concurrency or the existing Save/Cancel workflow. Dictatia is still
in development: there are no production installations or historical customer
data that require a compatibility migration or audio backfill.

The existing Recordings module already provides actual media validation,
private filesystem storage, bounded on-demand MP3 conversion, idempotency and
reconciliation. A second attachment subsystem or a separate aggregate would
duplicate those boundaries.

## Decision

Keep `PrivateNote` as the Recordings aggregate root and add an owned
`PrivateNoteAudioClip` child entity. A clip has a server-generated UUID,
immutable note association, sanitized display filename, validated content type,
byte length, duration, creation timestamp and an opaque unique storage key.
Ownership and authorization are inherited through the parent; the child has no
independent owner or permission model. Clips are returned as bounded
`audioClips` metadata in the owner-authorized note representation and are
ordered by `CreatedAtUtc`, then UUID. Clip titles, manual reordering and
clip-level ETags are not introduced.

The approved limits are 10 minutes and 25 MiB per clip, 12 clips per note,
60 aggregate minutes and 200 MiB aggregate bytes. Deployments may configure
values within server-enforced safe maxima. The final intended state is checked
under a lock on the parent note.

### Save and API boundary

Pending additions and removals remain local to the browser. One multipart Save
contains an `operations` JSON part and repeated `audio` parts. It may change
text, Customer association, add clips and remove explicit `removeClipIds` in
one operation. An individual Undo restores a pending removal; Cancel discards
all pending changes. The existing JSON Merge Patch remains available for
compatible text/Customer operations.

The authoritative staged contract embeds `audioClips` in `PrivateNote`, adds
the nested
`/api/v1/private-notes/{noteId}/audio-clips/{clipId}/audio` download route and
supports repeated audio parts on create. It does not add a clip metadata list
or immediate clip-delete endpoint. Legacy single-audio endpoints remain during
the v1 compatibility period: zero and one clip preserve their documented
behavior, while an ambiguous multi-clip operation returns
`409 private_note_multiple_audio_clips` and never selects a clip implicitly.

### Concurrency and idempotency

Every multipart Save requires the current parent `If-Match` value. A successful
Save changes the parent concurrency token exactly once. A stale tag returns
`412` without side effects. The operation uses the existing actor-, note- and
operation-scoped idempotency convention; an equivalent retry returns the
original committed representation even if the current ETag has since changed,
while a different fingerprint returns `409 idempotency_conflict`. The
idempotency record and metadata mutation commit atomically in PostgreSQL; raw
audio is never stored there.

The service distinguishes an in-progress attempt from a completed operation by
the existing operation-record state and transaction boundary. A failed
pre-commit attempt remains retryable and leaves no successful representation;
an operation is replayable only after its metadata mutation and response
representation have been committed.

### Storage consistency

The service stages and validates every new file, authorizes and locks the
parent, checks the ETag, removals, quotas and final content invariant, finalizes
opaque files, and commits all clip metadata plus idempotency state in one
PostgreSQL transaction. Removed files are deleted after commit and
unreferenced files are handled by the existing bounded reconciliation pass.
PostgreSQL and the filesystem are not presented as one native transaction:
staging/finalization failures clean their known files, a database rollback
leaves metadata unchanged, a lost HTTP response is recovered by an identical
idempotent retry, and post-commit file-cleanup failures leave database metadata
authoritative while reconciliation retries cleanup.

### Development-stage schema evolution

Implementation preserves the existing EF Core migration history and adds an
additive migration for `PrivateNoteAudioClips`, its indexes and its restrictive
parent relationship. Obsolete single-audio columns may be removed as part of
the same development schema evolution once the new runtime no longer needs
them. Fresh databases must apply the complete migration chain. Development
databases may be recreated; no production backfill, historical filename
recovery, zero-downtime compatibility window or historical rollback plan is
required.

## Alternatives considered

- **Keep one audio column:** rejected because it cannot represent independent
  recordings and would force replacement or silent data loss.
- **Temporary server-side uploads:** deferred. Local pending additions keep
  Save/Cancel simple and avoid temporary ownership, expiry and cleanup state;
  bounded aggregate limits keep browser memory predictable.
- **Generic attachment subsystem:** rejected as speculative infrastructure
  outside the approved increment.
- **Clip-level mutation APIs and ETags:** rejected for now. The parent note is
  the concurrency boundary and a single Save gives atomic text, Customer and
  clip semantics.
- **Database/filesystem distributed transaction or worker:** rejected because
  the existing stage/commit/reconcile protocol is sufficient for this MVP.

## Consequences

The design supports several independent recordings while preserving strict
owner privacy, one Save/Cancel decision, parent-level optimistic concurrency,
retry-safe writes and the existing private-volume boundary. It requires a
bounded multipart request, local browser memory for pending files and an
application-level cleanup protocol. Legacy clients must handle an explicit
conflict when a single-audio operation becomes ambiguous. Future transcription
or per-clip collaboration can use stable clip UUIDs but is outside MVP-009.1.

Slices 1-3 have added the child migration, repeated-file API, multipart Save,
nested clip download and multi-clip frontend editor with the approved
concurrency, idempotency and storage boundaries. The documented automated
hardening is complete; human review, clean-host Docker/FFmpeg smoke and manual
browser MediaRecorder verification remain. This ADR does not mark MVP-009.1
`DONE` or authorize the next increment.


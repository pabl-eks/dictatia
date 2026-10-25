# ADR-006: Private Notes and Associated Audio Storage

- **Status:** Accepted and implemented for MVP-009 Slices 1-3; MVP-009 DONE at merged PR #17 (`c0d52fc`)
- **Date:** 2026-10-23

## Context

MVP-009 needs a small voice-to-visit entry point without exposing personal
notes to the shared CRM team. The Recordings module is the appropriate owner
for one aggregate that supports text-only, audio-only and combined notes. The
existing application uses PostgreSQL, a private Compose volume and a shared
frontend server-state cache. It also uses technical integration credentials
that are intentionally not ASP.NET Identity users.

## Decision

Keep `PrivateNote` as the primary aggregate owned by Recordings. Each note has
one owner derived from an authenticated user identity, optional editable
Customer association, optional trimmed text and optional associated audio. At
least one meaningful content type is required. Activities, Commitments and
sharing are outside MVP-009. Admin role alone never bypasses ownership.

Cookie operations use the existing session and CSRF protections. Bearer
operations use independent `private-notes.read` and `private-notes.write`
permissions, but only when the token also identifies one authenticated user
unambiguously. Current application-only integration credentials identify a
technical integration rather than a user and are denied private-note access;
no new authentication mechanism is introduced. Active membership and owner
authorization are checked for every operation, with generic unauthorized/not-
found behavior.

The optional Customer reference is validated through a narrow Customers
application contract and is owner-editable through ETag-protected PATCH. The
restrictive Customer reference means customer deletion returns
`409 customer_has_private_notes` while notes remain unchanged. The association
never grants another user access. RFC 7396 PATCH distinguishes omitted
`customerId` (preserve), a UUID (replace) and `null` (clear).

Audio is accepted only as MP3, WAV, M4A or WebM/Opus after actual
content/container validation. WebM/Opus accepts both `.webm` and `.weba`
filename extensions and MIME parameters such as `codecs=opus` are not used as
the trust boundary. WebM duration uses the EBML nanosecond
`TimecodeScale` and finalized `Duration` when present, or bounded audio
timestamps and Opus packet duration when MediaRecorder omits final metadata.
Indeterminate duration is rejected with a distinct validation code. The hard
limits are 10 minutes and 25 MiB (26,214,400 bytes). Original audio remains
stored without transcoding. The
PWA displays an elapsed timer and RMS-based live microphone level meter during
MediaRecorder capture, with reduced-motion handling and explicit resource
cleanup. Each note has
at most one audio object; a separate audio upload cannot replace existing
audio. The immediate audio DELETE operation is allowed only while text remains;
the edit form instead marks deletion locally and sends `removeAudio: true` with
the text/Customer PATCH so an audio-only note can add text and remove audio in
one save.

Note creation and separate audio attachment use multipart form data and the
existing seven-day, 16–128 character idempotency convention. Equivalent
retries converge; conflicting fingerprints return `idempotency_conflict`;
raw audio is never stored in idempotency records. PATCH and all destructive or
audio mutations require strong `If-Match`.

Original audio remains stored without transcoding. The owner-authorized audio
endpoint defaults to the original bytes and can accept `format=mp3` to perform
a bounded, on-demand local conversion with FFmpeg. Already-MP3 sources are
streamed directly. Conversion uses an unpredictable temporary file outside the
webroot, explicit process arguments (never a shell), one encoder thread, a
30-second timeout and a two-request concurrency limit. The temporary MP3 is
deleted when the response stream is disposed; no converted attachment,
metadata or cache entry is persisted.

Audio bytes are stored outside the webroot in the existing private persistent
Compose volume under opaque unpredictable keys. PostgreSQL stores ownership,
text, audio metadata, the owner-editable Customer reference, timestamps, the
concurrency token and an opaque storage reference. The application streams to
a private temporary file, validates it, atomically moves it to a final key,
then commits metadata. Failed metadata commits remove the final file; failed
binary operations leave no successful representation and keep the idempotency
operation retryable. A bounded reconciliation pass during later storage
operations removes unreferenced final and age-bounded temporary files. The
additive `20261023192143_PrivateNoteAudioStorage` migration adds the four
nullable audio metadata columns. Compose mounts
`dictatia-private-note-audio` at `/var/lib/dictatia/private-note-audio`; the
operator must include this volume in backup and restore procedures. In the
current Compose project the Docker-managed volume is
`deploy_dictatia-private-note-audio`, whose inspected Linux mountpoint is
`/var/lib/docker/volumes/deploy_dictatia-private-note-audio/_data`; Docker
Desktop's Windows host-side VM path is intentionally not assumed.

The edit-form removal path locks the owner row, validates the ETag, Customer
reference and final content invariant, detaches audio metadata in the same
PostgreSQL transaction as text/Customer changes, commits, and only then removes
the old binary. A database failure therefore cannot lose the referenced file;
a physical cleanup failure leaves no API-visible audio and the existing bounded
reconciliation pass retries the unreferenced file during later storage
operations. The immediate audio DELETE and whole-note DELETE retain their
existing API behavior. This application-level protocol avoids a distributed
transaction, worker, event bus and object-store dependency. Deployment backup
policy governs historical copies; active deletion does not promise immediate
backup erasure.

The frontend reuses the existing server-state cache for owner-scoped metadata.
Workspace/session/owner/query identity is part of every key and mutation
invalidates affected detail and list entries. Audio bytes are fetched only by
an authenticated playback/download action and are never cached or persisted in
browser storage.

## Rationale

One aggregate avoids a parallel Notes module and keeps text fallback and
future audio/AI hand-off coherent. Owner-derived authorization prevents a
client-supplied user ID from becoming an access boundary. Restrictive
Customer references preserve existing deletion semantics. Local private
storage is the smallest deployable option for the single-workspace MVP, while
the bounded reconciliation path addresses filesystem/database failure without
inventing distributed infrastructure.

## Consequences and trade-offs

Positive consequences are strict privacy, one ownership model, atomic
text/audio creation, deterministic retry behavior, authenticated playback
without path disclosure and a direct future hand-off to AI jobs. Costs are
local-volume backup/restore responsibility, media-format variability between
browsers, application-level orphan reconciliation and the need to provision a
user-bound Bearer identity before enabling integration clients. App-only
integration tokens remain intentionally unusable for private notes.

## Alternatives rejected or deferred

- A separate Notes module would duplicate ownership, Customer association and
  storage rules.
- A recording-only aggregate would make text-only notes awkward.
- External object storage, a distributed transaction, an event bus or a
  dedicated cleanup worker are deferred until measured operational evidence
  requires them.
- A permanent converted-audio attachment, external conversion API, cache or
  background conversion worker is rejected; on-demand local MP3 conversion is
  intentionally bounded to the download request.
- Shared/private-per-field visibility and Activity/Commitment links are not
  MVP-009 behavior.

## Revisit triggers

Revisit this ADR if audio volume or restore requirements exceed the Compose
volume, conversion demand exceeds the bounded local limits, a supported authentication
mechanism can provide user-bound Bearer identities, private sharing is
requested, or AI processing needs a durable boundary not expressible through
the Recordings and Customers contracts.


# ADR-008: Owner-Private AI Jobs and Content Lifecycle

- **Status:** Accepted decision; MVP-010 implementation complete; governs later AI-processing increments
- **Date:** 2026-10-31

## Context

ADR-006 and ADR-007 establish owner-private notes, clips and private file
storage. MVP-010 adds durable processing of those clips; later increments add
transcripts and proposals. The current application-only integration credential
identifies a technical application, not the note owner. A worker must resume a
persisted job after restart even when its initiating user's browser session has
ended. File deletion and PostgreSQL changes cannot share a native transaction.

## Decision

- Recordings remains the authority for private notes, clips, owner checks and
  file lifecycle. AI Processing owns job state and private derived content. A
  job identifies its authenticated owner, note and exact ordered clip IDs;
  processing uses a narrow Recordings application boundary rather than direct
  filesystem paths or client-provided storage keys.
- Creation, status reads and retries of owner-private recording jobs require
  current authenticated user identity, active workspace membership and object
  ownership. The current app-only integration credentials cannot claim a
  private-note owner and receive no general access to these jobs, transcripts
  or proposals. Do not grant nominal `ai.jobs.read`/`ai.jobs.create` Bearer
  permissions without a separately approved user-bound identity and supported
  operation.
- The API-hosted worker claims persisted work using lease and heartbeat state
  in PostgreSQL. It may finish work after the browser session ends; it does not
  impersonate a user or use a delegated token. Before reading source bytes or
  sending them to a provider, it rechecks that the recorded owner remains an
  active member and that the source still belongs to that owner. A lease
  generation or equivalent
  fencing condition prevents an expired worker from overwriting a later
  attempt. MVP-010 Slice 4 implements a PostgreSQL-clocked heartbeat and lease
  renewal, cancellation after lease loss, recovery after restart with fencing,
  a maximum of three automatic attempts per execution, persisted backoff and
  idempotent manual retry for recoverable failed jobs. Whole-note deletion
  removes associated AI jobs and private results through the approved lifecycle.
  These controls do not make external provider side effects transactional.
- Keep original audio private by default until owner-initiated deletion. A
  deleted source cannot be silently replaced by another clip: processing must
  stop or report a recoverable source-unavailable result. Already persisted
  private transcript/proposal data remains owner-authorized while its note
  exists. Whole-note deletion must invalidate pending jobs, remove associated
  private derived payloads and avoid dangling file references; confirmed shared
  CRM records are not deleted by that action. Preserve only minimal
  non-sensitive confirmation metadata where needed for idempotency/audit.
  Specify exact API errors and cleanup order in the owning increment.
- Continue ADR-006/007's stage, finalize, metadata commit and reconciliation
  protocol for audio. No database/filesystem atomicity or distributed
  transaction is claimed. Provider-side retention and backups require
  disclosure in their relevant increments.
- Before integrating real providers in MVP-011, evaluate cooperative
  cancellation, provider idempotency where available, duplicate billable work
  and consumption/cost limits. Revalidate each source through the Recordings
  boundary immediately before reading or sending it, so deleted or invalid
  sources do not trigger unnecessary provider calls.

## Alternatives considered

- **Let technical credentials access every recording job:** rejected because
  they cannot establish owner identity and would bypass ADR-006 privacy.
- **Keep a live user session or mint delegated worker tokens:** rejected; the
  persisted job and server-side worker are sufficient to resume processing.
- **Copy every clip into an AI-specific file store:** rejected for MVP because
  it duplicates private storage and deletion responsibilities.
- **Use an external queue or worker service:** deferred until load or fault
  isolation evidence requires it.

## Consequences

The worker can recover without weakening external owner authorization. Job
creation and result retrieval require object-level and negative authorization
tests; lease expiry and source deletion need concurrency tests. Private
content deletion requires coordinated metadata and best-effort physical
cleanup, with reconciliation after failures. This ADR governed the completed
MVP-010 implementation and continues to constrain later AI-processing
increments.

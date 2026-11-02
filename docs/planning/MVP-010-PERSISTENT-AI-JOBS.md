# MVP-010 - Persistent AI Jobs with Fake Providers

**Status:** MVP-010 `DONE`; Slices 1–4 `DONE`; global validation `APPROVED`
**Scope:** MVP-010 only  
**Depends on:** MVP-009 and MVP-009.1 (`DONE`)  
**Owner module:** AI Processing; private audio ownership and source access remain in Recordings  
**Date:** 2026-11-02

## Objective and approved scope

Add durable owner-private jobs for processing selected audio clips from a
`PrivateNote`. MVP-010 uses PostgreSQL, an API-hosted worker, lease recovery,
small transcription and extraction ports, deterministic fake providers,
versioned private results, bounded retries and owner authorization. All
processing uses the exact source clip identifiers selected when the job was
created. The first slice implements only job persistence and the private API;
it does not process audio.

## Architectural and security decisions

- `AIJob` owns job state, source references, idempotency metadata and derived
  results. Recordings remains authoritative for notes, clip ownership and
  storage. AI Processing obtains source metadata or streams only through a
  narrow Recordings application contract; it never receives storage keys or
  copies audio files.
- A job records its authenticated owner, private note, ordered clip UUIDs and
  a deterministic source fingerprint. The server derives the owner from the
  active authenticated session and validates the note and every requested
  clip before inserting the job. A note deletion cascades to its jobs and
  private results. A deleted clip is never silently replaced.
- External job operations require an active user session and owner match.
  App-only integration Bearer credentials have no owner identity and cannot
  access jobs. Cookie-authenticated writes require CSRF protection.
- Creation uses an owner-scoped `Idempotency-Key` and order-sensitive request
  fingerprint. Identical concurrent requests converge on one job; reuse with
  a different note or clip sequence conflicts. Idempotency metadata expires after
  seven days and does not contain audio or transcript content.
- Status values are `PENDING`, `PROCESSING`, `COMPLETED` and `FAILED`.
  Slice 1 can return only `PENDING`. API contracts expose only operations
  implemented by the current slice; retry was added in Slice 4.
- Worker claims use a PostgreSQL lease and fencing generation. Automatic
  processing is bounded to three attempts per execution. Manual retries are for
  recoverable failures only, are idempotent and subject to abuse controls; an
  arbitrary one-retry limit is not imposed. Missing source clips are
  non-retryable.
- Partial outputs are versioned JSONB on the job row, with completed clip IDs
  and incremental writes guarded by the current fencing generation. No
  separate transcript table, message broker, worker service or generic plugin
  framework is introduced.

## Slices and acceptance criteria

### Slice 1 - Persistence and private API (`DONE`)

**Scope:** AIJob model, additive EF Core migration, OpenAPI contract for the
implemented operations, idempotent creation, owner-private detail and list,
active membership, note and clip validation, and authorization tests.

**API:** `POST /api/v1/ai-jobs`, `GET /api/v1/ai-jobs/{jobId}` and
`GET /api/v1/ai-jobs`. The collection accepts bounded pagination; list order is
`CreatedAtUtc` descending then job UUID descending. Creation accepts a note ID
and a nonempty unique selection of its audio clip UUIDs; the server validates
that every clip belongs to the note and preserves the exact submitted order in
the job and both fingerprints. Reordering the same clips changes the request
fingerprint. Creation returns `202 Accepted`; an identical idempotent replay
returns the existing job. Missing or foreign notes/clips use generic not-found
behavior.

**Acceptance:** an active owner can create and retrieve a `PENDING` job; no
audio bytes or storage keys are stored in the job; identical retries produce
one row; a changed payload with the same key conflicts; foreign owners,
inactive sessions and app-only Bearer callers cannot access another user's
job; list pagination is bounded and stable; the OpenAPI contract matches the
three runtime operations.

**Tests:** domain validation and order-sensitive fingerprints; OpenAPI contract
operation/security/schema checks; PostgreSQL integration tests for creation,
idempotency, invalid source selection, owner isolation, inactive membership,
app-only Bearer denial, CSRF and pagination.

**Risks:** source selection can race with a note edit or clip deletion. Resolve
it while holding the parent note lock in the same PostgreSQL transaction as job
creation. The note foreign key cascades job deletion. A single deleted clip is
reported unavailable by the future worker and is never substituted.

**Exclusions:** worker, providers, processing, transcript/result payload,
retry endpoint, proposals, CRM writes and UI.

**Review and verification:** Human approval recorded on 2026-11-01. Release
build passed with zero warnings; 120 unit tests, 17 contract tests and five
AI Jobs PostgreSQL/Testcontainers integration tests passed. Format verification,
OpenAPI contract/runtime checks and `git diff --check` passed. Final review
corrections preserve submitted clip order in persisted IDs and both fingerprints,
and add migration target metadata matching the EF model and snapshot with no
pending differences.

### Slice 2 - Worker and basic fake processing (`DONE`)

**Scope:** API-hosted `BackgroundService`, PostgreSQL claim/lease and fencing,
restart recovery, narrow transcription/extraction interfaces, deterministic
fake providers and a basic persisted result.

**Acceptance:** a job completes without a paid service; a process restart
recovers an expired lease; concurrent workers claim distinct jobs; an expired
worker cannot overwrite a successor; fake output is deterministic and private.

**Tests:** worker unit tests, Testcontainers lease/concurrency tests and
integration tests that recreate the API host while retaining PostgreSQL.

**Risks:** multiple API replicas run the worker. PostgreSQL locking and a
small per-instance concurrency bound prevent duplicate claims and unbounded
work. Provider exceptions must be mapped to safe codes and must not log
private content.

**Exclusions:** real providers, external queues and partial multi-clip
recovery.

**Review and verification:** Human approval recorded on 2026-11-02. Release
build passed with zero warnings; 122 unit tests, 17 contract tests and 198
PostgreSQL/Testcontainers integration tests passed. Format verification,
OpenAPI contract/runtime checks and `git diff --check` passed. The final review
confirmed PostgreSQL-backed claims and fencing, lease-expiry recovery,
owner-private result persistence, source validation and no CRM writes. The
absence of lease heartbeat is temporarily accepted because the current fake
providers complete immediately.

**Follow-up decisions:** Slice 4 implemented lease renewal, bounded retry and
backoff, and deterministic coverage for provider exceptions, host cancellation
and transient PostgreSQL failures. Result-size limits were implemented in
Slice 3.

### Slice 3 - Ordered multi-clip processing and partial results (`DONE`)

**Scope:** process exact clips in the order selected by the user, persist provenance and each
completed transcript incrementally, validate versioned structured output,
resume valid progress after restart and enforce output-size limits.

**Acceptance:** each result identifies its source clip; submitted ordering is preserved;
completed clip output survives a later clip failure and restart; invalid or
oversized extraction output cannot be marked complete; no clip is duplicated
or substituted.

**Tests:** multi-clip unit and integration cases for order, partial failure,
restart, schema validation, maximum result size, deleted clips and stale
fencing generations.

**Risks:** JSONB output can grow beyond reasonable database limits. Enforce
bounded transcript and extraction sizes before persistence.

**Configurable defaults:** 65,536 UTF-8 bytes per clip transcript, 524,288
bytes across transcripts, 65,536 bytes for extraction and 1,048,576 bytes for
the complete persisted JSON document. Configure these under
`AIProcessing:ResultLimits` or through the corresponding `DICTATIA_AI_JOB_*`
Compose variables.

**Implementation and verification:** Human approval recorded on 2026-11-02.
The Release build passed with zero warnings; 128 unit tests, 17 contract tests
and 15 AI Jobs PostgreSQL/Testcontainers integration tests passed. Format
verification, OpenAPI contract/runtime checks and `git diff --check` passed.
New source SHA-256 fingerprints are canonical lowercase hexadecimal; the final
compatibility correction preserves the existing idempotency fingerprint
format and safely reads, recovers and returns historical uppercase source
fingerprints without a data migration. No migration was needed.

**Exclusions:** proposals, confirmation and any CRM mutation.

### Slice 4 - Automatic/manual retries and security closure (`DONE`)

**Scope:** classify recoverable and terminal failures, define retry and backoff
policy, cap automatic attempts at three per execution, add owner-authorized
idempotent retry, handle source and membership deletion, apply abuse controls,
complete security/concurrency validation and renew leases while work is active.

**Implementation and verification:** Human approval recorded on 2026-11-02.
Each claim consumes one of three automatic attempts per execution,
including the initial attempt. PostgreSQL time controls retry scheduling and
lease checks; exponential backoff starts at five seconds and is capped at sixty
seconds. The API-hosted worker renews leases periodically using a separate
short-lived database scope. A lost lease or failed heartbeat cancels provider
work and leaves persisted state for a legitimate later claimant to recover.
Manual retry is limited to `FAILED` jobs with recoverable errors, requires the
expected execution number and an idempotency key scoped by user, operation and
job, retains the job ID and valid partial results, and resets the three-attempt
budget for the new execution.

Release build passed with zero warnings and errors. All 129 unit tests, 17
contract tests and 207 PostgreSQL/Testcontainers integration tests passed.
Format verification, static and runtime OpenAPI checks, Compose configuration
validation and `git diff --check` passed. Integration coverage includes
provider exceptions, host cancellation, transient PostgreSQL write failure,
lease renewal and expiry recovery, stale-worker fencing, retry limits and
idempotency, source lifecycle and authorization controls.

**Acceptance:** transient errors retry only within the limit; manual retry
works only for recoverable failed jobs and does not enqueue duplicates;
deleted clips fail without substitution; deleting a note removes its jobs and
private results; inactive owners are not processed; stale workers cannot write
after deletion or lease loss; legitimate processing cannot be reclaimed solely
because it outlives the lease; no job path mutates CRM data.

**Residual risks and MVP-011 considerations:**

- Retry rate limiting is local to each API instance. This is acceptable for
  the current single-instance deployment and must be reevaluated before using
  multiple API replicas.
- Fencing prevents stale database writes but cannot guarantee cancellation of
  an external operation already in flight. Before adding real providers,
  evaluate cooperative cancellation, provider idempotency where available,
  duplicate billable operations, and consumption and cost limits.
- Before real provider calls, validate the availability of each selected
  source through the Recordings boundary immediately before access or sending
  it, avoiding unnecessary calls for deleted or invalid sources.
- Repeated user-triggered retries can amplify work. Retry requests are scoped
  to the owner and job, require idempotency and remain subject to the existing
  rate controls; each execution is capped at three automatic attempts.

These are documented considerations for MVP-011, not work included in this
increment.

**Exclusions:** separate worker deployment, real providers, editable
proposals, CRM confirmation, conversational UI and new recording features.

## Global acceptance and release checks

**Global validation status:** `APPROVED`. The four slices and the global
validation, including the rate-limiting/OpenAPI correction, received human
approval on 2026-11-02. MVP-010 is `DONE`.

### Global validation correction — AI Jobs rate limiting and OpenAPI parity

Global validation found that `POST /api/v1/ai-jobs` advertised `429` but did
not enforce a creation limit, while the unthrottled list and detail endpoints
also advertised `429`. The scoped correction reuses the existing in-process
limiter: creation has an operation-specific one-minute bucket of five requests
per active authenticated owner and thirty per source IP. It runs only after
cookie/active-membership authorization, CSRF and request-shape validation, and
before `AiJobService.CreateAsync`, so a rejected `429` cannot insert or modify
an AI Job. The creation bucket is independent from the existing retry bucket.

An idempotent creation replay can be rate-limited while its creation bucket is
exhausted; it cannot create a duplicate, and the original persisted job remains
retrievable and replayable after a later eligible request. `Retry-After` is
returned from the existing fixed-window calculation. `GET /api/v1/ai-jobs` and
`GET /api/v1/ai-jobs/{jobId}` do not gain a limiter and no longer document
`429`; creation and retry continue to document it in both static and runtime
OpenAPI. No Redis, distributed limiter, migration, ADR or retry behavior is
introduced or changed.

The correction adds PostgreSQL/Testcontainers regression coverage for the
creation threshold, `429` non-creation, user isolation, CSRF, idempotency and
static/runtime OpenAPI response parity. The four slice statuses remain `DONE`;
MVP-010 is `DONE` after the approved global closure.

**Correction verification (2026-11-02):** Release build, 129 unit tests, 17
contract tests and 22 AI Jobs PostgreSQL/Testcontainers integration tests
passed. The static OpenAPI 3.1 validator is valid; its two remaining warnings
are pre-existing `CommitmentMergePatch` one-item `allOf` notices outside this
increment. Runtime OpenAPI regression tests confirm that creation and retry
document `429`/`Retry-After`, while list and detail do not. Formatting and
`git diff --check` passed. The static AI Job schema also replaces the two
OpenAPI 3.0 `nullable` keywords with equivalent OpenAPI 3.1 JSON Schema null
types for `lastFailureCode` and `nextAttemptAtUtc`.

- OpenAPI is reviewed before endpoint implementation and contains no
  unimplemented paths.
- Active membership, owner authorization, CSRF, idempotency and safe error
  behavior are tested at every applicable boundary.
- PostgreSQL/Testcontainers tests cover migrations, concurrency and restart
  recovery; no test uses real audio, personal data or a paid provider.
- No raw audio, transcripts, storage keys, credentials or provider exception
  messages appear in logs.
- No business record is created or changed by AI Processing.
- The implementation remains in the existing API project and modular monolith.
- Each slice stopped for human review; all four slices and the global validation
  are approved and closed.

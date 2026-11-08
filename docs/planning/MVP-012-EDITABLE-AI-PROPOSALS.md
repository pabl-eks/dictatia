# MVP-012 - Editable AI Proposals and Human-Confirmed CRM Writes

- **Status:** `DONE` - human acceptance recorded 2026-11-08 after semantic extraction v3, temporal review, extraction-validation correction and final verification
- **Scope:** MVP-012 only; implementation record and approved design contract
- **Owner module:** AI Processing owns private proposals; Activities and Commitments remain authoritative for CRM writes
- **Depends on:** MVP-010 and MVP-011 (`DONE`), MVP-009/009.1 (`DONE`), and the existing Customers, Contacts, Activities and Commitments capabilities

## 1. Objective and smallest coherent slice

Allow an authenticated owner to turn a completed, owner-private AI Job into a
persistent editable proposal, resume it later, select or discard individual
items, explicitly associate an existing Customer and optional existing
Contacts, and confirm one Activity plus selected Commitments in a single local
PostgreSQL transaction. A provider, worker, browser, or integration credential
must never write CRM records.

The smallest coherent delivery includes the proposal aggregate and migration,
owner-private API, a transaction coordinator that reuses the owning CRM
modules' rules, and the minimum Private Notes UI to create/observe AI Jobs and
review, resume, edit, discard or confirm proposals. MVP-012.1 remains a later,
separate increment for recording-aware date defaults, resolving ambiguous or
unknown Customers and optional Customer creation.

## 2. Current implementation and reusable components

| Area | Implemented behavior | Reuse and boundary |
|---|---|---|
| AI Processing | `AiJob` persists owner, note, ordered clip IDs, source fingerprint, status, attempts and a versioned JSON result. `POST/GET /api/v1/ai-jobs`, list and retry operations already exist. External job operations require a user identity and owner match; app-only integration principals are rejected. | Reuse completed job results and existing job lifecycle. Proposal creation makes no provider request and does not change the job result. Extraction allows up to 15,000 output tokens, with a 256 KiB extraction-persistence bound and a ten-minute aggregate selected-audio limit by default. The API rejects over-limit creation/retry, and the worker rechecks before opening and transmitting clips. See [AI Job service](../../src/backend/Dictatia.Api/AIProcessing/Application/AiJobService.cs), [AI Job endpoints](../../src/backend/Dictatia.Api/AIProcessing/Api/AiJobEndpoints.cs) and [result validator](../../src/backend/Dictatia.Api/AIProcessing/Application/AiJobResultValidator.cs). |
| Extraction history and dates | The result document remains schema v2. Current extraction is schema v3: it preserves summary/key points and adds evidence-backed certainty (`EXPLICIT`/`INFERRED`/`UNCERTAIN`), commercial signals, activity type/status, actor/intent/category and typed temporal references with item-index links. Temporal data may be nested on a standalone `DATE`/`FOLLOW_UP` item or directly on the date-bearing `ACTIVITY`, `VISIT_PURPOSE`, `PENDING_ACTION` or `COMMITMENT` item. It contains no CRM IDs or owner assignments. Historical extraction v2 retains its original shape; extraction v1 remains summary/key points only. Prompt revision `private-visit-extraction-v3.2` keeps the extraction schema version at 3. | Keep result-document, extraction and proposal schema versions independent. Project v1 as summary-only; use the v2 lexical/context projection for historical v2 results; use v3 semantic links and the same conservative deterministic date resolver for current results. A missing optional v3 interpretation is normalized to `NOT_APPLICABLE` actor/intent fields. Malformed optional temporal values are sanitized or left unresolved while preserving item text/evidence; an invalid absolute normalization is removed so the application can parse an unambiguous date from the cited wording. Directly nested temporal data maps to its source Activity/Commitment only when the item kind, target and exact cited wording agree; otherwise keep it unresolved. Relative dates still require validated per-clip capture time and an explicit timezone. No extra provider request is made. |
| Recordings / Private Notes | Recordings owns private notes and clips. Note-save time is not a recording time. The in-app recorder now persists optional per-clip `RecordedAtUtc`; uploads and older clips remain null. | The proposal uses only the existing private source boundary and validated in-app capture timestamp, checked against server receipt time and duration. It does not read audio bytes or storage keys. |
| Customers | Shared workspace records with server-side bounded search, detail lookup, validation and ETag-protected updates. | Require the user to choose an existing Customer through the same API-backed search. MVP-012 creates or edits no Customer. |
| Contacts | Contacts are shared records nested under one required Customer. The Contacts module validates associations; Activity creation accepts optional contact IDs and checks that every Contact belongs to the selected Customer. | Allow explicit selection of existing Contacts for the selected Customer only. Do not create or edit Contacts in this increment. |
| Activities | Shared Activity requires title, type, status and UTC start instant, and supports optional UTC end instant. | A deterministic projection pre-fills type/status only when exact evidence clearly describes the kind and completed/planned state. Explicit dates and unambiguous times may be proposed; the existing end-time field is used when a clear same-day end time exists. Values remain editable. A local date and start time are still required to create the current CRM Activity. |
| Commitments | Shared Commitment has description, existing category, required active-member assignee, optional `DateOnly` due date and optional Activity/Customer references. | Reuse its domain invariants and validation through the transaction-aware operation. Candidates start unselected and unassigned. The owner must choose an active assignee for each selected Commitment; no current-user default is applied. Dates stay local date-only values and may remain empty for approximate or unresolved periods. |
| Time-zone context | No persisted user locale/time-zone preference exists. Activity UI uses the browser's local date/time behavior; Activity persists a UTC instant and Commitment persists a date-only value. New per-clip capture timestamps are proposed only for in-app recordings and may be absent/unreliable. | Require an explicit valid IANA `timeZoneId` in proposal creation and retain it as interpretation/display context. Use only a validated per-clip capture time; if absent or implausible, keep relative phrases unresolved for manual date entry. |
| Identity and authorization | ASP.NET Identity resolves an active user and membership. Private Note and AI Job endpoints enforce owner-level authorization and deny app-only integration principals. Cookie mutations validate CSRF. CRM create operations attribute records to the authenticated actor. | Apply the same owner checks to proposals. Only an active user-bound Member or Admin may confirm; integration credentials never confirm. Set CRM creator attribution to the confirming user. |
| Idempotency and concurrency | Create operations use bounded `Idempotency-Key` values, canonical request fingerprints and persisted replay records. CRM updates use opaque concurrency tokens exposed as ETags and require `If-Match`. | Use the proposal's own version/ETag for draft edits and a proposal-scoped durable confirmation receipt for the composite write. Reuse canonical fingerprinting where appropriate; do not chain the separate CRM create transactions. |
| React PWA | Private Notes uses `SearchableSelect`, `ConfirmationDialog`, server-backed Customer search, CSRF, ETags, idempotency keys and owner-context isolation. | The current workflow provides a primary editable Activity proposal and compact Commitment cards. Transcript and exact extraction evidence are accessible in collapsed sections. All first-party operations use the same API. No proposal draft is written to browser storage. See [frontend conventions](../../src/frontend/CONVENTIONS.md). |
| OpenAPI | The versioned contract defines the private proposal operations and draft schemas alongside the existing CRM and AI Job contracts. | The contract was updated before endpoint implementation. Runtime and frontend use those same secured endpoints. |

Explicit reprocessing uses the existing owner-authorized `POST /api/v1/ai-jobs`
operation with a fresh idempotency key and the prior Job's ordered source clip
IDs. It creates an independent job under the current deployed provider
configuration; previous results and linked proposals remain unchanged. The UI
offers this only for terminal `FAILED` or `COMPLETED` jobs, never for an active
job. No `AiJob` result reset, new endpoint, CRM write or automatic provider
retry is introduced.

The existing service methods for Activity and Commitment each start and commit
their own database transaction. Calling those public methods one after another
cannot satisfy the approved atomicity requirement. A narrowly scoped
application coordinator and transaction-aware operations in the owning modules
are therefore required. This follows the module and transaction boundaries in
[ARCHITECTURE.md](../../ARCHITECTURE.md) and its AI workflow decisions; it does
not require a new module, generic unit-of-work framework, queue, event bus or
distributed transaction.

For extraction capacity, failure diagnostics showed that a previous output
reached the 4,000 output-token cap. A same-density linear extrapolation
estimates about 16 minutes 34 seconds at 15,000 tokens. This is only a
calibration point: token use varies with speech density, language, extraction
content and model behavior, so no exact audio-duration-to-token guarantee
exists. The default guard is set to 600 seconds (10 minutes) total selected
audio per AI Job to match the existing per-clip recording limit. At the
observed rate this projects to roughly 9,060 output tokens and leaves about
39% token headroom. No transcript, audio content, or exact note metadata is
copied into planning documentation. Deployments may set
`DICTATIA_AI_JOB_MAX_OUTPUT_TOKENS` (256–15,000),
`DICTATIA_AI_JOB_MAX_SOURCE_DURATION_SECONDS` (up to the existing 3,600-second
Recording aggregate limit), and `DICTATIA_AI_JOB_MAX_EXTRACTION_BYTES`. An
oversized source is rejected as `ai_job_source_duration_exceeded` before job
creation or manual retry; the worker also fails legacy or source-changed jobs
before the next audio transmission. No provider was called for this change.

## 3. Scope and non-goals

### In scope

- Generate at most one persisted proposal per completed AI Job, on explicit
  user request; generation is a deterministic projection of stored output and
  makes no additional AI call. A discarded proposal can be restored while its
  source Job exists; a confirmed proposal is terminal.
- Keep the proposal, transcript, source evidence and draft private to the AI
  Job owner. Persist edits and selections so review can resume after reload or
  interruption.
- Require an explicit existing Customer selection before confirmation. Permit
  optional existing Contact links only when each Contact belongs to that
  Customer.
- Create one new Activity and zero or more selected new Commitments. Keep the
  source evidence and certainty visible while separating immutable source data
  from editable user values.
- Parse a bounded set of supported temporal expressions from current v3 `DATE`
  and `FOLLOW_UP` items and historical v2 literal items. Propose only dates
  with unambiguous values, trusted reference and explicit target; preserve all
  other original phrases and partial interpretation for user resolution.
- Persist a timestamp for audio captured by the in-app recorder only, reusing
  the existing in-memory capture-start clock. File uploads receive no inferred
  recording date; implausible device-clock values are treated as unavailable.
- Record the confirmer and a private confirmation receipt linking the source
  Job to the created Activity and Commitments.
- Preserve a safe, non-sensitive creation-origin marker on confirmed shared
  CRM records so it remains identifiable after source-note deletion.
- Integrate the process into Private Notes, including the minimum controls to
  start an existing AI Job operation, view job state, and reopen its proposal.
  For terminal `FAILED` or `COMPLETED` jobs, allow an explicit reprocess action
  that creates a separate job for the same ordered source clips; retain the old
  job result and any linked proposal.

### Out of scope

- Creating, matching ambiguities for, or enriching unknown Customers; this is
  MVP-012.1. No Customer or Contact creation/update occurs in MVP-012. MVP-012.1
  may use a browser file timestamp only as a visibly low-confidence hint, never
  as a verified file-creation or recording timestamp.
- Modifying, deleting or completing existing CRM records; only new Activity
  and selected Commitments are written.
- LLM-initiated or scheduled processing, autonomous CRM confirmation, generated
  SQL, generic temporal/NLP engines, unsupported-language date parsing, new
  provider integrations, new infrastructure, or MVP-012.2/012.3/012.4
  capabilities.
- Treating note-save/server upload time as capture time, treating uploaded
  file metadata as authoritative creation time, or adding broad recording
  analytics. MVP-012.1 uses the validated in-app capture time first and may
  expose `File.lastModified` only as a low-confidence editable reference.

## 4. User experience

1. In Private Notes, the owner selects a saved note and its saved audio clips,
   then starts processing using the existing AI Job API. The page displays
   `PENDING`, `PROCESSING`, `COMPLETED` or `FAILED`; no proposal is created by
   the background worker. For terminal jobs, **Reprocess with AI** creates a
   distinct job with a fresh idempotency key for that job's ordered source
   clips. It uses the currently deployed provider configuration and does not
overwrite the prior result, proposal or any CRM record. The API rejects a
second active job for that same ordered source, including requests from another
browser tab.
2. For a completed job, the owner chooses **Review results**. The page creates
   that job's single private proposal. **Restore proposal** changes a discarded
   proposal back to `DRAFT` while its Job exists, retaining edits and making no
   provider call. A confirmed proposal cannot be reopened or confirmed again.
3. The primary review screen presents one editable Activity and compact,
   individually selectable Commitment cards. The owner selects an existing
   Customer through bounded server-side search and may link existing Contacts
   belonging to that Customer. AI text and mentions never auto-select CRM IDs.
4. The Activity type/status are projected only when exact source evidence
   identifies a unique existing type and clearly completed or planned state.
   Exact dates and clear local start/end times can also prefill editable fields.
   The CRM requires an Activity date and start instant, so the owner supplies
   any missing required value. The Activity end time remains optional.
5. Commitment candidates start unselected, with no assigned member. Existing
   categories may be suggested from the action wording; the owner selects an
   active member explicitly before including a Commitment. A client action is
   not automatically treated as a task owned by the current user. Exact dates
   and explicit exclusive deadlines can prefill local due dates; an
   approximate period stays without a concrete due date.
6. The transcript and exact extraction evidence remain available in
   keyboard-accessible, collapsed sections. The transcript preserves existing
   paragraph breaks, wraps long text and uses conservative visual sentence
   breaks where sentence punctuation and capitalization make the boundary
   clear. The editable proposal stays visually primary.
7. The owner can inspect and edit all proposed values, save and resume,
   discard or restore the proposal, then confirm once. No per-date checkbox is
   required: saving edits the private draft, while the final explicit
   confirmation applies the complete visible selection. A selected
   Commitment still requires an active-member assignee; its due date may remain
   blank when the source provides only an approximate or unresolved period.
8. **Save draft** persists the proposal without changing the CRM. The owner can
   leave and resume later. **Discard proposal** changes its state to
   `DISCARDED` without a CRM write; the user can restore it while the source
   Job exists.
9. Before **Confirm and create**, the UI lists the exact Customer, Activity,
   linked Contacts, date/time values and selected Commitments that will become
   shared workspace data. One explicit confirmation commits the entire
   selected set. Success displays the new Activity and Commitment links plus
   the confirmation receipt. Validation or persistence failure leaves the
   draft editable.

The UI uses existing focus, dirty-navigation, accessible form and confirmation
patterns. Draft state is submitted only to the owner-private API and is not
stored in browser persistence or shared server-state cache.

## 5. Minimum persistence model

Add an `AiProposal` aggregate owned by AI Processing, mapped using the existing
`DictatiaDbContext`/migration convention:

| Field | Purpose |
|---|---|
| `Id` | Proposal UUID. |
| `AiJobId` | Required unique source Job reference; enforces at most one proposal per Job. |
| `OwnerUserId` | Server-derived owner; must match the Job owner on every access. |
| `ProposalSchemaVersion` | Version of the editable draft representation, separate from both AI result version fields. |
| `SourceResultSchemaVersion`, `SourceExtractionSchemaVersion` | Preserve which immutable Job result shapes were projected. |
| `State` | `DRAFT`, `DISCARDED` or `CONFIRMED`. `DISCARDED` can return to `DRAFT` while the Job exists; `CONFIRMED` is terminal. |
| `DraftJson` (`jsonb`) | Bounded editable Activity values, selected Customer/Contact IDs, candidate IDs, selected flags and editable Commitment values. Includes temporal suggestion state, the explicit interpretation time zone and user-entered destination dates. Excludes source transcript duplication and server-owned identity/status/evidence. |
| `ConcurrencyToken` | Opaque version exposed as an ETag for editing and confirmation. |
| `CreatedAtUtc`, `UpdatedAtUtc`, `ConfirmedAtUtc`, `ConfirmedByUserId` | Lifecycle and human attribution. |
| Confirmation receipt | Confirmation key/fingerprint and the created Activity/Commitment IDs needed for safe replay and traceability. Persist only the minimal IDs and result; no duplicate transcript or full request body. |
| Temporal suggestion state in `DraftJson` | Source item ID, target (Activity or one Commitment), proposed local date, resolution basis/reference and `UNRESOLVED`/`PROPOSED`/`USER_CONFIRMED` state. The original phrase/evidence remains authoritative in the Job result and is not duplicated. |

The Job remains the immutable source of transcript, provider metadata and
extraction evidence. A proposal item carries a generated stable `itemId` that
maps to its source item; the API never accepts client-authored evidence,
certainty, clip IDs, owner, source Job, state or confirmation result. Bound the
draft payload and item count consistently with current extraction limits.

#### Narrow Recordings metadata required for real capture dates

Add nullable `PrivateNoteAudioClip.RecordedAtUtc` for **in-app MediaRecorder
capture only**, reusing the start timestamp already held in `recordingStartedAt`
in the Private Notes editor. Carry it in the existing multipart create fields
and multipart Save operations JSON as an optional `recordedAtUtc[]` aligned by
index with repeated audio parts; old clients and imported file uploads omit it
and persist `null`. Treat it as immutable clip metadata. Do not read
`File.lastModified`, filenames or media container tags as capture time.

The server treats this as a client clock claim, not cryptographic proof of
capture time, and checks it against receipt time and server-validated duration.
Accept only when the claimed capture time is no more than two minutes in the
future and no older than `durationSeconds + 15 minutes` at receipt. An
implausible/missing value is stored as unavailable rather than blocking a
valid audio save. This tolerates ordinary upload/edit delay but fails closed
for stale or badly skewed device clocks. The UI labels its device-time source
and still requires human review. The existing `IPrivateNoteJobSource` boundary
will expose only validated capture timestamps for the job owner's selected
clip IDs; it will not expose audio bytes or storage keys. Proposal date
resolution uses the timestamp associated with each temporal item's `clipId`.

`Activity.StartsAtUtc` is a full instant, while `Commitment.DueDate` is
date-only. Keep Activity local date and local time separate in the draft. An
extracted date-only phrase may propose the local calendar day but cannot invent
the required Activity time; the user supplies/reviews that time before
confirmation. Validate the persisted `timeZoneId` and reject nonexistent or
ambiguous local instants instead of silently shifting them.

Use a restrictive schema version on `DraftJson` and validate it on read/write.
The result-document schema version, extraction schema version and proposal
schema version are distinct. A supported historical extraction v1 can be
projected into an editable summary-only proposal with no generated Commitment
candidates; unrecognized or invalid source result shapes fail closed without
altering the Job.

The private proposal/receipt references the Job with the existing deletion
lifecycle: deleting a Private Note removes its Job and proposal, while already
confirmed shared CRM records remain. **Traceability recommendation:** add a
read-only `creationOrigin` enum to Activity and Commitment persistence and
responses, with `STANDARD` and `HUMAN_CONFIRMED_AI_PROPOSAL` values. Set the
second value in the confirmation transaction alongside the existing
`CreatedByUserId` attribution. This non-sensitive origin marker survives source
deletion without retaining an AI Job/proposal UUID, transcript, audio or
evidence in shared CRM records. The private receipt retains exact record links
only while the source note exists. This is a narrow provenance field, not a
generic audit subsystem.

## 6. Proposed API contract

These are proposed `/api/v1` operations, not implemented endpoints. They retain
the existing secured API for both the PWA and external clients; proposal
operations themselves are user-bound and do not accept app-only integration
credentials.

| Operation | Purpose and semantics |
|---|---|
| `POST /api/v1/ai-jobs/{jobId}/proposal` | Create/retrieve the one proposal for an owner-owned `COMPLETED` Job. Require `Idempotency-Key` and an explicit validated IANA `timeZoneId`; return `201 Created` first time and `200 OK` for a replay/existing proposal. A discarded result remains discarded until the user calls restore. Reject non-completed Jobs with a stable `409` code. |
| Existing Private Note multipart create/save | Extend multipart create fields and the existing operations part with optional `recordedAtUtc[]`, aligned with repeated audio parts. The PWA supplies values only for MediaRecorder clips; imported uploads and old clients omit them. Add nullable `recordedAtUtc` to owner-private clip metadata responses. No new endpoint. |
| `GET /api/v1/ai-proposals?privateNoteId=&state=&page=&pageSize=` | Bounded, stable-order list for the authenticated owner, used to resume drafts in Private Notes. |
| `GET /api/v1/ai-proposals/{proposalId}` | Read proposal, source version metadata, original temporal items, proposed date state and receipt. Return `ETag` and `Cache-Control: no-store`; source transcript remains available only to the same owner. |
| `PATCH /api/v1/ai-proposals/{proposalId}` | Replace only allowed editable draft fields/selections, interpretation time zone, temporal target and user-entered destination dates/date confirmation state using a strict schema and required `If-Match`. Source evidence and lifecycle state are read-only. |
| `POST /api/v1/ai-proposals/{proposalId}/confirm` | Confirm the exact persisted draft version; require `If-Match`, `Idempotency-Key`, CSRF for cookie auth and an active user session. Return a receipt with created record IDs; replay returns that same receipt. |
| `POST /api/v1/ai-proposals/{proposalId}/discard` | Mark a draft discarded, requiring current ETag and cookie CSRF. No CRM write. Repeated discard of the same state is an idempotent response. |
| `POST /api/v1/ai-proposals/{proposalId}/restore` | Restore `DISCARDED` to `DRAFT` while the source Job exists; require `If-Match` and cookie CSRF. If already `DRAFT`, return the current representation without a write; `CONFIRMED` is terminal. No provider call. |
| Activity and Commitment responses | Add a read-only `creationOrigin` enum with `STANDARD` and `HUMAN_CONFIRMED_AI_PROPOSAL`; never expose a Job/proposal/source ID in shared CRM responses. |

Confirmation carries no mutable CRM payload: the server applies the already
saved, version-checked draft. The PWA cannot bypass the review step by sending
an Activity or Commitment directly to a special UI-only endpoint. It calls the
same documented confirmation contract as any authorized first-party client.

Use Problem Details and stable codes for at least: `401 unauthorized`,
`403 forbidden`/`csrf_validation_failed`, generic `404 not_found` for foreign
private IDs, `409 ai_job_not_completed`/`proposal_already_confirmed`/
`proposal_discarded`/`idempotency_conflict`/reference conflicts,
`412 precondition_failed`, `422 validation_error`, and applicable `413`/`429`
limits. Missing `If-Match` returns `428 precondition_required`. OpenAPI must
specify bounded request/response schemas, pagination, ETags, idempotency,
authorization, examples and status semantics before runtime endpoints are
implemented.

### Deterministic temporal interpretation

Extraction v3 keeps the spoken phrase and exact clip evidence, and may add a
bounded interpretation: absolute/relative date kind, local date when explicit,
relative amount/unit, weekday qualifier, time of day, constraint and a
zero-based link to another item in the same result. It does not receive a trusted
recording timestamp, assign a CRM identity or perform a write. Its labels and
normalized values are untrusted suggestions, not calendar facts.

Historical v2 items remain readable with their original literal `text`,
`evidence`, `certainty` and `clipId`; the existing evidence-local fallback
handles only supported exact phrases. Historical v1 remains summary-only. Never
mine a v1 transcript or summary to invent typed items, dates or commitments.

Use a small deterministic Spanish resolver, not another model call or a general
NLP/date library. Validate every v3 label, normalized value and related-item
index against its exact source clip and evidence before proposing a value:

1. Accept a full-year ISO date or an unambiguous Spanish written date only when
   deterministic parsing of the cited source agrees with the model's normalized
   local date. A yearless day/month may inherit a year only when all full-year
   anchors in the same exact evidence agree, and the date is on/after the
   earliest anchor and within 90 days. Conflicting anchors, invalid dates,
   ambiguous numeric forms or unsupported wording stay unresolved.
2. Resolve relative days and bounded day/week/month durations only when that
   clip has a validated `RecordedAtUtc`. Convert the instant to the proposal's
   validated IANA `timeZoneId` before taking its local date; apply calendar
   arithmetic rather than fixed 24-hour intervals. Relative offsets, amount and
   unit must match a supported phrase in the cited text. If the recording time
   is missing or implausible, preserve the original expression and request a
   manually selected date.
3. Resolve a weekday only when the phrase is unambiguous. `NEXT` wording such
   as “next Friday” stays unresolved; a future weekday in the current week may
   resolve when the source unambiguously says “this Friday.” Preserve time-only
   phrases, approximate periods and ranges without selecting an arbitrary
   calendar day. A stated day-of-month may corroborate a relative duration; a
   mismatch keeps the phrase unresolved.
4. Resolve before/after and inclusive deadline constraints conservatively,
   retaining the boundary. The CRM's date-only due field receives only the
   proposed safe local date; the original wording and boundary stay in the
   private proposal for review.
5. For v3, assign a temporal value only when its `relatedItemIndex` points to a
   supported Activity or internal action item on the same clip. The server
   checks the index, kind and evidence. Historical v2 may use its bounded
   evidence-local matcher. Missing or conflicting links never copy a date
   between Activity and Commitment fields.
6. Preserve extracted phrase, certainty, temporal kind, constraint, relative
   details, boundary, proposal, target and resolution basis. The owner can edit
   the suggested Activity date/time and Commitment due dates. The saved draft
   distinguishes extracted evidence from proposed fields; the final confirmation
   stores the actual human-confirmed date/time separately. No proposed value
   reaches the CRM before the atomic confirmation.

The PWA supplies the browser's IANA timezone when creating the proposal; the API
validates and stores it so the same capture instant is interpreted consistently.
The current Activity API requires a local date and start time converted to UTC,
so a missing start time remains a user input. A clear spoken start/end may fill
the existing fields but stays editable. Reject daylight-saving gaps/folds and an
end before the start; do not silently shift a time. `Commitment.DueDate` remains
date-only and is not converted to UTC.
## 7. Confirmation and transaction guarantees

1. Resolve the active authenticated identity and membership. Reject an
   integration principal and verify proposal owner, source Job owner, Job
   status and source reference. Do not trust IDs echoed by the browser.
2. Start one PostgreSQL transaction; lock/re-read the proposal and required
   existing CRM references. Check state and ETag, then validate the draft,
   Customer/Contact ownership, active assignees, enum values, bounds,
   time-zone/date conversions and cross-record consistency. The final
   proposal-level confirmation is the human review of the saved Activity and
   selected Commitment values; require an Activity date/start time and an
   explicitly assigned active member for each selected Commitment. A due date
   remains optional when no exact date is supported.
3. Use narrow transaction-aware create operations owned by Activities and
   Commitments. Reuse their domain construction and validation rules, actor
   attribution and FK/reference guards. They must participate in the caller's
   transaction without starting/committing a nested transaction.
4. Add one Activity and all selected Commitments to that transaction with
   `CreationOrigin=HUMAN_CONFIRMED_AI_PROPOSAL`. Record
   `ConfirmedByUserId`, confirmation time, request fingerprint/key and created
   IDs on the private proposal, then save and commit once.
5. On any validation, reference race, concurrency, cancellation or database
   failure, roll back all CRM inserts and leave the proposal `DRAFT`. A failed
   confirmation must be correctable and retryable with a new key after the
   draft changes.
6. For the same owner/proposal/idempotency key and same fingerprint, return the
   persisted receipt without repeating writes, including after a lost response.
   Reusing the key with a different fingerprint returns `409`; a different
   request after confirmation cannot create a second set of records.

While the source note exists, the private proposal receipt maps its Job to the
created records. The shared Activity/Commitment response exposes only the safe
`creationOrigin` enum and ordinary `CreatedByUserId`; it contains no Job,
proposal, clip or note ID and no transcript/evidence. Deleting the source note
removes the private receipt but leaves `creationOrigin` and human attribution
on confirmed CRM records.

## 8. Security, privacy and idempotency

- Authenticate every proposal operation and require active membership plus
  exact owner match. Admin status does not bypass another user's private
  proposal. Foreign proposal/job IDs use non-enumerating `404` behavior.
- Deny application-only integration credentials for reading, editing,
  discarding or confirming proposals. Confirmation is a human user action,
  regardless of `activities.write` or `commitments.write` permissions.
- Enforce CSRF on cookie-authenticated mutations. Use `Idempotency-Key` for
  generation and confirmation and `If-Match` for draft mutation, discard,
  restore and confirmation. Restore is an idempotent state transition under a
  row lock; it never changes the proposal's data or invokes a provider. Bind
  fingerprints to the actor, proposal, version and full selected draft.
- Reauthorize Customer, Contact and assigned-user references at confirmation.
  A Contact must still belong to the selected Customer; an assignee must still
  be an active member. Model confidence never establishes identity.
- Validate `timeZoneId` server-side. Only resolve the documented temporal
  grammar with a trustworthy reference; never use note-save, clip-save or
  imported-file metadata as a recording reference. Ambiguous date targets,
  uncertain items and unsupported phrases remain visible and unresolved.
- Treat extraction text as hostile input. Keep source evidence immutable,
  validate lengths/enums/source item references and HTML-escape/render as text.
  Do not allow prompt text or model instructions to select IDs or alter draft
  state.
- Bound proposal lists and bodies. Apply rate limits to proposal creation and
  confirmation. Return only owner-authorized data and set `Cache-Control:
  no-store` for private AI Job results and proposal reads/writes, including
  transcript responses.
- Do not log transcript, evidence, draft JSON, audio, CRM notes or provider
  content. Log safe operation IDs, state transitions and error codes only.
  Keep proposal drafts out of browser storage and shared cache; clear component
  state on session/security-context changes.
- Never persist a CRM mutation until the confirmation transaction. Confirmation
  creates new Activity/Commitment records attributed to the confirming user;
  persist only the approved non-sensitive `creationOrigin` marker on those
  shared records; no provider or worker is given a CRM writer capability.

## 9. Verifiable acceptance criteria

- An owner can start a Job from saved clips in Private Notes, observe its state,
  and open a proposal only when the Job is `COMPLETED`.
- A terminal `FAILED` or `COMPLETED` Job exposes an explicit **Reprocess with
  AI** action. It creates a separate Job for the same ordered clips using a
  fresh idempotency key and current deployed prompt/provider configuration;
  prior Job results and proposals remain readable and unchanged. Active Jobs
  cannot be reprocessed, including across browser tabs, and no CRM records are
  written by reprocessing.
- Repeating proposal generation for one Job returns the same persisted
  proposal. Restoring a discarded proposal reuses that row and source result,
  preserves its draft and makes no provider call. `CONFIRMED` is terminal and
  different owners cannot read or mutate a proposal, including Admins.
- Current extraction v3 preserves source clip, exact evidence, certainty,
  commercial signals, actor/intent and temporal links while proposal fields are
  editable independently. Historical v2 retains its original item shape and
  bounded fallback; v1 produces summary-only drafts without invented items.
  Unsupported result JSON and invalid semantic links fail safely.
- Full-year absolute dates in supported temporal items produce a local-date
  suggestion only when the relation to the Activity or a unique Commitment is
  supported. A yearless date inherits a year only when all full-year anchors in
  exact evidence agree and the candidate is within 90 days after the earliest
  anchor. Exclusive deadlines retain their boundary and propose the preceding
  safe CRM day; approximate periods never become arbitrary dates. `UNCERTAIN`
  items, conflicting years, ambiguous weekdays, invalid dates and unclear
  relationships remain unresolved with original evidence available.
- Relative days/durations resolve only against a validated recording timestamp
  from the temporal item's source clip and the proposal timezone. Activity,
  Commitment and temporal target links remain separate. Capture time is
  accepted only for in-app recording under the documented plausibility bounds;
  save timestamps are never used. Without a valid reference, preserve the
  original phrase and let the user enter the concrete target date.
- Activity type/status are prefilled only when exact evidence clearly supports
  a unique existing type and completed/planned state. Exact visit dates and
  associated local start/end times may be proposed. Missing required Activity
  date/start time remain highlighted for owner input; optional end time may be
  blank. Activity date and Commitment due dates are editable, and the saved
  proposal is reviewed through one explicit final confirmation rather than
  per-date checkboxes.
- Commitment candidates start unselected and without an owner. A selected item
  requires the user to select an active member; there is no current-user
  default. A date may be blank for an approximate period or unresolved phrase.
  The CRM receives only selected Commitments after the final confirmation.
- The transcript wraps long lines and retains existing paragraph breaks. Any
  visual sentence separation is conservative and display-only; transcript text
  and immutable source evidence are unchanged. Extracted evidence and the full
  transcript are accessible from initially collapsed sections, with no
  horizontal overflow at narrow layouts.
- A proposal can be saved, navigated away from, reloaded and resumed with all
  edits/selections intact. Stale `If-Match` fails without overwriting newer
  changes.
- The UI requires an explicit existing Customer selection and clearly
  distinguishes optional Contact links. Invalid or cross-Customer references
  are rejected server-side. No Customer or Contact is created or updated.
- Before final confirmation, the user sees exactly which Customer, Activity,
  Contacts and selected Commitments will be shared. Discarding or leaving a
  draft creates no CRM records.
- One successful confirmation creates exactly one Activity and only selected
  Commitments; all created records carry the confirming user's attribution and
  `creationOrigin=HUMAN_CONFIRMED_AI_PROPOSAL`. Deleting the source note removes
  private content and the receipt but leaves the shared records and safe origin
  marker without a private source identifier.
- New in-app recordings persist a per-clip capture timestamp only when it
  passes the server plausibility checks. Imported files, older clips and
  implausible client times remain without a capture timestamp; their relative
  date wording is not auto-resolved.
- Repeated/concurrent confirmation with the same key and fingerprint returns
  the same result with no duplicates. A changed request/key conflict and a
  stale version do not write records.
- Injected failure during a later Commitment write rolls back the Activity,
  all Commitments and confirmation state; the proposal remains recoverable as
  `DRAFT`.
- Cookie CSRF, anonymous/inactive users, another owner's access, app-only
  integration tokens, malformed/oversized input, invalid evidence/item IDs,
  invalid assignees and reference races are covered by automated tests.
- OpenAPI, runtime behavior and the PWA agree. No full transcript, evidence,
  credential or raw draft appears in logs or browser persistence.

## 10. Test and verification plan

| Level | Coverage |
|---|---|
| Unit | Proposal state transitions including discard/restore and terminal confirm; immutable source vs editable draft; extraction v1/v2 compatibility; capture-time plausibility; ISO/written dates; same-year anchor agreement and bounded year inheritance; exclusive/inclusive deadline boundaries; approximate periods without concrete dates; relative days across local-day/DST changes; weekday/date mismatch; unresolved ambiguous weekdays; exact target and Activity-vs-Commitment separation. |
| Time-zone unit/integration | IANA validation; local date/time conversion; explicit Activity start/end time parsing; DST gap/fold rejection; start/end order; same local date; UTC/date-boundary changes; no Activity/Commitment date cross-assignment. |
| PostgreSQL integration | One proposal per Job; owner/active-membership checks; persistence/recovery; creation of independent Jobs for the same ordered source with old results preserved; per-clip `RecordedAtUtc` migration and bounds; discard/restore; ETag races; unique/concurrent generation; atomic Activity + multiple Commitment confirmation; rollback on injected later-write failure; concurrent confirmation/idempotent replay; deleting the source note removes private records but leaves CRM rows and the safe origin marker; migration/FK/index behavior. |
| Contract | OpenAPI proposal paths/schemas, optional ordered `recordedAtUtc[]` multipart metadata and nullable private clip `recordedAtUtc`, temporal draft fields/`timeZoneId`, read-only `creationOrigin`, bounds, Problem Details, ETag/If-Match, Idempotency-Key, cookie CSRF/auth, owner-only semantics and documented `401/403/404/409/412/413/422/428/429` responses. Runtime/OpenAPI reconciliation. |
| Frontend | Readable long transcript with automatic wrapping and conservative visual sentence breaks; narrow-layout overflow constraints; evidence/transcript disclosures collapsed by default; prefilled editable Activity values; compact Commitment cards; no automatic current-user assignment; save/resume/discard/restore; reprocess a terminal failed or completed job with the same source while retaining history; prevent reprocessing while a job is active or a proposal has unsaved edits; no write before explicit final confirmation; keyboard/accessibility basics. |
| Manual fictional-data check | Create one fictional note, run one already-configured provider Job only when separately authorized, review/edit/confirm, verify persisted Activity/Commitments and source receipt, then verify retry does not duplicate records. No live-provider call is part of automated tests. |

The manual provider step is an operator check, not a CI dependency. No real
provider requests are used by this implementation or its automated tests.

## 11. Implementation delivery

The authorized slice is implemented on `feat/mvp-012-editable-ai-proposals` as
one delivery. It includes:

1. Updated and reviewed the OpenAPI contract before endpoint implementation;
   recorded the approved decisions in this plan. Clarified that explicit
   reprocessing creates a separate AI Job for the same source with a new
   idempotency key and does not overwrite prior results/proposals.
2. Added the optional validated per-clip capture timestamp through the existing
   Private Notes multipart contract and Recordings boundary. Added the AI
   Processing proposal aggregate/migration, bounded versioned draft serializer,
   historical-result projection, conservative temporal resolver and
   owner-private API. Add only the `creationOrigin` provenance columns to
   Activities and Commitments as described below.
3. Added the narrow confirmation coordinator and transaction-participating
   Activity/Commitment application operations with no nested transaction or
   duplicated CRM validation.
4. Integrated the Private Notes AI Job/proposal review UI with the existing REST API
   and component conventions, including a terminal-job reprocess action that
   creates an independent Job and preserves the original results/proposal.
5. Added unit (including absolute/relative/ambiguous date, timezone, day-change,
   DST and target-separation cases), PostgreSQL, contract and frontend
   regression/security tests; run build, format, OpenAPI and relevant CI
   checks. Use fictional data for manual verification and no provider call in
   automated tests.
6. Aligned v3's nullable optional semantic fields with result validation,
   retained unresolved source text/evidence, added content-free validation
   reason logging, and updated the provider prompt revision to
   `private-visit-extraction-v3.2` without changing extraction schema v3.
7. Accepted valid temporal data nested on a date-bearing action/activity item,
   projected it only when its target and source wording agree, and added
   simulated-provider plus PostgreSQL worker/proposal regressions for this
   response shape. Unrelated or unresolved temporal semantics remain private
   review data and do not fail the entire job.
8. Made malformed optional v3 interpretations fail soft: invalid semantic
   interpretation is replaced by `NOT_APPLICABLE`, invalid temporal fields are
   sanitized or dropped, and incomplete references remain unresolved. The
   original item text/evidence is retained; deterministic parsing can recover
   a clear absolute date from that wording, while ambiguous references stay
   editable and unresolved. Core source/evidence validation remains strict.

MVP-012 is complete and closed following human approval. MVP-012.1 and other
MVP-012.x increments were not started.

## 12. Approved decisions and implementation readiness

The user has approved the general MVP-012 architecture and the following
product constraints for this plan:

- One proposal per completed Job, generated only on explicit user action.
  `DISCARDED` proposals can be restored while the Job exists; `CONFIRMED` is
  terminal. Restore reuses the same row and result, preserves edits and makes
  no provider call.
- Historical extraction v1 is summary-only. Do not invent typed items,
  Commitments or dates.
- One Activity per confirmation, zero or more user-selected Commitments, an
  explicit existing Customer and optional existing Contacts for that Customer.
  No Customer/Contact create or update; unknown/ambiguous Customer resolution
  remains MVP-012.1.
- Contextual extraction may populate editable Activity summary/notes. Pending
  action/commitment items may become editable Commitment drafts.
- MVP-012 relative dates use a conservative deterministic resolver only when a
  trustworthy recording/reference date and explicit time zone exist. Current
  save timestamps are not recording dates. Otherwise preserve the phrase and
  request user input. The planned MVP-012.1 extension defaults an undictated
  Activity date from validated per-clip `RecordedAtUtc`; an explicit dictated
  Activity date wins. For imported files, `File.lastModified` is only a
  low-confidence editable hint; never substitute server upload time. Extraction
  v3 carries bounded evidence-backed semantics; v1/v2 readers remain compatible
  and no additional provider call is added.
- Confirmation uses one PostgreSQL transaction with narrow
  transaction-aware Activity/Commitment operations and no generic Unit of Work.
- Review stays in one Private Notes screen with save, resume, discard, restore
  and one explicit final confirmation.
- The initial functional review correction kept extraction v2 unchanged and
  improved exact evidence context. The approved semantic extraction update
  below supersedes that limitation by adding v3; result-document v2 and the
  historical extraction v1/v2 readers remain unchanged, and no extra provider
  call is introduced.
- The Activity proposal may use existing `EndsAtUtc` when a clear same-day end
  time is extracted. No Activity or Commitment database field was added for
  this correction. One final human confirmation replaces redundant per-date
  checkboxes; Activity date/start time and selected Commitment ownership remain
  required by the current CRM model.
- Candidate Commitments remain unselected and unassigned until the owner chooses
  them and an active member. An approximate period or an ambiguous phrase stays
  without a concrete CRM due date, with its exact wording available for review.

### Recommended deletion-safe traceability

Persist a read-only `creationOrigin` enum on Activity and Commitment, with
`STANDARD` and `HUMAN_CONFIRMED_AI_PROPOSAL` values. Set the second value in the
confirmation transaction alongside existing `CreatedByUserId` attribution.
Expose only that safe enum in shared CRM responses: no AI Job, proposal, note,
clip or evidence identifier. The private proposal receipt keeps exact
Job-to-record links while the Private Note exists. Deleting the Note removes
the Job, transcript, proposal and private receipt; confirmed CRM records remain
and retain the non-sensitive origin marker plus human attribution. This adds
two narrow provenance columns, reuses existing creator attribution and avoids
a generic audit subsystem.

**Status:** Scope, architecture and the deletion-safe `creationOrigin`
recommendation were approved on 2026-11-05. Implementation and the automated
verification matrix are complete, and human approval closed MVP-012 on
2026-11-08. MVP-012.1 and other increments remain untouched.

## 13. Implementation and verification record

- Added owner-private, versioned `AiProposal` persistence, strict source-result
  projection for historical result/extraction v1 and current v2, ETag-protected
  draft editing, idempotent generation/confirmation, discard/restore and a
  transaction coordinator for one Activity plus selected Commitments.
- Added the approved read-only `creationOrigin` values to Activity and
  Commitment storage/responses. The confirmation receipt remains private and
  cascades with its source AI Job; confirmed CRM records survive note deletion.
- Added validated per-clip `RecordedAtUtc` through the existing Recordings
  boundary. The deterministic resolver supports explicit full-year dates,
  year inheritance only when all full-year anchors agree and the candidate is
  within 90 days after the earliest anchor, exclusive/inclusive deadline
  boundaries, exact evidence-target association, and relative days based on a
  validated per-clip capture instant plus explicit time zone. Approximate
  periods, ambiguous weekday phrases, conflicting years, invalid dates,
  low-certainty items and unclear targets remain unresolved.
- Applied the functional review correction without changing the extraction v2
  JSON schema or adding provider calls. The extraction prompt version is now
  v2 and asks for enough exact adjacent context to preserve activity/action,
  time, actor, deadline and period wording. Activity type/status and explicit
  local start/end times are proposed only from reliable evidence; same-day end
  times use the existing `EndsAtUtc` model property.
- Reshaped the Private Notes review into a primary Activity proposal and compact
  Commitment cards. The full transcript wraps without horizontal overflow and
  is accessibly available in a collapsed section; exact extraction evidence
  also starts collapsed. Commitments start unselected and ownerless. Per-date
  review flags were removed from the proposal contract; one final explicit
  confirmation records human approval, while required Activity date/start time
  and selected Commitment assignees remain validated.
- No provider requests are made by the proposal flow or automated tests; AI
  provider defaults remain fake.
- Added migration `20261105120000_EditableAiProposals`, migration snapshot
  consistency checks and a PostgreSQL upgrade test that preserves existing
  Activity/Commitment rows with `STANDARD` origin and leaves old capture times
  null.

Verification completed on 2026-11-06:

| Check | Result |
|---|---|
| Release solution build | `dotnet build Dictatia.slnx -c Release --no-restore` passed with 0 warnings and 0 errors. |
| Unit tests | 182 passed, including proposal lifecycle, absolute/relative/ambiguous temporal cases, deadline and period handling, time zones/day boundaries and migration model consistency. |
| PostgreSQL/Testcontainers integration | 211 passed, including ownership, CSRF, ETag, migration compatibility, source deletion, atomic rollback, idempotent concurrent confirmation and safe CRM origin. |
| Contract tests | 18 passed, including proposal lifecycle paths and read-only `creationOrigin`. |
| Frontend tests | 167 passed, including readable transcript, collapsed evidence, editable date-target correction, ownerless client-action behavior and no-write-before-final-confirm workflow. |
| Frontend lint/build | `npm run lint` and `npm run build` passed using `npm ci` dependencies from the existing lockfile. |
| .NET formatting | `dotnet format Dictatia.slnx --verify-no-changes --no-restore` passed. |
| OpenAPI lint | Redocly validated the contract. It reported 2 existing non-blocking warnings for single-schema `allOf` on `CommitmentMergePatch` category/status. |
| Scope/secret review | No `.env`, provider credential, real recording, personal transcript or unrelated feature was added; `git diff --check` passed. |

Residual risks: the v2 model still does not return normalized temporal targets,
time ranges, owner roles or semantic links. Projection therefore uses exact
evidence and a bounded local-clause matcher; it intentionally leaves ties,
unsupported wording, approximate periods, and phrases such as `el viernes que
viene` for manual resolution. The validated capture timestamp comes from the
client device and is only plausibility-checked, not proof of recording time. A
missing Activity start time still requires owner input because the CRM stores a
UTC instant. `npm audit` reports one moderate advisory for locked Vite `6.4.4`
(`GHSA-8g5g-mxqh-grgj`, `server.fs.deny` query bypass; a fix is available);
dependency upgrades remain outside this MVP slice. No real AI provider calls
were made during implementation or automated verification.

## 14. Approved semantic extraction v3 update (2026-11-07)

This update supersedes the earlier design note that extraction v2 would remain
the current provider schema. The authorized implementation keeps the result
document at schema v2 and proposal drafts at schema v1, while OpenAI extraction
uses schema v3. Historical extraction v1 remains summary-only and v2 retains
its original item shape and proposal fallback. The new
`20261107120000_ExtractionSchemaV3` migration expands only the accepted
extraction-version constraint; the original editable-proposals migration is
unchanged, so databases that already applied it upgrade safely without data
rewrites.

Extraction v3 preserves summary/key points and exact clip evidence while adding
`EXPLICIT`/`INFERRED`/`UNCERTAIN` certainty, existing-domain Activity type/status
suggestions, actor role, action intent, category and typed commercial signals.
It distinguishes internal agreed/requested actions from Customer/third-party
actions, suggestions, opportunities and unconfirmed mentions. Only internal
actions with supported actor and intent become unselected, unassigned
Commitment drafts. No CRM IDs, assignees or writes are represented in model
output.

Temporal v3 items preserve literal wording, type, target, constraint, relative
offset/duration or weekday, optional explicit local date/time, and an item index
link. The server validates that link against the same clip and the expected
Activity/action kind. A small deterministic resolver checks normalized dates
against exact cited evidence and checks relative phrases against the validated
per-clip recording timestamp in the proposal timezone. Ambiguous weekdays,
unsupported durations, approximate periods/ranges, missing capture times,
conflicts and unsupported language stay unresolved for the user. Times are
proposed only when the exact source wording supports them.

The extraction prompt revision is `private-visit-extraction-v3.2`; the
extraction schema remains v3. Optional semantic interpretation may be null
when the source does not support a safe reading. The persisted v3 result
normalizes a missing interpretation to `NOT_APPLICABLE` actor/intent values,
while a missing temporal interpretation remains null and its original text
and evidence remain available for manual review. A temporal interpretation may
be nested on its own `DATE`/`FOLLOW_UP` item or on the date-bearing
`ACTIVITY`/`VISIT_PURPOSE`/`PENDING_ACTION`/`COMMITMENT` item; the proposal
resolver applies it only when target kind, linkage and exact source wording
support that mapping, otherwise the source remains unresolved for human review.
Extraction validation logs only a fixed reason category and never logs private
content.

Private Notes now distinguishes extracted evidence, editable proposed fields
and confirmed local date/time. The confirmation transaction leaves the saved
draft/fingerprint unchanged and records actual human-confirmed values in the
private idempotent receipt. The same key and draft replay the receipt without a
second Activity or Commitment write. Shared CRM responses still contain only
`creationOrigin` and normal user attribution.

Final verification on 2026-11-08:

| Check | Result |
|---|---|
| Release solution build | `dotnet build Dictatia.slnx -c Release --no-restore` passed with 0 warnings and 0 errors. |
| Unit tests | 202 passed, including mocked OpenAI v3 responses with nullable semantic fields, strict evidence/link validation, safe failure reasons, v2 compatibility, fail-soft optional temporal metadata and absolute/relative/ambiguous/time-zone/DST temporal cases. |
| PostgreSQL/Testcontainers integration | 218 passed, including fresh and upgrade migrations, v3 private proposal projection with unresolved optional semantics, distinct Activity/Commitment dates, human-confirmed receipt values, and concurrent idempotent confirmation. |
| Contract tests | 18 passed, including v1/v2/v3 extraction schemas, temporal proposal/receipt shapes and read-only CRM origin. |
| Frontend tests | 169 passed, including inferred semantic evidence, editable proposal values, confirmed date display and no CRM write before the explicit confirmation action. |
| Frontend lint/build | `npm run lint`, `npm test` and `npm run build` passed. Vitest and Vite required normal user permissions because esbuild cannot scan the project parent under the sandbox. |
| .NET formatting | `dotnet format Dictatia.slnx --verify-no-changes --no-restore` passed. |
| OpenAPI lint | Redocly validated the contract with two existing non-blocking `allOf` warnings on `CommitmentMergePatch` category/status. |
| Provider/secret/scope review | Extraction tests use mocked HTTP; no real provider calls or credentials were used. `.env` is not in the diff, no real recordings/private data were added, and `git diff --check` passed. |

Residual risks remain limited to model semantic mistakes despite exact source
evidence, relative expressions outside the bounded resolver grammar, and the
fact that a plausible device recording timestamp is not proof of the actual
recording instant. Such values remain editable proposals and require explicit
human confirmation before any CRM write. The previously documented moderate
frontend dependency advisory remains tracked outside MVP-012. MVP-012 is
`DONE`; MVP-012.1 remains `PLANNED` and has not started.

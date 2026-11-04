# MVP-011 - First Real AI Provider

**Status:** `DONE`
**Scope:** MVP-011 only
**Owner module:** AI Processing; private audio ownership and source access remain in Recordings
**Depends on:** MVP-010 (`DONE`)
**Date:** 2026-11-04

## Objective and acceptance

Use one explicitly configured provider to transcribe owner-private note clips and extract structured commercial details. Reuse MVP-010's worker, heartbeat, fencing, idempotency, retries, ordered partial results and private job API. AI output remains untrusted private data; this increment does not confirm proposals or write CRM records.

Acceptance is that an explicitly configured deployment can complete a job from real audio; each valid clip is transcribed once and persisted in selection order; valid partial transcripts survive restart; the extraction conforms to schema version 2 while historical schema version 1 remains readable; permanent provider errors do not retry automatically; and the fake provider remains the default for development and automated tests.

## Provider and request flow

- Transcription uses OpenAI `gpt-transcribe` at `POST /v1/audio/transcriptions`, with the Spanish language hint and JSON output. The current [speech-to-text guide](https://developers.openai.com/api/docs/guides/speech-to-text) documents MP3, MP4/M4A, WAV and WebM input and a 25 MB upload limit. The current [model page](https://developers.openai.com/api/docs/models/gpt-transcribe) lists the model at $0.0045 per audio minute.
- Extraction uses OpenAI `gpt-6-luna` at `POST /v1/responses`. It supports Structured Outputs, `store:false`, no tools, and a strict schema. Current [model pricing](https://developers.openai.com/api/docs/models/gpt-6-luna) is $0.10 input and $0.50 output per million tokens.
- The `OpenAiAiJobProvider` implements the existing transcription and extraction ports. Configuration is deployment-owned through `AIProcessing:Provider`; `Fake` is the default. No API key is stored in `appsettings.json`, logged, or exposed through the API.
- Recordings rechecks note ownership and clip membership while opening each original stream through `IPrivateNoteJobSource`. AI Processing checks active membership and the current lease again, verifies the stream's actual length against stored metadata, and rechecks source availability immediately before sending. `StreamContent` sends the file without a permanent copy or full audio buffering; no database transaction spans the provider request.
- Existing Recordings limits remain 25 MiB per clip and ten minutes per clip, up to sixty minutes per note. The adapter enforces a conservative provider boundary of 25,000,000 actual bytes. A stored clip above that boundary fails with `provider_audio_limit_exceeded`; no conversion is performed. This preserves the upload contract while avoiding provider 413s.

## Result and failure handling

The outer JSONB multi-clip result remains schema version 2. Its nested extraction has its own version: new extractions are version 2; the contract retains the historical version 1 shape. Version 2 preserves `summary` and `keyPoints`, adds a recorded `promptVersion`, and adds up to 50 typed items: customer/contact mention, visit purpose, customer need, product mention, competitor mention, activity, pending action, commitment, date, or follow-up. Each item carries text, a short exact transcript quote, `EXPLICIT` or `UNCERTAIN` certainty, and its source `clipId`. The validator rejects unsupported types, unknown clips and evidence not present in that clip's transcript. These fields contain no CRM identifiers and trigger no CRM action.

Provider timeouts, HTTP 408/429, transport failures and 5xx remain recoverable under MVP-010's existing bounded policy. Authentication failures, rejected requests, unsupported input, malformed/refusal responses and invalid structured output are terminal. Error bodies are not read or logged. The code does not claim provider-side idempotency: cancellation or a lost response can still leave a billable external operation in flight even though fencing prevents stale database writes.

## Privacy, limits and operations

The provider receives the original audio for transcription and the ordered transcript with clip IDs for extraction. Prompts, audio, transcripts, response bodies and credentials are never logged. The adapter bounds response bodies to 1 MiB, extraction input to 1,000,000 UTF-8 bytes and structured output to 4,000 tokens. The existing API-hosted worker processes one job at a time per API instance; total deployment concurrency therefore depends on the number of instances.

OpenAI's current [data controls documentation](https://developers.openai.com/api/docs/guides/your-data) says API content is not used for training by default. Its endpoint table currently lists `/v1/audio/transcriptions` with no application-state retention and Zero Data Retention eligibility, subject to account approval and endpoint limitations. `/v1/responses` is called with `store:false` to avoid application-state storage; standard abuse-monitoring retention may still apply (up to 30 days by default) unless the organization has approved controls. This integration does not pin a processing region. Operators must review the current OpenAI terms, retention controls and residency eligibility before enabling real processing; Dictatia retains its own private transcripts/results until the owner deletes the note.

### Configuration

Set `AIProcessing:Provider:Name=OpenAI` and inject `AIProcessing:Provider:ApiKey` from the deployment's secret mechanism. Defaults are `gpt-transcribe`, `gpt-6-luna`, 180 seconds, 25,000,000 audio bytes and 4,000 output tokens. Matching `DICTATIA_AI_JOB_*` variables are documented in `.env.example` and wired in Compose. Without explicit provider selection, the API uses fake providers.

### Functional verification (2026-11-04)

One human-authorized real-provider smoke run was performed in an isolated Docker Compose project using a fictional Spanish recording created through the existing Private Notes interface. The saved WebM clip was 27.899 seconds and 443,774 bytes. No real customer, contact or personal data was used.

- The configured project key passed non-billable model retrieval checks for `gpt-transcribe` and `gpt-6-luna`.
- One AI job was created and completed with one automatic claim (`AutomaticAttemptsInExecution=1`, `TotalAutomaticAttempts=1`). Transcription and extraction each returned HTTP 200; there were no provider failures, retries or manual retry requests.
- The transcription provider/model were `openai` / `gpt-transcribe`. The extraction provider/model were `openai` / `gpt-6-luna`.
- The persisted result and nested extraction both report schema version 2. The extraction retained `summary` and `keyPoints` and produced eight evidence-linked, `EXPLICIT` items: customer mention, visit purpose, customer need, product mention, activity, commitment, date and follow-up.
- Recreating the API container and fetching the same job again returned `COMPLETED` with the same transcript and extraction. No Customer, Activity or Commitment was created. The isolated project was stopped without deleting its volumes; the worker is disabled.
- Provider logs recorded 540 extraction input tokens and 611 output tokens. At the documented standard rates, the estimated cost was about **$0.00245**: approximately $0.00209 for 27.899 seconds of transcription and $0.00036 for extraction. The estimate excludes taxes and any account-specific pricing adjustments.

The first isolated API startup used the Compose fallback rather than the root `.env`, while the worker was disabled; it performed no processing. After explicitly passing the root `.env`, PostgreSQL rejected the API connection because the existing isolated volume had been initialized with the earlier local database password. The job remained `PENDING` with zero attempts. The test process was aligned with that volume, without changing source or `.env`, then the API confirmed `Provider=OpenAI` and the worker was enabled for the single job. No inference occurred during either setup failure.

## Verification status

- `dotnet build Dictatia.slnx --configuration Release --no-restore`: passed, zero warnings/errors.
- Unit tests: 156 passed, including simulated HTTP requests for all four accepted audio formats, prompt-injection separation, status classification, body redaction, byte limits, timeout/cancellation, schema validation, MVP-010 result validation and the additive provider-failure-code migration.
- Contract tests: 17 passed, including static OpenAPI schema versioning and the v1/v2 extraction union.
- PostgreSQL/Testcontainers integration tests: 209 passed, including runtime OpenAPI parity, AI job source validation, retry/failure handling, private audio access, lease fencing and host-restart recovery. Test audio is deterministic synthetic data served by an in-memory storage fake. No OpenAI API calls or real recordings were used.
- `npx --yes @redocly/cli@latest lint contracts/openapi/dictatia-v1.yaml`: passed; two existing `CommitmentMergePatch` single-schema `allOf` warnings remain.
- `dotnet format --verify-no-changes Dictatia.slnx --no-restore`: passed.
- `docker compose -f deploy/compose.yaml config --quiet`: passed (exit code 0); Docker emitted warnings that it could not read the user's `~/.docker/config.json`.
- `git diff --check`: passed.

## Residual risks

- A clip between 25,000,000 and the Recordings 25 MiB upload ceiling can be stored but cannot be sent to OpenAI under the conservative limit.
- External processing sends private content to OpenAI under the operator's account configuration and applicable terms.
- Provider cancellation is best effort; fencing does not make billing or external calls transactional.
- The single Spanish clip validates the end-to-end path, not transcription accuracy across accents, languages, noise levels, long recordings or production load.
- Model entitlement, rate limits, retention eligibility, regional processing and final billed amount remain account- and deployment-specific; operators must review those settings before broader use.

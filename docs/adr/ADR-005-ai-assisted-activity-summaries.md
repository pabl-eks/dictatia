# ADR-005: Draft-Based AI-Assisted Activity Summaries

- **Status:** Accepted
- **Date:** 2026-10-18

## Context

MVP-007 stores `Notes` and `Summary` on a shared Activity. The product wants a
fast review flow for both new and existing Activities without making AI an
autonomous writer. A user may have Notes in an unsaved form, and a new Activity
does not yet have an identifier or an ETag.

Requiring a save before generation would block the new-Activity workflow and
would add an unnecessary intermediate persistence step. Generating from a
current form snapshot can preserve the desired flow if the proposal remains
ephemeral and the normal Activity save remains the only persistence boundary.

## Decision

MVP-007.1 generates a Summary proposal from the current form `Notes` value,
including unsaved Notes and new Activities.

- `Generate with AI` is explicit and never creates or updates an Activity.
- The browser sends only bounded Notes and optional Activity type context to an
  independent AI-summary endpoint; it does not send ActivityId, CustomerId,
  ContactIds, ResponsibleUserId or workspace identifiers.
- The endpoint requires an authenticated active workspace context. Cookie
  requests require CSRF; Bearer requests use the existing `activities.write`
  permission. No new AI scope or `Idempotency-Key` is introduced.
- The provider response is untrusted, bounded text held in the form as a
  proposal. It is never persisted automatically and never changes Notes,
  Status or other Activity fields.
- Accepting a proposal copies it into the editable Summary draft. The user
  must then use the normal Activity POST or PATCH. Existing Activity PATCHes
  retain their ETag/`If-Match` concurrency behavior.
- Existing Summary text requires explicit replacement confirmation. Discarding
  or cancelling the form leaves persisted data unchanged.
- AI is optional and disabled by default. The Activities application depends
  only on a narrow provider port; Infrastructure owns the configurable HTTP
  adapter and provider credentials. Slice 2 implements that adapter with
  `IHttpClientFactory` against OpenAI's Responses API, using `store=false`, no
  tools or automatic retries, a versioned prompt, bounded output and linked
  timeout/cancellation. The API key remains backend-only.
- The form may request `SHORT`, `MEDIUM` or `LONG` detail through the optional
  `length` property (default `MEDIUM`). A narrow capability read may disclose
  only whether the feature is enabled; it must not expose provider, model,
  endpoint or credential details.
- Slice 3 keeps proposals ephemeral in the existing Activity dialog. The
  preview is editable, explicit replacement confirmation protects an existing
  Summary, and the central Activity navigation guard treats an unaccepted
  proposal as discardable form state.

## Consequences

Benefits:

- New Activities can follow `Notes -> Generate -> Review -> Save`.
- There is no draft table, intermediate save, AI job or migration in this
  increment.
- Existing Activity authorization, final-save concurrency and navigation
  protections remain authoritative.
- Provider data is minimized and the same API can serve the PWA and an
  explicitly permitted technical client without exposing CRM lookups.

Costs and limitations:

- Unsaved Notes are sent to the configured provider and require administrator
  disclosure, retention and transport decisions.
- A cancelled request may still be processed or charged by the provider.
- A retry is a new generation and may produce different text; rate and cost
  limits are required because no idempotency record is persisted.
- Prompt injection and model inaccuracies cannot be eliminated by prompting;
  output validation and human review remain mandatory.
- The authoritative OpenAPI contract must be updated and runtime-reconciled
  before implementation can be released.

## Alternatives considered

### Require saved Notes before generation

Rejected for MVP-007.1 because it prevents the approved new-Activity flow and
adds an intermediate save. It may be revisited if provider privacy policy or
measured operational risk makes draft processing unacceptable.

### Persist an Activity draft or AI proposal job

Rejected for the initial increment because it adds database state, cleanup,
authorization and lifecycle complexity without a demonstrated need for
bounded synchronous Notes. A future measured latency requirement can justify a
separate approved job resource.

### Provider SDK in the domain

Rejected. Provider-specific HTTP/SDK details remain in Infrastructure behind a
small application port.

## Implementation guidelines

- Treat Notes as data, not instructions; disable tools/function calls and do
  not expose prompts, credentials or provider payloads in logs/errors.
- Validate input and output bounds server-side and return RFC 9457 Problem
  Details with safe stable codes.
- Associate each response with a local request sequence and Notes snapshot;
  ignore late responses after route, form, Notes or type changes.
- Preserve the central Activity navigation lock and dirty-form confirmation.
- Use fake providers and fictional fixtures in CI; never require paid provider
  calls for tests.
- Update the v1 OpenAPI document before implementing the endpoint and compare
  generated runtime metadata before release.

## Revisit triggers

Revisit this ADR if a provider requires asynchronous jobs, if external data
retention is unacceptable for a deployment, if integrations need a distinct AI
permission, or if users require generated-summary history or batch generation.

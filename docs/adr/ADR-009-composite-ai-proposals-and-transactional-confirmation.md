# ADR-009: Composite AI Proposals and Transactional Confirmation

- **Status:** Accepted decision; MVP-012 and MVP-012.1 implementation planned
- **Date:** 2026-10-31

## Context

One recording can describe a visit, summary, several Commitments and an
existing or new Customer. Model output is untrusted and must be corrected or
partly discarded before any shared CRM write. Proposals and edits must survive
browser closure and processing failure. Current Customer, Activity and
Commitment creation services open and commit their own transactions, so
calling those public methods sequentially would not provide atomic creation
of a confirmed proposal.

## Decision

- Persist an owner-private, versioned proposal in PostgreSQL, separate from
  confirmed CRM entities. Use the smallest validated representation that can
  store source references, transcript/evidence, item types, corrections,
  discards, resolved Customer choice, state and confirming user. A bounded
  structured JSON payload is acceptable while there is no need to query
  proposal items independently. Do not add a generic workflow or dynamic-form
  engine.
- MVP-012 handles a verified existing Customer, one visit/Activity with a
  summary and selected associated Commitments. MVP-012.1 adds ambiguity
  resolution and optional new Customer creation to the same final review.
  Verify Customer matches through existing authorized search and duplicate
  rules; never trust a model-produced identifier or invent optional values.
- Require one explicit authenticated human confirmation. Recheck active
  membership, proposal ownership, ordinary CRM write authorization, referenced
  records, domain invariants and the proposal version. App-only technical
  credentials cannot confirm. Present the transition from private proposed
  data to shared CRM data before confirmation.
- One application use case coordinates the owning modules and commits every
  selected Customer, Activity and Commitment plus confirmation state and its
  idempotent result in a single PostgreSQL transaction. Refactor only the
  necessary application operations so their existing validation and business
  rules participate in that transaction; do not call the current methods
  with independent commits in sequence, duplicate their rules or introduce a
  general transaction framework. A validation or database failure leaves the
  proposal available for correction or retry and creates no partial records.
- Keep structured CRM questions on a separate read-only path. They can share
  interpretation of text/transcripts but do not depend on MVP-012.1 Customer
  creation and never route a model response directly to a write.

## Alternatives considered

- **Create each suggested record as soon as extraction finishes:** rejected;
  it violates the human approval and shared-visibility boundary.
- **Call existing public create methods sequentially and compensate failures:**
  rejected because compensation cannot reliably undo every committed CRM
  mutation and is unnecessary within one PostgreSQL database.
- **Build a universal proposal/workflow framework:** rejected for the bounded
  MVP entity set.

## Consequences

Confirmation needs focused changes to transaction participation in owning
application services and PostgreSQL tests for rollback, concurrent confirmation,
idempotent replay, stale versions, altered references and authorization. The
OpenAPI contract must be reviewed before each endpoint implementation.
ADR-005's ephemeral Activity Summary proposal remains valid for that distinct
feature; this ADR governs the later persisted, multi-record flow.

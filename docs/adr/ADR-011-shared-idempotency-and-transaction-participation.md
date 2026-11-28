# ADR-011: Shared Idempotency and Transaction Participation

- **Status:** Accepted
- **Date:** 2026-11-27

## Context

Several modules record operations in the same PostgreSQL table. Its historical
name and result columns describe Customer creation, but other modules use the
same replay and expiry guarantees. AI proposal confirmation and demo loading
also coordinate module-owned work in one transaction. The AI worker must prevent
revoked membership or an obsolete lease from contributing a result.

## Decision

- The shared technical idempotency store owns access to
  `dictatia.CustomerCreationOperations`. Retain the physical schema, scope,
  unique index with `NULLS NOT DISTINCT`, fingerprints, replay IDs, seven-day
  expiry and bounded cleanup. Module owners interpret operation results and
  build responses. Keep commercial-group idempotency, AI confirmation receipts
  and the demo marker in their owning modules.
- Reuse the caller's scoped EF context and local PostgreSQL transaction.
  Module-owned operations may flush changes for dependent queries. The
  coordinator commits once. Internal contracts carry IDs, scalar authorization
  data and explicit results rather than foreign persistence entities.
- Identity owns active-membership validation and the `FOR SHARE` lookup.
  The active-user model used by ASP.NET Identity lives in Identity infrastructure.
  In the worker's heartbeat transaction, acquire membership before updating the
  job. Resolve the context and the membership service in the same heartbeat
  scope. For partial and final results, acquire membership, then the source
  note, then update the job. Each update still checks the lease owner, generation,
  state and database-clock expiry. Result writes also check the expected JSON.
- Retry retains its advisory lock, then source and job row order. Its existing
  membership read after the job lock takes no row lock. Source mutations retain
  source-before-job ordering where both are needed. Proposal confirmation locks
  the proposal, then its active membership and CRM references. The worker does
  not lock a proposal. Membership deactivation does not lock jobs or sources.
- A worker that locks active membership first may finish its guarded write
  before deactivation commits. A committed revocation observed at lock
  acquisition prevents renewal and result writes. Expiry is tested at the
  guarded update using PostgreSQL's clock. Do not hold these locks over
  provider requests.

## Consequences

No schema migration or public API change is required. Existing records retain
their replay semantics. Membership writes can briefly wait for an in-flight
worker write. The static module rules inspect compiled references and mapped
entity types. Raw SQL ownership and concurrency ordering still require focused
PostgreSQL verification.

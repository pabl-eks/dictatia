# Decision Register

Architectural decisions receive ADRs. Reversible product or configuration choices remain here until evidence justifies an ADR. An implementation increment may not silently resolve an open decision that its `Required by` column marks as blocking.

## Accepted decisions

| Decision | Outcome | Source |
|---|---|---|
| Collaborative model | One shared workspace per self-hosted deployment; Admin and Member roles; shared CRM records. | [ADR-001](../adr/ADR-001-single-workspace-collaborative-crm.md) |
| Workspace persistence | Singleton Instance plus memberships; no WorkspaceId on every business row. | ADR-001 |
| Member provisioning | Admin creates time-limited, single-use invite links shared out of band; no MVP SMTP requirement. | ADR-001 |
| Member permissions | Active Members view, create and update shared CRM records; hard deletion and administration are Admin-only. | ADR-001 |
| Recording phase | Basic foreground browser capture is MVP; robust pause/resume/interruption handling is V1. | Approved roadmap |
| Job durability | MVP uses PostgreSQL-persisted jobs with leases and restart recovery; advanced retry/cancellation/cleanup is V1. | Approved roadmap |
| Delivery size | The first voice-to-visit flow is a milestone split into focused increments, not one pull request. | Approved roadmap |
| OpenAPI contract rollout | Approved: expand the authoritative v1 contract incrementally, adding only operations implemented by the current approved increment while preserving global API conventions. | Approved before MVP-001; a complete contract upfront would create a large unimplemented surface and changing conventions later would create compatibility risk. |

## Open decisions

| Decision | Recommended default | Alternatives and consequences | Required by |
|---|---|---|---|
| Browser authentication | ASP.NET Core Identity primitives with secure server-managed cookies and CSRF protection. | External OIDC reduces local password handling but adds a deployment dependency. Custom authentication is rejected. | Confirm before MVP-002. |
| Personal API tokens | Personal, hashed, scoped and expiring; actor role and token scope both apply. | Workspace service credentials weaken attribution. Building an OAuth server is premature. | Confirm before MVP-004. |
| Audio limits and retention | Conservative, deployment-configurable size/duration limits, explicit notice and a documented retention default after provider/platform testing. | Large or unbounded uploads increase denial-of-service and privacy exposure; immediate deletion prevents review. | Resolve before MVP-009. |
| AI provider/model/budget | Add one adapter only after the deterministic fake-provider workflow and a privacy/cost comparison. | Local adapters reduce disclosure but add hardware and operational requirements. | Resolve before MVP-011. |
| Provider credential storage | Prefer secret mounts/environment; if UI entry is required, use write-only encryption with persisted Data Protection keys. | Plain database storage is rejected; an external vault is excessive for default Compose. | Resolve with the provider decision. |
| Geocoding and map tiles | Manual coordinates plus an approved tile provider; geocoding is opt-in and discloses address processing. | Hosted geocoding is convenient but shares addresses; self-hosting increases operations. | Resolve before optional geocoding in MVP-014. |
| Calendar UI dependency | Select one maintained, Apache-2.0-compatible component supporting required views and timezone behavior. | Bespoke implementation avoids a dependency but increases cost and accessibility risk. | Resolve before MVP-013. |
| Production hosting | Docker Compose behind an operator-managed HTTPS reverse proxy. | Cloud templates or Kubernetes remain deferred until concrete demand. | Confirm before MVP-015. |
| Product name | Complete trademark, domain and repository checks. | A later rename affects packaging and public integrations. | Resolve before public release. |

## Deferred decisions

| Decision | Current position | Revisit trigger |
|---|---|---|
| Separate Worker process | Run the persistent worker in the API process initially. | Measured latency/load, fault isolation or operational evidence in V1-002. |
| pgvector | Do not install or migrate it during MVP/V1 without semantic-retrieval requirements. | V2-001 authorization and embedding-version design is approved. |
| External calendar OAuth | Begin with ICS interoperability. | A concrete provider integration and conflict-directionality policy is approved. |
| Offline/native client | PWA remains authoritative. | User evidence justifies sync, encryption and conflict-resolution complexity. |
| Multi-tenancy or granular RBAC | Explicitly outside MVP. | One deployment must host isolated organizations or evidence requires finer permissions. |

## Review history

| Date | Change |
|---|---|
| 2026-10-10 | Accepted the single-workspace collaborative model, invitation policy, Member permissions, MVP recording boundary and minimum persistent-job model. |
| 2026-10-10 | Approved incremental OpenAPI contract rollout before MVP-001. |

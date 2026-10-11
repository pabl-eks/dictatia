# ADR-001: Single-Workspace Collaborative CRM Model

- **Status:** Accepted
- **Date:** 2026-10-10

## Context

Dictatia is intended to preserve commercial knowledge for a team, not to create isolated personal CRMs. Customers, contacts, visits and commitments must remain useful when several authenticated users collaborate, when responsibility changes, or when the original creator is unavailable.

The earlier per-user ownership model would have coupled record visibility to creation and forced a later redesign of authorization, attribution and AI retrieval. Full SaaS multi-tenancy and a granular permission engine are not MVP requirements.

## Decision

Each self-hosted deployment contains exactly one shared CRM workspace.

- The first successful bootstrap creates the singleton instance and first user atomically; that user receives the Owner/Admin role and public registration closes.
- Additional users join through Admin-created invitations and the email OTP registration flow defined by [ADR-002](ADR-002-email-otp-invitation-registration.md).
- MVP roles are Owner/Admin and Member. Active Members may view, create and update shared CRM records. Hard deletion, user administration and instance settings are Owner/Admin-only.
- Customers and contacts belong to the shared workspace, not exclusively to their creators.
- Creation, modification, responsibility, assignment, visibility and authorization are distinct concepts. Relevant records retain creator, modifier, responsible and confirming-user attribution.
- An assigned commercial representative expresses responsibility but does not automatically restrict visibility.
- The data model contains a singleton instance and memberships. Business tables do not receive a speculative WorkspaceId column.
- Server-side active-membership, role and integration-permission checks protect every applicable endpoint and ID-based lookup. Technical integration credentials are independent from personal users and never imply an administrative role.
- Collaborative edits use optimistic concurrency where lost updates matter.
- AI jobs, drafts, search and future retrieval follow the same authorization rules as their source CRM records. AI changes require an authorized human confirmation and record the confirming user.

## Consequences

Benefits:

- Shared commercial knowledge is available to the team from the MVP.
- Attribution and responsibility remain auditable without becoming access-control shortcuts.
- Invitations and two roles provide secure onboarding without a permission framework; SMTP is a configurable deployment dependency for OTP delivery.
- Future shared activities, delegation and notifications can build on memberships and attribution.

Costs and limitations:

- Concurrent editing and destructive operations require explicit policies and tests.
- A single deployment cannot host isolated customer organizations.
- Inbound integration credentials must combine explicit per-credential permissions with resource authorization; their lifecycle and Bearer/cookie authentication details are defined by the approved MVP-004 documentation and technical plan.
- A future multi-tenant product would require a new ADR and a deliberate data migration.

## Alternatives considered

### Personal CRM with per-user isolation

Rejected because it conflicts with shared commercial knowledge and would make later collaboration a fundamental authorization and data-model migration.

### Multi-tenant SaaS architecture

Rejected for the MVP because tenant provisioning, isolation, billing and operational controls add complexity without a current requirement.

### Defer collaboration

Rejected because record ownership, attribution and authorization choices made for a personal CRM would be expensive and risky to reverse.

## Implementation guidelines

- Do not use OwnerUserId as a universal isolation mechanism.
- Do not infer authorization from CreatedByUserId, UpdatedByUserId or ResponsibleUserId.
- Keep Admin-only operations explicit in application use cases and OpenAPI documentation.
- Test collaboration between different active Members as well as anonymous, inactive, role and integration-permission denials.
- Use ETag/If-Match or an equivalent version field where collaborative updates could be lost.
- Do not introduce teams, organizational hierarchies, granular RBAC, real-time collaboration or multi-tenancy without an approved requirement and architectural review.
- Preserve human confirmation for AI-proposed CRM mutations.

## Revisit triggers

Revisit this decision only if one deployment must securely host multiple isolated organizations, if real user evidence requires granular permissions, or if independent workspace deployment becomes operationally inadequate.

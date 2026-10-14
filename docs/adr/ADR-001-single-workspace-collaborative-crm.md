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
- MVP roles are Owner/Admin and Member. Active Members may view, create and update shared CRM records. Physical deletion of customers and other protected business entities, user administration and instance settings are Owner/Admin-only except for explicit resource-level decisions. The Customers module explicitly permits Admins, Members and Bearer integrations with `customers.write` to delete customer addresses, subject to its ETag, object-authorization, CSRF and protected-reference rules; approved MVP-005.2 Commercial Groups use the same active-membership and `customers.write` mutation boundary. These exceptions do not permit customer deletion or grant implicit read access.
- Customers and contacts belong to the shared workspace, not exclusively to their creators.
- Creation, modification, responsibility, assignment, visibility and authorization are distinct concepts. Relevant records retain creator, modifier, responsible and confirming-user attribution.
- An assigned commercial representative expresses responsibility but does not automatically restrict visibility.
- The data model contains a singleton instance and memberships. Business tables do not receive a speculative WorkspaceId column.
- Server-side active-membership, role and integration-permission checks protect every applicable endpoint and ID-based lookup. Technical integration credentials are independent from personal users and never imply an administrative role.
- Collaborative edits use optimistic concurrency where lost updates matter.
- AI jobs, drafts, search and future retrieval follow the same authorization rules as their source CRM records. AI changes require an authorized human confirmation and record the confirming user.

### MVP-005.1 scope clarification

The Admin-only hard-deletion rule applies to physical customer deletion and
other protected business entities. A customer address is a customer-data
management child resource, so the Customers module may authorize its physical
deletion for active Admin and Member sessions and for Bearer integrations with
the explicit `customers.write` permission. Address deletion requires the parent
customer's `If-Match` precondition, applies CSRF to cookie requests, checks
protected references and never cascades into commercial records. The exception
does not grant customer deletion and `customers.write` does not imply
`customers.read`.

### MVP-005.2 scope clarification

Commercial Groups are shared Customers-module taxonomy rather than an
authorization boundary. Active Admins and Members may create, read, update and
delete groups; Bearer `customers.read` permits reads and Bearer
`customers.write` permits group mutations and customer assignment, with no new
scope vocabulary. Cookie mutations require CSRF. Group and customer edits use
strong ETags, group creation uses a seven-day actor-isolated idempotency key,
and deleting an assigned group returns `409 commercial_group_in_use` without
auto-clearing assignments. The normalized-name and migration details are
defined by the approved MVP-005.2 planning and contract documents; runtime
implementation remains a separate increment.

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
- Record any resource-specific deletion exception explicitly in the owning module's contract and tests. The MVP-005.1 address-deletion and approved MVP-005.2 commercial-group exceptions do not weaken the Admin-only rule for customer deletion or unrelated protected business entities.
- Test collaboration between different active Members as well as anonymous, inactive, role and integration-permission denials.
- Use ETag/If-Match or an equivalent version field where collaborative updates could be lost.
- Do not introduce teams, organizational hierarchies, granular RBAC, real-time collaboration or multi-tenancy without an approved requirement and architectural review.
- Preserve human confirmation for AI-proposed CRM mutations.

## Revisit triggers

Revisit this decision only if one deployment must securely host multiple isolated organizations, if real user evidence requires granular permissions, or if independent workspace deployment becomes operationally inadequate.

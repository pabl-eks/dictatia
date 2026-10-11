# ADR-004 — Inbound integration credentials

- **Status:** Accepted
- **Date:** 2026-10-11
- **Owners:** Dictatia maintainers
- **Scope:** MVP-004 — Inbound Integration Credentials
- **Related:** `SPECS.md`, `ARCHITECTURE.md`, `contracts/openapi/dictatia-v1.yaml`

## Context

Dictatia is a collaborative CRM with human users authenticated through
ASP.NET Core Identity cookie sessions. External applications need a stable way
to call the versioned REST API without being represented by fictitious Identity
users or depending on the lifecycle of the Admin who created the integration.

The earlier personal-token concept was rejected because it coupled technical
access to personal accounts and did not provide an explicit application
identity or independent credential lifecycle. MVP-004 is limited to inbound
requests. It does not add outbound connectors, OAuth2, webhooks, polling,
workers, queues or CRM resource permissions that belong to later increments.

## Decision

Keep integrations and their credentials inside the existing Identity module as
two independent domain entities:

- `Integration` represents one external application or application environment
  and has a terminal `ACTIVE` or `DEACTIVATED` lifecycle.
- `IntegrationCredential` belongs to an integration, has its own permissions
  and lifecycle, and may be created or revoked independently of other
  credentials for the same integration.

Technical identities are not ASP.NET Identity users. Creator and revoker
references are nullable audit metadata and are never authentication
dependencies. Deactivating an integration immediately invalidates every
credential it owns. MVP-004 has no reactivation endpoint.

## Credential format and storage

The complete secret uses the following format:

```text
dtia_<key-id>.<secret>
```

`key-id` is a public, opaque lookup identifier. The secret is generated from a
cryptographically secure random source with at least 32 random bytes and is
encoded with a URL-safe representation. The complete value is returned only
from the first successful creation response, which is marked `Cache-Control:
no-store`. It is never returned by list, self-verification, replay or
revocation operations.

The database stores no recoverable secret. It stores a 32-byte SHA-256 digest
over a purpose-separated input equivalent to:

```text
SHA256(UTF8("Dictatia.IntegrationCredential.v1\0") + secretBytes)
```

Verification parses the key identifier, loads only the matching credential,
derives the digest and compares the bytes with a constant-time comparison.
The integration credential digest is separate from invitation and recovery
OTP protection. The complete token, secret, digest and `Authorization` header
are excluded from logs, traces, problem details and audit payloads.

If an operator loses a secret, the credential is revoked and a new credential
is created. There is no recovery or secret re-display operation.

## Expiration and permissions

Every credential has an immutable expiration selected at creation between 1 and
1,825 days, defaulting to 365 days. No non-expiring credential is permitted.
Credential status is derived from `RevokedAtUtc` and `ExpiresAtUtc`; effective
authentication also requires an active parent integration.

MVP-004 defines exactly one permission: `integration.self.read`, used by
`GET /api/v1/integrations/self`. CRM permissions are introduced only by the
increments that introduce their resource endpoints. A technical credential
never grants `ADMIN`, bypasses object authorization or confirms an AI-proposed
change. Human confirmation remains an interactive operation.

## Authentication boundary

External requests use `Authorization: Bearer <credential>`. Authentication
selection gives an `Authorization` header precedence over cookies. A malformed,
unsupported, unknown, expired, revoked or deactivated Bearer credential fails
the request and must not return `NoResult` in a way that permits a valid cookie
to authenticate the same request.

Administrative integration operations require an active `ADMIN` membership in
the interactive cookie scheme and CSRF protection for state changes. Bearer
credentials cannot create, list, revoke or deactivate integrations or call any
other interactive-only operation. `GET /api/v1/integrations/self` accepts only
the Bearer scheme and requires `integration.self.read`.

## Administrative contract

The v1 contract defines these operations:

- `POST /api/v1/admin/integrations` creates an integration and its first
  credential atomically.
- `GET /api/v1/admin/integrations` lists bounded integration metadata.
- `GET /api/v1/admin/integrations/{integrationId}/credentials` lists bounded
  credential metadata without secrets.
- `POST /api/v1/admin/integrations/{integrationId}/credentials` creates an
  additional credential.
- `POST /api/v1/admin/integrations/{integrationId}/credentials/{credentialId}/revoke`
  revokes a credential.
- `POST /api/v1/admin/integrations/{integrationId}/deactivate` deactivates
  an integration permanently for this MVP.
- `GET /api/v1/integrations/self` verifies the technical identity.

There is no rotation endpoint, expiry-update endpoint or reactivation endpoint.
Operational replacement is create a new credential, configure the external
application and revoke the previous credential, allowing intentional overlap.

## Idempotency and concurrency

Integration and credential creation require `Idempotency-Key`. The persisted
idempotency scope is the authenticated Admin, operation and target integration
when applicable. A canonical non-secret request fingerprint is retained for
the life of the resource. A matching key and fingerprint returns the existing
safe metadata with `secret: null`; reusing a key with a different fingerprint
returns `409 Conflict`.

Database uniqueness constraints and a transaction make concurrent requests with
the same scope and key single-winner. A losing request rereads the committed
metadata and never receives a second secret. No generic idempotency subsystem
or rotation-specific idempotency state is introduced.

Revocation and deactivation use the existing optimistic concurrency token for
real stale-state conflicts. Repeating an already revoked credential or an
already deactivated integration returns the current safe representation with a
successful status and performs no additional mutation. `409 Conflict` is
reserved for duplicate identifiers, idempotency fingerprint mismatches and
genuine concurrent mutation conflicts.

## Rate limiting and auditability

Technical use is initially limited to 60 requests per credential per minute
and 120 requests per source IP per minute. Unknown or malformed credentials
consume only the bounded IP bucket so attackers cannot create unbounded cache
keys from random credential identifiers.

Administrative management uses separate operation buckets of five operations
per Admin and twenty operations per source IP in each fifteen-minute window.
The existing in-process limiter is reused; distributed coordination is
deferred until the deployment topology requires it.

Safe logs and future audit records may include integration ID, credential ID or
public key ID, authentication kind, permission result, operation and
correlation ID. They must not include secrets, hashes, complete authorization
headers or sensitive request bodies.

## Consequences

### Positive

- Technical access is independent from human account lifecycle.
- Multiple credentials allow least-privilege access and operational overlap
  during replacement.
- One-time secret exposure and hash-only persistence limit recovery impact.
- The design stays within Identity and the existing modular monolith without a
  generic authorization framework.

### Accepted costs and limitations

- Losing a secret requires revocation and creation of a replacement.
- `IMemoryCache`-based rate limits are process-local and are not coordinated
  across replicas.
- MVP-004 does not persist `LastUsedAtUtc` or delivery/usage history.
- Idempotency metadata is retained only while the owning resource and metadata
  remain available; it is not an indefinite cross-resource guarantee.
- Deactivation is terminal until a later decision explicitly adds a safe
  reactivation workflow.

## Alternatives rejected

- **Personal API tokens:** rejected because they make technical access depend on
  a human user and cannot express an application identity cleanly.
- **Fictitious ASP.NET Identity users:** rejected because they pollute user and
  membership semantics and make deactivation/account recovery ambiguous.
- **OAuth2 Client Credentials or a custom authorization server:** deferred;
  the inbound API-key boundary is sufficient for the current self-hosted MVP.
- **Generic policy or scope framework:** rejected until multiple concrete
  resource permissions exist. The initial allowlist is intentionally explicit.
- **Rotation endpoint or rotation lineage:** rejected; create/configure/revoke
  provides safe overlap without additional lifecycle state.
- **Distributed rate-limit store, outbox or queue:** deferred because the
  current single-process deployment does not require the operational burden.


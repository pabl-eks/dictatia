# ADR-002: Administrative Invitations with Email OTP Registration

- **Status:** Accepted
- **Date:** 2026-10-10
- **Supersedes:** The out-of-band invitation-link mechanism described in earlier planning material and the corresponding member-provisioning wording in ADR-001.

## Context

Dictatia needs to add members to one shared self-hosted workspace without exposing invitation bearer tokens in URLs or requiring administrators to copy secrets between systems. Email delivery must remain deployer-controlled and must not depend on infrastructure operated by dictatia.com.

The invitation itself and the short-lived verification challenge have different lifecycles. An invitation represents administrative authorization to register an email address. An OTP proves possession of that address during the registration transaction.

## Decision

- An active Admin creates an invitation for a normalized email address. The invitation has a deployment-configurable lifetime, defaults to 30 days and accepts values from 1 to 365 days.
- A user visits the normal Dictatia URL and requests an OTP by submitting the email address. No personalized invitation link or secret token is used.
- OTPs are six numeric digits, expire after 15 minutes by default, allow at most five failed verification attempts and have a minimum request interval of 60 seconds per normalized email.
- A new OTP request supersedes the previous challenge for the invitation. Only one challenge can be active at a time.
- OTP digests are computed with HMAC using a protected per-instance secret. The clear OTP is sent only through the configured `IEmailSender` implementation and is never persisted or logged.
- SMTP delivery uses a minimal `IEmailSender` port and a MailKit adapter. SMTP configuration is supplied through deployment configuration or secret mounts; provider credentials never appear in the repository, API responses or routine logs.
- Public OTP-request responses are generic and do not reveal whether an email is invited, expired, revoked, consumed or already registered. IP and normalized-email rate limits apply in addition to the 60-second interval.
- SMTP failures are fail-closed for the affected challenge, recorded only through bounded delivery markers, safe timestamps and a safe failure code, and recoverable by a later OTP request after the applicable limits. MVP does not add an outbox, periodic retry process or delivery-receipt state.
- Invitation state is retained for audit and concurrency decisions without a persisted status enum. `ExpiresAtUtc`, `RevokedAtUtc`, `ConsumedAtUtc` and a transactional `ClosedAtUtc` marker derive the public state; no periodic expiration job is required. A create/revoke/consume command closes expired rows while holding the normalized-email concurrency lock.
- OTP state is likewise derived from `ExpiresAtUtc`, `SupersededAtUtc`, `ConsumedAtUtc`, `FailedAttemptCount`, `SentAtUtc` and `DeliveryFailedAtUtc`. Only bounded timestamps, counters and safe failure codes are persisted.
- OTP verification, user creation, active `MEMBER` membership creation and invitation consumption execute in one PostgreSQL transaction. Concurrent submissions can create at most one account and membership.
- Administrative endpoints remain Admin-only and protected by active-membership authorization and CSRF for browser state changes. Both membership deactivation and reactivation rotate the Identity security stamp and invalidate older tickets; active membership is still revalidated on every protected request. No advanced session-management UI is introduced.

## Alternatives considered

### Secret invitation links

Rejected because bearer secrets in URLs can leak through browser history, referrers, logs and automated security scanners.

### Plain database hashes without a protected key

Rejected because a six-digit code has a small search space and would be vulnerable to offline guessing after database disclosure.

### Background outbox and automatic SMTP retries

Deferred because they add operational infrastructure and duplicate-send semantics before MVP evidence requires them. A subsequent OTP request is the recovery mechanism.

### External identity or email service

Rejected for MVP self-hosting. The deployment controls SMTP credentials and provider choice.

## Consequences

Benefits:

- No invitation token is placed in a URL.
- The public registration flow can use one stable URL and generic responses.
- Invitation and OTP lifecycles are independently auditable.
- PostgreSQL transactions and unique constraints protect against duplicate registration.

Costs and limitations:

- SMTP configuration is required for a member to receive an OTP.
- SMTP acceptance does not prove delivery, bounce status or email opening.
- A process failure between persistence and SMTP status update can leave a challenge unusable; requesting a new OTP recovers safely.
- Users must request a new OTP after the minimum interval or after an SMTP failure.

## Revisit triggers

Revisit this decision if delivery reliability requires an outbox, if users need provider synchronization or delivery receipts, if invitation configuration must be changed through a general settings UI, or if evidence requires stronger session revocation semantics.

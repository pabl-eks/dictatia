# ADR-003: Password Lifecycle and OTP Account Recovery

- **Status:** Accepted
- **Date:** 2026-10-10
- **Scope:** MVP-003.1

## Context

Dictatia's completed identity increments provide first-user bootstrap, cookie sessions, administrative invitations and email OTP registration. Users still need a secure way to recover a forgotten password and to change a password from an authenticated session.

The recovery flow must remain compatible with the single-workspace model, the existing MailKit `IEmailSender`, the no-secrets-in-URLs rule and the current self-hosted deployment. It must not weaken invitation registration or add a new worker, outbox, identity provider or advanced session-management subsystem.

## Decision

### Recovery mechanism

- Use a six-digit numeric OTP sent by SMTP through the existing `IEmailSender`.
- The user stays on the normal application URL and enters the code in a recovery form.
- No personalized recovery link or secret token is placed in a URL, referrer, log or API response.
- The OTP is valid for 15 minutes by default, permits five failed attempts and requires a 60-second minimum interval between requests for a normalized email.

### Persistence and cryptography

- Identity owns a separate `PasswordRecoveryChallenge` entity. It is not a second use of the invitation-specific `OtpChallenge` row.
- The challenge stores only a purpose-bound HMAC digest, UTC lifecycle timestamps, bounded attempt and delivery metadata, a concurrency token and the data required to enforce one-time confirmation.
- The existing Data Protection-protected per-instance HMAC key is reused. The crypto component is generalized only enough to include the challenge purpose and subject in the digest input.
- Existing pending invitation OTPs must remain verifiable. Invitation and recovery purposes must not cross-verify.
- Challenge state is derived from timestamps, counters, delivery markers, supersession and consumption; no periodic expiration worker is required.

### Request and anti-enumeration behavior

- `POST /api/v1/auth/password-recovery/request` is anonymous but CSRF-protected.
- For every syntactically valid email request within the applicable interval and quotas, the API returns `202 Accepted`, `Cache-Control: no-store` and the exact generic message, regardless of whether the account is active, inactive or unknown.
- Account lookup and SMTP delivery occur after the public response semantics are fixed. Unknown, inactive and uninitialized cases do not create a usable challenge.
- IP and normalized-email quotas are evaluated before account-state-dependent response handling. If a quota or minimum interval is exhausted, every email state receives `429 Too Many Requests`, code `rate_limited` and a bounded `Retry-After` header.
- Invalid request syntax remains `422` because it does not disclose account state. No response body, header or log may identify whether an account exists.

### Confirmation and password change

- `POST /api/v1/auth/password-recovery/confirm` is anonymous but CSRF-protected.
- Confirmation does not require `Idempotency-Key`.
- A normalized-email/advisory lock, PostgreSQL row lock, one-active-challenge constraint and consumed timestamp provide single-use behavior.
- Failed attempts are incremented and committed atomically even when the confirmation is rejected.
- A successful confirmation updates the password, rotates the security stamp and consumes the challenge in one PostgreSQL transaction.
- Repeated or concurrent confirmation returns the same generic failure and never modifies the password a second time.
- `POST /api/v1/auth/password/change` is cookie-authenticated and CSRF-protected. It requires the current password and a new password satisfying the existing Identity policy.
- Successful recovery or change does not automatically sign the user in. The browser returns to login.

### Centralized session validation

- Every authenticated cookie request must pass centralized security-stamp and active-membership validation.
- Endpoint-local checks are not sufficient as the security boundary.
- Password reset, password change, membership deactivation and membership reactivation invalidate older tickets.
- No advanced per-session revocation UI or revocation store is introduced.

### SMTP and notifications

- SMTP errors fail closed for the affected challenge and retain only bounded safe failure metadata.
- A later eligible request can supersede the failed challenge after the configured interval and limits.
- No outbox, periodic retry worker or post-change security notification is included in MVP-003.1.

## Alternatives considered

### ASP.NET Core Identity stateless token providers

Rejected for this increment. They reduce schema work but do not provide the explicit attempt accounting, delivery markers, audit lifecycle and concurrent single-use behavior required here. They also encourage a long bearer token transport that is less suitable for the approved no-secret-in-URL flow.

### Reusing `OtpChallenge`

Rejected because the existing entity has a required invitation relationship and invitation-specific uniqueness and lifecycle invariants. Making those fields optional would create invalid combinations and increase regression risk. A separate recovery entity keeps ownership and constraints explicit while sharing only the crypto and email boundaries.

### Recovery links with bearer secrets

Rejected because URL, referrer, browser-history and logging exposure conflicts with `SPECS.md` and ADR-002.

### Automatic login after reset

Rejected because it extends the impact of a compromised recovery flow and makes session invalidation less explicit.

### Reliable delivery notification infrastructure

Deferred. An outbox or worker would add deployment and duplicate-send complexity without being required for the MVP recovery workflow.

## Consequences

Benefits:

- The flow reuses the proven OTP, HMAC and SMTP controls from MVP-003.
- Invitation registration remains unchanged and pending invitation OTPs remain compatible.
- Database transactions and PostgreSQL locks make failed-attempt accounting and successful confirmation deterministic.
- Generic `202` and `429` semantics reduce account-enumeration signals.
- Centralized session validation prevents stale cookies from remaining usable after credential or membership changes.

Costs and limitations:

- Six-digit OTP security depends on online rate limits and attempt caps.
- The current in-memory rate limiter is suitable only for the single-process MVP deployment.
- A process failure between SMTP acceptance and delivery-marker persistence may leave a challenge unusable; a later request recovers safely.
- Reset and change flows require the user to authenticate again after success.

## Revisit triggers

Revisit this decision if deployments require multiple API replicas, reliable delivery receipts, an outbox, stronger recovery factors, external identity providers or advanced per-session management.

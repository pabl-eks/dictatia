# Dictatia Development Backlog

## Status model

| Status | Meaning |
|---|---|
| `PLANNED` | Defined but not authorized to start. |
| `READY` | Dependencies and decisions are resolved and a human approved this as the next increment. |
| `IN_PROGRESS` | Implementation is active. |
| `IN_REVIEW` | Implementation and reported checks await human review. |
| `DONE` | Acceptance criteria were approved and the change merged. |
| `BLOCKED` | A named decision, dependency or external condition prevents progress. |

Only one next increment should normally be `READY`. Completing one increment does not authorize another.

## Planned public interfaces and model

The authoritative OpenAPI contract is expanded incrementally. **Approved
decision:** implementation increments add their runtime operations, while a
separately approved planning/contract-preparation increment may stage its
reviewed paths before runtime; staged paths are explicitly unavailable until
implementation and contract/runtime reconciliation. All entries preserve the
global API conventions, versioning, security, error, pagination, idempotency
and concurrency rules.

- Identity targets: `/api/v1/auth/bootstrap/status`, `/api/v1/auth/csrf`, `/api/v1/auth/bootstrap`, `/api/v1/auth/login`, `/api/v1/auth/logout`, `/api/v1/auth/me`, `/api/v1/admin/invitations`, `/api/v1/admin/invitations/{invitationId}/revoke`, `/api/v1/auth/invitations/otp/request`, `/api/v1/auth/invitations/accept`, `/api/v1/admin/users` and `/api/v1/admin/users/{userId}`. MVP-004 integration-management and minimal technical-identity verification operations are implemented and documented by the integrated increment; resource-specific permissions remain owned by their later increments.
- `MVP-003.1` adds the approved password lifecycle operations `/api/v1/auth/password-recovery/request`, `/api/v1/auth/password-recovery/confirm` and `/api/v1/auth/password/change`. They follow the same global API conventions and are implemented through the authoritative contract.
- CRM targets: `/api/v1/customers`, customer contacts, `/activities`, timeline queries and `/commitments`.
- Current voice capture uses `/api/v1/private-notes` and its approved nested clip/audio paths. AI jobs, private proposals/confirmation, structured queries and dashboard operations remain planned; define their final `/api/v1` paths in OpenAPI before each owning implementation increment.
- Calendar and map read models remain planned MVP interfaces; define their final paths in OpenAPI before implementation.
- Every operation documents membership, role and integration-permission requirements, bounds, status codes, RFC 9457 errors, pagination/order where relevant, idempotency and concurrency.
- Core identity data is Instance, User, Membership, Invitation, OtpChallenge, PasswordRecoveryChallenge, Integration and IntegrationCredential. Shared business records carry creator/modifier/responsible/confirming-user attribution as appropriate, but no universal OwnerUserId or WorkspaceId.
- Integration credentials represent technical applications rather than personal actors; they never bootstrap, invite, administer users, mint credentials or confirm AI changes.

## P0 and MVP

### PLAN-001 — Align governance and planning

- **Status:** DONE
- **Value:** Remove contradictory authorization guidance before application code exists.
- **Scope:** Add ADR-001 and the four planning artifacts; synchronize ARCHITECTURE, SPECS, README, AGENTS and applicable skills.
- **Excludes:** OpenAPI, scaffolding, dependencies and runtime code.
- **Security:** Define shared access, Admin boundaries, membership/role/integration-permission checks, attribution, concurrency and AI authorization.
- **Tests/review:** Apply AC-01 through AC-08 below using read-only repository checks and a manual documentation review; do not create dedicated tooling for this increment.
- **Guidance review note:** solid-pragmatism was reviewed and remains unchanged because it contains no ownership-specific rule.
- **Acceptance criteria:**
  - **AC-01 — Required artifacts:** Given the repository, when the PLAN-001 review checks the expected paths, then ADR-001 and the four planning artifacts exist at their documented locations.
  - **AC-02 — Collaborative authorization model:** Given the canonical project documents, when the authorization model is reviewed, then they consistently define one shared workspace, Owner/Admin and Member roles, shared customer/contact visibility, Admin-only administration and hard deletion subject to explicit resource-level exceptions, independent attribution, membership/role/integration-permission authorization and human confirmation for AI mutations.
  - **AC-03 — Applicable guidance synchronized:** Given agent guidance and skills, when the review checks the affected guidance, then AGENTS.md, secure-by-design, modular-clean-architecture, test-every-change and api-first-contracts use the collaborative authorization model; solid-pragmatism is reviewed and remains unchanged because it contains no ownership-specific rule.
  - **AC-04 — No obsolete normative authorization rules:** Given normative project guidance, when a terminology scan is executed, then no normative rule requires per-user ownership, owner-scoped isolation, cross-owner denial or universal OwnerUserId. Historical explanations and audit descriptions may remain only when clearly marked.
  - **AC-05 — ADR consistency:** Given ADR-001, when its structure and references are checked, then it contains Context, Decision, Consequences, Alternatives Considered, Implementation Guidelines and Revisit Triggers, and ARCHITECTURE.md and DECISIONS.md reference it.
  - **AC-06 — Scope guard:** Given the PLAN-001 change set, when changed paths are checked, then changes are limited to documentation, ADRs, planning files and explicitly synchronized guidance; no application code, OpenAPI contract, dependency, migration, test project or runtime configuration is introduced.
  - **AC-07 — Documentation quality:** Given all Markdown files touched by PLAN-001, when documentation checks run, then local links resolve, no trailing whitespace exists, required headings are present, and no credentials, recordings, personal data or .env files are introduced.
  - **AC-08 — Backlog gate:** Given formal approval of PLAN-001, when statuses and dependencies are checked, then PLAN-001 is DONE, MVP-001 is READY but not implemented, MVP-001 lists PLAN-001 DONE as a satisfied dependency, and no later increment is READY.
- **Manual review:** Verify the Admin/Member authorization matrix, shared-record attribution, AI confirmation boundary, MVP/V1 boundary and the approved incremental OpenAPI decision. This is documentation traceability, not a runtime demonstration.
- **Dependencies:** None.
- **Deliverable:** Documentation-only pull request.
- **Commit:** `docs: adopt collaborative single-workspace architecture`

### MVP-001 — Runnable walking skeleton

- **Status:** DONE
- **Value:** A contributor can start and verify the system.
- **Scope:** .NET 10 API host, module folders, React/TypeScript/Vite shell, PostgreSQL, Compose, migration mechanism, OpenAPI conventions, Problem Details, correlation IDs, safe logs, health checks, CI and test projects.
- **Excludes:** Identity and business entities.
- **Modules/contracts/data/UI:** Composition root and minimal infrastructure; initial OpenAPI file; no business tables; web readiness page.
- **Security/tests:** No anonymous business endpoints; health reveals no secrets. Test liveness, readiness with/without DB, Problem Details, contract validation and dependency direction.
- **Acceptance/demo:** Compose starts the stack and the web shell reports API readiness; CI executes real checks.
- **Dependencies:** PLAN-001 DONE.
- **Commit:** `feat: add runnable Dictatia foundation`

### MVP-002 — Atomic bootstrap and sessions

- **Status:** DONE
- **Value:** An owner securely initializes and enters the CRM.
- **Scope:** Identity module; singleton Instance, users and memberships; persisted Data Protection keys; auth bootstrap/login/logout/me API and UI.
- **Excludes:** Invitations and public registration.
- **Security/tests:** Enforce the one-way singleton initialization state in PostgreSQL, transactional single-winner bootstrap, secure non-sliding cookies, CSRF, bounded IP and normalized-identity rate limits, active-membership authorization, safe errors and persisted Data Protection keys. Test concurrency, closed bootstrap, malformed credentials, account-enumeration resistance, expiry, logout semantics, CSRF failures, inactive memberships and restart behavior.
- **Acceptance criteria:**
  - **AC-01 — Unique one-way instance state:** Given a fresh PostgreSQL database with the MVP-001 infrastructure migration, when the Identity migration runs, then exactly one `Instance` row exists under a database-enforced singleton constraint, it is uninitialized, and rerunning the migration is safe.
  - **AC-02 — Atomic first-user bootstrap:** Given an uninitialized instance, when two valid bootstrap requests execute concurrently, then exactly one returns `201 Created`, exactly one user and one `ADMIN` membership are persisted, the instance becomes initialized, and the other request returns `409 Conflict` without partial writes.
  - **AC-03 — Bootstrap closes permanently:** Given an initialized instance, when any client submits another bootstrap request, then the API returns `409 Conflict` with the documented Problem Details code, creates no records, and cannot be reopened by deleting users or memberships. No generic public registration endpoint exists.
  - **AC-04 — Credential validation and safe errors:** Given invalid email, display-name or password input, when bootstrap or login is submitted, then the API returns the documented validation or generic authentication Problem Details response, persists no invalid identity data, and logs neither passwords nor sensitive implementation details.
  - **AC-05 — Fixed-duration secure session:** Given an initialized active Admin and valid credentials, when login succeeds, then the API returns `204 No Content` and issues an HttpOnly session cookie with `SameSite=Lax`, `Secure` outside local HTTP development, a maximum eight-hour ticket lifetime, no sliding expiration and no Remember Me option. The browser cookie may be discarded earlier when the browser closes; cookie persistence never extends the ticket lifetime.
  - **AC-06 — Active-membership authorization:** Given a valid session cookie, when `GET /api/v1/auth/me` is requested, then the server revalidates the active singleton membership and returns the authenticated user and `ADMIN` role. Anonymous, expired, invalid or inactive-membership requests return `401 Unauthorized`, even when cookie claims are otherwise valid.
  - **AC-07 — Bounded login and bootstrap rate limits:** Given login or bootstrap requests, when either the remote-IP or normalized-identity quota is exhausted, then the API returns `429 Too Many Requests` with a bounded `Retry-After`, applies no permanent lockout, and uses the same generic authentication behavior for existing and non-existing identities.
  - **AC-08 — Complete CSRF flow:** Given a client requests `GET /api/v1/auth/csrf`, when it submits bootstrap, login or logout with the returned token in the documented header, then the request is accepted subject to authentication and instance state. Missing, invalid or expired tokens return the documented CSRF error, and successful responses renew the token as required.
  - **AC-09 — Logout versus ticket revocation:** Given an authenticated browser, when logout succeeds, then the current browser cookie is cleared and subsequent browser requests are anonymous. Logout is not advanced server-side session revocation; a copied ticket remains valid until expiry unless active-membership authorization or Data Protection key changes invalidate it.
  - **AC-10 — Persisted keys and migration execution:** Given the configured Data Protection key volume, when the API restarts, then an unexpired session remains verifiable. MVP automatic EF migrations execute once for the single API instance without concurrent migration races, while the migration can later be run independently for production operations.
  - **AC-11 — Same-origin browser workflow:** Given production deployment, when the user initializes and signs in through the PWA, then the frontend and API use the same origin. During development, the Vite proxy is used and the frontend consumes only the documented API operations.
- **Manual demonstration:** On a fresh fictional deployment, initialize once, verify the Admin session and `/auth/me`, repeat bootstrap from a second browser, exercise invalid and rate-limited login, obtain and use a CSRF token, logout, restart the API and verify the unexpired session remains valid.
- **Dependencies:** MVP-001 DONE; browser cookie authentication, singleton initialization, session, rate-limit, CSRF, membership-authorization, logout and migration decisions approved in `docs/planning/DECISIONS.md`.
- **Readiness note:** Definition of Ready was satisfied, implementation was authorized explicitly, and human review approved the implementation and reported checks. At that review point, MVP-003 remained `PLANNED` and was later authorized separately.
- **Commit:** `feat(identity): add secure instance bootstrap`

### MVP-003 — Administrative invitations and email OTP registration

- **Status:** DONE
- **Value:** Admins can add collaborators through a self-hosted, auditable email-verification flow without bearer tokens or secret-bearing invitation links in URLs.
- **Scope:** Admin user list, invitation creation/revocation, configurable invitation lifetime, OTP request and delivery, transactional registration, active `MEMBER` membership creation, user activation/deactivation UI/API and the minimal MailKit-backed `IEmailSender` adapter.
- **Excludes:** Secret-bearing personalized invitation URLs, invitation secrets in URLs, teams, granular roles, delivery receipts, automatic retry workers, outbox infrastructure and advanced session-management UI.
- **Configuration:** `InvitationOptions.LifetimeDays` defaults to `30` and accepts `1..365`. `EmailVerificationOptions.CodeLifetimeMinutes` defaults to `15` and accepts `1..60`. `EmailVerificationOptions.MaxAttempts` defaults to `5` and accepts `1..10`. OTP requests allow 20 per normalized email and 60 per source IP per fifteen-minute window, in addition to the 60-second per-email minimum request interval. Docker Compose maps these options from environment variables or secret-mounted deployment configuration.
- **Data/security:** Invitations and OTP challenges are separate lifecycle records. Store only a protected HMAC digest for the OTP; never log or return the clear code. Derive lifecycle state from UTC timestamps, counters and closure markers, retain audit rows, enforce one open invitation per normalized email and one active OTP per invitation, and use transactional locking for state changes. SMTP errors fail closed for the affected challenge and are recoverable through a later request without revealing invitation state.
- **Authorization/session rules:** Invitation and user administration are `ADMIN`-only and require active membership. Browser writes require CSRF protection. Protected requests revalidate membership; deactivation and reactivation rotate the Identity security stamp and invalidate older sessions.
- **Acceptance criteria:**
  - **AC-01 — Admin invitation creation:** Given an active `ADMIN`, when a valid normalized email is submitted, then exactly one pending invitation is created with an expiration based on the configured lifetime and no OTP or secret is returned.
  - **AC-02 — Duplicate and existing-user protection:** Given an existing user or a pending invitation for the normalized email, when an Admin submits it, then the API returns the documented conflict and creates no duplicate. Expired or revoked invitations do not prevent a new invitation.
  - **AC-03 — Configuration validation:** Given `InvitationOptions` or `EmailVerificationOptions`, when the application starts with a value outside its documented range, then startup fails safely without logging secret values; valid Docker Compose environment values are bound to the typed options.
  - **AC-04 — OTP generation and storage:** Given a valid pending invitation, when an eligible OTP request is processed, then a six-digit cryptographically generated code is sent through `IEmailSender`, only its protected HMAC digest is persisted, and no code appears in logs or API responses.
  - **AC-05 — OTP timing and replacement:** Given an invitation with an OTP, when the configured 15-minute lifetime elapses or a new request is accepted, then the old OTP cannot be verified; a new request is allowed only after the 60-second per-email interval and applicable rate limits.
  - **AC-06 — Attempt limit:** Given an OTP challenge, when five verification attempts fail, then the challenge cannot be used again; requesting a later OTP creates a new challenge subject to the same limits.
  - **AC-07 — SMTP failure recovery:** Given an SMTP-disabled, rejected or timed-out send, when an OTP request is processed, then the public response remains generic, the affected challenge is not verifiable, bounded failure metadata is retained without provider details, and a later eligible request can recover without a permanent lockout.
  - **AC-08 — Public anti-enumeration behavior:** Given an unknown, expired, revoked, consumed or existing-user email, when OTP is requested or registration is attempted, then the public response does not reveal which state applies; validation, CSRF and bounded rate-limit errors remain documented.
  - **AC-09 — Transactional registration:** Given a valid invitation and OTP, when the user submits the code, display name and password, then user creation, active `MEMBER` membership creation, OTP consumption and invitation consumption commit together; any failure rolls back all four changes.
  - **AC-10 — Concurrent registration:** Given two concurrent valid submissions for the same invitation and OTP, when both reach the API, then at most one creates a user and membership and the other receives the documented generic failure without partial writes.
  - **AC-11 — Administrative revocation:** Given an active `ADMIN`, when an invitation is revoked, then subsequent OTP requests and registration attempts fail generically; Members and inactive users cannot revoke invitations.
  - **AC-12 — Administrative session protection:** Given a user membership is deactivated or reactivated, when an older session is reused, then the Identity security stamp rotation and active-membership policy invalidate the older ticket and prevent access until the user authenticates again.
  - **AC-13 — Mail content and transport:** Given a successful SMTP send, then the multipart HTML/text message contains only the generic application URL, the OTP and its expiry, uses escaped content, and contains no credentials, internal errors or personalized bearer token.
  - **AC-14 — Contract compatibility:** Given the authoritative OpenAPI document, when contract tests inspect the new operations, then request schemas, CSRF requirements, authorization, idempotency, status codes and RFC 9457 errors match the documented behavior and no personalized-token operation exists.
- **Manual demonstration:** In a fictional Compose deployment, an Admin creates an invitation, the user requests an OTP from the normal URL, receives it through a configured local SMTP test server, completes registration, signs in as `MEMBER`, and cannot access Admin operations. Repeat with an expired invitation, a revoked invitation, a fifth failed OTP attempt, an SMTP failure and a concurrent submission.
- **Dependencies:** MVP-002.
- **Readiness note:** Implementation is complete, the reported automated, contract, frontend, security, Compose and real SMTP checks are passing, and human review approved the acceptance criteria and end-to-end flow. MVP-004 is now DONE; no later increment is authorized by this completed item.
- **Commit:** `feat(identity): add administrative invitations with email OTP registration`

### MVP-003.1 - Password lifecycle and account recovery

- **Status:** DONE
- **Value:** Users can recover access safely when they forget a password, while administrators retain the existing membership and session controls.
- **Scope:** Anonymous password-reset request with generic responses; six-digit OTP delivery through the existing `IEmailSender`; independent `PasswordRecoveryChallenge` persistence; one-time recovery confirmation and password replacement; authenticated change-password flow; centralized security-stamp validation; security-stamp rotation after a successful reset or password change; reset-email template in HTML and plain text.
- **Excludes:** Multi-factor authentication, trusted devices, advanced session-management UI, account enumeration, automatic login after reset, external identity providers and a new delivery worker or outbox.
- **Design boundary:** The recovery flow uses a six-digit OTP on the normal application URL. No secret is placed in a URL, referrer, log or API response. Confirmation does not require `Idempotency-Key`; PostgreSQL transactions, row/advisory locks, one active challenge constraints and consumed timestamps provide single-use behavior. For syntactically valid email requests, `202 Accepted` with the exact generic response is returned before account-state-dependent work is exposed. `429 Too Many Requests` is returned only when the same IP/email bucket or minimum interval is exhausted, and it uses the same status, code and bounded `Retry-After` semantics regardless of whether the email belongs to an active, inactive or unknown account.
- **Configuration:** `PasswordRecoveryOptions` defaults to a 15-minute code lifetime, 5 failed attempts, a 60-second request interval, request limits of 60 per IP and 20 per email, and confirmation limits of 60 per IP and 20 per email per resettable 15-minute window. Ranges are validated at startup and map to self-hosted environment variables without storing secrets in the repository.
- **Data/security:** `PasswordRecoveryChallenge` is owned by Identity and is separate from `OtpChallenge`. It stores only a purpose-bound HMAC digest, UTC lifecycle timestamps, bounded attempt/delivery metadata and concurrency/idempotency state. The shared HMAC component must preserve pending invitation OTP compatibility and cryptographic domain separation. Every authenticated request uses centralized security-stamp and active-membership validation; reset, change, deactivation and reactivation invalidate old cookies.
- **Security/tests:** Use generic request responses, CSRF protection for cookie-authenticated state changes, IP and normalized-email rate limits applied before account-state-dependent responses, bounded verification attempts, one-time consumption, constant-time challenge comparison, secret redaction, active-membership checks and centralized Identity security-stamp validation. Test enumeration resistance, exact `202`/`429` semantics, expiry, replay, concurrent confirmation, atomic failed attempts, SMTP failure recovery, old-session invalidation and password policy errors with PostgreSQL and a local SMTP test double.
- **Acceptance criteria:**
  - **AC-01 - Generic reset request and rate-limit semantics:** Given any syntactically valid email, when the request is within the applicable interval and quotas, then the API returns `202 Accepted`, `Cache-Control: no-store` and the exact generic message regardless of account existence or membership state. When an IP/email quota or minimum interval is exhausted, then the API returns `429 Too Many Requests`, `rate_limited` and a bounded `Retry-After` with the same semantics for existing, inactive and unknown emails.
  - **AC-02 - Safe challenge delivery:** Given an eligible active account and configured SMTP, when a reset is requested, then a six-digit OTP is delivered in escaped HTML/plain text with its expiry, while the challenge secret is absent from logs, API responses, URLs and referrers.
  - **AC-03 - Expiry and replacement:** Given a pending challenge, when it expires or a later eligible request supersedes it, then the previous challenge cannot be confirmed and no periodic cleanup process is required for correctness.
  - **AC-04 - Atomic single-use confirmation:** Given a valid challenge and compliant new password, when confirmation is submitted once or concurrently more than once, then exactly one transaction can change the password, consume the challenge and rotate the security stamp; repeated or concurrent confirmations return the same generic failure without another modification and without requiring `Idempotency-Key`.
  - **AC-05 - Centralized session invalidation:** Given active browser sessions, when a password reset, authenticated password change, membership deactivation or membership reactivation succeeds, then centralized cookie validation rejects old tickets on the next authenticated request and the user must authenticate again.
  - **AC-06 - Authenticated password change:** Given an active user session, when the current password or CSRF token is invalid, then the change is rejected without modifying credentials; a valid request requires the current password, changes only that user's password, rotates the security stamp and returns the browser to login.
  - **AC-07 - SMTP failure recovery:** Given SMTP is disabled, rejected or unavailable, when a reset is requested, then the public response remains the same generic `202`, no usable challenge is exposed, bounded failure metadata is retained and a later eligible request can recover without a permanent lockout.
  - **AC-08 - Invitation compatibility and crypto separation:** Given pending invitation OTP challenges and the persisted Data Protection key, when the shared crypto component is introduced, then existing invitation challenges remain verifiable, invitation and recovery purposes cannot cross-verify, and key reuse survives application restart.
  - **AC-09 - Contract and error compatibility:** Given the approved OpenAPI contract, when the recovery operations are implemented, then schemas, authorization, CSRF requirements, no-`Idempotency-Key` confirmation, status codes, RFC 9457 errors and documented rate-limit/concurrency behavior match the runtime behavior.
- **Manual demonstration:** In a fictional deployment, request recovery for existing, inactive and unknown addresses, verify identical generic `202` responses, receive an OTP through a local SMTP test server, complete the reset from the normal application page, verify old sessions are rejected, retry the consumed code, exercise rate limits and repeat with SMTP unavailable.
- **Dependencies:** MVP-003 DONE; recovery transport, persistence, lifetime/rate-limit, no-`Idempotency-Key` confirmation and centralized session-validation decisions approved; OpenAPI reviewed before endpoint implementation.
- **Readiness note:** Definition of Ready was satisfied before implementation. The implementation and reported checks were reviewed and approved by the product owner; MVP-003.1 is complete. MVP-003.2 was subsequently accepted and is `DONE`.
- **Commit:** `feat(identity): add password lifecycle and account recovery`

### MVP-003.2 - Invitation email notification

- **Status:** DONE
- **Value:** Invited recipients receive clear, non-secret instructions after an Admin creates an invitation, while the existing normal-URL OTP flow remains the authentication proof.
- **Dependencies:** MVP-003 and MVP-003.1 are DONE. Implementation and validation were accepted for this increment; no later increment is authorized by that approval.
- **Affected module:** Identity. Keep invitations, OTP challenges and the existing `IEmailSender`/MailKit adapter in the current module; do not introduce a notification framework or a new module boundary.
- **Scope:** After a valid invitation is committed, make one best-effort informational email attempt; retain the latest attempt/outcome; expose it in the existing Admin invitation representation; add an Admin-only resend operation for an open invitation; render status and resend in the Admin UI.
- **Email contract:** Use the subject `You have been invited to join Dictatia`. Plain-text and HTML bodies contain the generic invitation message and a non-secret navigation URL that opens the “Complete registration by invitation” form with the invited email pre-filled in the URL fragment, plus expiration guidance. They contain no OTP, password, invitation bearer secret, personalized token, database identifier or secret-bearing URL. The initial template is English.
- **Failure semantics:** SMTP acceptance means only that the configured server accepted the message; it does not prove mailbox delivery. SMTP disabled, unavailable, rejected or timed-out sends leave the persisted invitation usable, return `201 Created` for a successful create, and retain only a bounded safe `FAILED` outcome. Public OTP and registration responses remain generic and do not expose SMTP details. The initial SMTP timeout is 15 seconds; a `PENDING` result older than 60 seconds can be recovered manually, with an explicit duplicate-email warning.
- **Idempotency and lifecycle:** Replaying invitation creation with the same `Idempotency-Key` does not send another notification. Resend first compares the incoming key with the latest recorded resend key and returns the stored result without sending again, even when that result is `SENT`. Only a new key against an already SMTP-accepted notification returns `409 Conflict`; a new key can attempt delivery only for an open invitation whose latest notification status is `FAILED` or stale `PENDING`. Resend never creates an invitation or OTP challenge, extends expiration, consumes or revokes the invitation, or changes OTP state. Only the latest resend key/result is retained, so idempotency is not an indefinite guarantee. No exactly-once guarantee is claimed across an SMTP/process crash boundary.
- **API contract:** Preserve `POST /api/v1/admin/invitations` (`createInvitation`) with Admin authorization, CSRF and `Idempotency-Key`, and extend `InvitationSummary` with optional nullable latest invitation-email attempt metadata. Notification status is `null` when no attempt exists and otherwise derives only from the latest attempt as `PENDING`, `SENT` or `FAILED`. Add `POST /api/v1/admin/invitations/{invitationId}/resend` (`resendInvitationEmail`) with cookie authentication, active Admin membership, CSRF, required scoped `Idempotency-Key`, bounded rate limits and RFC 9457 errors. The public OTP request and invitation acceptance operations remain unchanged.
- **Persistence:** Extend `dictatia.Invitations` with nullable `InvitationEmailLastAttemptAtUtc`, `InvitationEmailSentAtUtc`, `InvitationEmailDeliveryFailedAtUtc` and bounded `InvitationEmailFailureCode`, plus the minimal bounded marker needed for the latest resend idempotency key/result. Clear or replace earlier outcome timestamps when a new attempt begins or completes so a representation cannot describe contradictory attempts. Do not add an attempt-history table, provider message IDs, bounce processing, receipts, queue, outbox, worker or periodic retry process.
- **Frontend:** The invitation navigation URL opens the invitation-registration form directly with the invited email pre-filled; the recipient must still request an OTP. After creation, state that the invitation was created and an email attempt was made. Show latest status/attempt time in the invitation list and expose `Resend invitation email` only for an eligible open invitation. When a `PENDING` attempt is older than 60 seconds, warn that its result is unknown and that resending may produce a duplicate email. Never show SMTP credentials, provider exceptions or invitation secrets.
- **Security and privacy:** Authorize creation and resend server-side as active `ADMIN`; retain CSRF and generic anti-enumeration behavior; apply separate limits of 30 creations and 30 resends per Admin and 100 creations and 100 resends per IP in each fifteen-minute window; use only configured `Email:FromAddress`; escape dynamic HTML/plain-text values; redact credentials, full message content, full addresses and sensitive provider responses from logs; preserve the rule that AI-proposed CRM changes require explicit human confirmation.
- **Acceptance criteria:**
  - **AC-01 - Automatic attempt:** A valid Admin create persists first, then makes exactly one notification attempt and returns the invitation summary.
  - **AC-02 - Safe message:** The message contains public URL and expiration guidance but no OTP, password, token, database ID or secret-bearing URL, with equivalent HTML/plain-text essentials.
  - **AC-03 - Failure isolation:** SMTP failure leaves the invitation persisted and usable, returns `201`, and records a bounded `FAILED` outcome without provider details.
  - **AC-04 - Create idempotency:** Replaying the same create key does not create another invitation or send another notification.
  - **AC-05 - Resend authorization:** Anonymous callers, Members and inactive users cannot resend; only an active Admin can do so and CSRF is required.
  - **AC-06 - Resend lifecycle:** Resend does not create an OTP, extend expiration, consume/revoke the invitation or alter OTP state; a successful send is not resent by a new operation.
  - **AC-07 - Resend idempotency and abuse limits:** A resend replay whose key matches the latest stored key returns the existing result without sending, including for `SENT`; only a new key for an already accepted notification returns `409 Conflict`; latest-key retention is explicitly bounded; separate limits of 30 per Admin and 100 per IP per 15 minutes prevent unbounded SMTP sends.
  - **AC-08 - Public compatibility:** OTP request, OTP acceptance, generic responses, anti-enumeration and CSRF behavior remain unchanged.
  - **AC-09 - Persistence and concurrency:** Delivery metadata survives restart, concurrent state updates do not overwrite a newer attempt with a stale result, stale `PENDING` recovery is available after 60 seconds with a duplicate warning, and no recoverable secret is stored.
- **Required tests:** Application/template tests; PostgreSQL migration, persistence, create/resend idempotency and concurrency tests; SMTP success/disabled/rejection/timeout tests; Admin/Member/anonymous/inactive/CSRF/rate-limit negative tests; OpenAPI contract tests; frontend status/resend tests; and regressions for OTP, registration, expiry, revocation, password recovery and cookie authentication.
- **Explicit exclusions:** Secret-bearing invitation links, sending the OTP during invitation creation, outbox/queues/workers/automatic retries, delivery receipts/bounces/provider webhooks, arbitrary sender addresses, password-recovery notification changes, OAuth and third-party email APIs.
- **Documentation impact:** `SPECS.md`, the authoritative OpenAPI contract, ADR-002 and this backlog item describe the implemented slice. Human acceptance has been recorded and this item is `DONE`.
- **Commit:** `feat(identity): add invitation email notifications`

### MVP-004 — Inbound Integration Credentials

- **Status:** DONE
- **Value:** External applications use the same versioned API as the PWA through independent, least-privilege technical identities.
- **Scope:** Register an external application as an `Integration`; create/list/revoke multiple `IntegrationCredential` records; generate secrets cryptographically; show each secret once; store only a hash; require an immutable expiration selected at creation between 1 and 1,825 days with a 365-day default; support creation idempotency; deactivate an integration to invalidate all of its credentials; authenticate through `Authorization: Bearer`; and evaluate permissions without creating ASP.NET Identity users. MVP-004 implements only `integration.self.read` through the minimal technical-identity verification endpoint.
- **Operational replacement:** There is no rotation endpoint. To replace a credential, create a new one, configure the external application and revoke the previous one. Credential expiration is immutable and lost secrets cannot be recovered.
- **Excludes:** Resource-specific CRM and AI permissions until their corresponding increments, Admin access through Bearer credentials, token minting by credentials, OAuth2 Client Credentials, outbound integrations, webhooks, polling, synchronization and workspace-wide shared secrets.
- **Endpoints:** Admin-only cookie/CSRF operations create an integration with its first credential, list integrations, list safe credential metadata, create additional credentials, revoke a credential and deactivate an integration. `GET /api/v1/integrations/self` is Bearer-only and requires `integration.self.read`. There is no rotation or reactivation endpoint.
- **Security/tests:** Only active Admins using cookie authentication and CSRF may manage integrations and credentials. Invalid Bearer credentials must never fall back to a valid cookie; technical credentials cannot access interactive-only or AI-confirmation operations. Test permission denial, expiry, integration deactivation, revocation, idempotency and concurrent creation, hash storage, one-time secret exposure, redaction and abuse limits. Repeating revocation or deactivation is successful without another mutation; `409` is reserved for real conflicts.
- **Limits:** Technical use is limited to 60 requests per credential and 120 per IP per minute. Management uses 60 operations per Admin and 200 per IP per fifteen-minute window, with separate operation scopes.
- **Acceptance/demo:** An Admin creates an integration credential, a minimal contract-defined authentication/permission check accepts the valid Bearer credential, rejects an invalid or expired credential, and never exposes the secret after the initial response.
- **Readiness note:** Implementation, independent security audit and regression hardening are complete; PostgreSQL integration, unit, contract and frontend checks pass. The accepted rollback limitation for `CredentialCreationOperation` remains an operational risk while the project has no production credentials.
- **Dependencies:** MVP-003 and the approved inbound-integration credential decision.
- **Commit:** `feat(identity): add inbound integration credentials`

### MVP-005 — Shared customers

- **Status:** DONE
- **Value:** Members collaborate on one customer directory.
- **Scope:** Contract-first customer and multi-address management, fiscal validation, activation/deactivation, textual search, filters, pagination, responsive UI, attribution, ETag concurrency, creation idempotency, minimal deletion audit and controlled physical deletion.
- **Excludes:** Groups (MVP-005.2), CSV import, contacts, activities, semantic search, edit locks, full history and soft-delete framework.
- **Security/tests:** Members create/read/update shared customers; customer deletion remains Admin-only. Admins, Members and Bearer integrations with explicit `customers.write` may delete addresses, subject to `If-Match`, object authorization, CSRF for cookies and protected-reference checks. `customers.read` remains independent from write access. Validate strict Spanish fiscal algorithms, structural rules for all other EU countries, basic non-EU validation, bounds, search/sorts, same-address filters, atomic address changes, cross-creator collaboration, stale ETag, idempotency and duplicate suggestions. EF migrations must provision `pg_trgm` and `unaccent` before dependent objects.
- **Acceptance/demo:** Member B reads and updates a customer created by Member A; a stale edit is rejected; customer and address writes are atomic; fiscal uniqueness and authorization are enforced server-side; customer deletion is impossible through Bearer; address deletion follows the approved exception; all criteria are covered by the slice test plan.
- **Detailed plan:** [MVP-005.1 — Customers and Addresses](MVP-005.1-CUSTOMERS-ADDRESSES.md). Slices 1, 2 and 3 are `DONE`; MVP-005.1 is complete. The shared-customer increment and its approved commercial-group extension are complete.
- **Completed increments:** MVP-005.2 Commercial Groups, MVP-006 Shared Contacts, MVP-007 Manual Activities, MVP-007.1 AI Activity Summaries, MVP-008 Commitments and MVP-008.1 Contextual Commitments UX are `DONE` after implementation, release validation and human approval.
- **Dependencies:** MVP-004.
- **Commit:** `feat(customers): add shared customer management`

### MVP-006 — Shared contacts

- **Status:** DONE
- **Value:** Teams maintain customer contacts together.
- **Scope:** Contact CRUD, filtering/pagination and customer-detail UI with attribution and concurrency.
- **Detailed plan:** [MVP-006 — Shared Contacts](MVP-006-SHARED-CONTACTS.md). The nine functional and contract decisions are consolidated and explicitly approved; implementation, release validation and human approval are complete, so the increment is `DONE`.
- **Excludes:** Private contacts and separate contact ownership.
- **Security/tests:** Add and test independent `contacts.read`/`contacts.write` permissions. Validate the required customer relation, name/email/phone bounds and normalization; test shared Admin/Member access, invalid references, stale updates, restrictive customer deletion and physical contact deletion by Admins, Members and `contacts.write` integrations.
- **Acceptance/demo:** Different Members create and update contacts on the same customer.
- **Dependencies:** MVP-005.
- **Commit:** `feat(contacts): add collaborative customer contacts`

### MVP-007 — Manual activities and timeline

- **Status:** DONE
- **Value:** Dictatia remains useful without AI.
- **Detailed plan:** [MVP-007 - Manual Activities and Timeline](MVP-007-MANUAL-ACTIVITIES-TIMELINE.md). Decisions D25-D34 are consolidated, including the required Title, responsible-user label resolution, strict creation locks and searchable selectors. Activity paths/schemas and the shared Activities PWA are implemented, runtime-reconciled and accepted after the final release review.
- **Scope:** A shared `Activity` entity for `VISIT`, `CALL`, `EMAIL`, `MEETING` and `MESSAGE`, required trimmed Title (maximum 200), reversible `PLANNED`/`COMPLETED`/`CANCELLED` states, required immutable customer association, optional same-customer Contacts, UTC instants, Notes/Summary/Location maxima of 20,000/2,000/500, nullable responsible assignment with active-member validation and historical display labels, attribution, ETags, idempotent creation and reusable global, Commercial Group and customer timelines. `customerId` and `commercialGroupId` are mutually exclusive; global reads use `GET /api/v1/activities` and opaque keyset cursors bound to a fixed server `asOfUtc`. The PWA derives optional duration from `startsAtUtc`/`endsAtUtc`; no duration field is added to the API or database.
- **Excludes:** Commitments, AI generation, the MVP-007.1 summary proposal, dashboard/home overview, reminders, notifications, calendar read model, maps/geocoding, external synchronization, private ownership and new background infrastructure.
- **Security/tests:** Active membership and object authorization are mandatory. Add independent `activities.read`/`activities.write` integration permissions, CSRF for cookie mutations, strong ETags, retry-safe creation, restrictive Customer/Contact references and no cross-customer associations. `activities.write` covers create/update/delete; protected-reference deletion returns `409 customer_has_activities` or `contact_has_activities`. Test shared access, invalid references, stale edits, cursor isolation, deletion conflicts and role/auth failures.
- **Frontend convention:** Customer, Address, Contact, Activity and Commercial Group creation/editing use the shared `EntityFormDialog` unless an explicit exception is documented. Creation keeps the strict navigation lock; clean edits close directly, dirty edits use the central `ConfirmationDialog`, and pending mutations block close/navigation. The shared pattern owns focus, keyboard trapping, overlay layering, body scroll lock and responsive internal scrolling.
- **Acceptance/demo:** One Member records a visit or call from the shared timeline and another Member sees and updates it with AI disabled; the global, Group and customer scopes use the same timeline behavior.
- **Dependencies:** MVP-006.
- **Implementation:** Slices 1-4 are integrated in `main` at `9e6f7e9`. PostgreSQL/Testcontainers, contract, backend, frontend, format and diff checks passed; no MVP-007.1 work was started. Persistent local PostgreSQL migration history was unavailable because no server was listening on `127.0.0.1:5432`.

### MVP-007.1 - AI-generated Activity Summaries

- **Status:** DONE (Slices 1-4 implemented, validated and human-approved)
- **Value:** Reduce manual summarization while keeping the user in control of persisted CRM content.
- **Detailed plan:** [MVP-007.1 - AI-Assisted Activity Summaries](MVP-007.1-AI-ACTIVITY-SUMMARIES.md), with the approved draft-based decision recorded in [ADR-005](../adr/ADR-005-ai-assisted-activity-summaries.md). Slices 1-3 implement the bounded non-persisted proposal endpoint, optional `length` selection, capability disclosure, provider port, default-disabled behavior, authorization, rate limiting, server-only OpenAI Responses API adapter and the explicit Activity-form preview/acceptance flow.
- **Scope:** An explicit user action proposes `Summary` from the current Notes in a new or existing Activity, including unsaved Notes; the user reviews, edits, accepts or discards the proposal and the normal Activity POST/PATCH persists any accepted value.
- **Excludes:** Automatic writes, mandatory AI, provider-specific domain coupling, background generation, AI-generated CRM records, autonomous workflow changes, summary history, RAG and billing infrastructure.
- **Security/tests:** Use active workspace authorization, CSRF for cookies, existing `activities.write` for Bearer callers, bounded/minimized input, rate limiting, safe errors, prompt-injection controls and fake-provider tests. The provider never receives unrelated CRM data and AI output never bypasses human-controlled persistence.
- **Dependencies:** MVP-007 DONE; provider deployment parameters and the v1
  OpenAPI update are implementation prerequisites, not a separate product
  increment.
- **Implementation:** Slices 1-3 are implemented and tested with simulated provider HTTP and frontend mocks. Slice 4 hardening passed the build, unit, contract, frontend, format, diff and runtime OpenAPI checks; the adapter now requires a terminal provider `status: "completed"` before accepting output. PostgreSQL/Testcontainers and the fictional-data real-provider validation were completed and confirmed during human review. MVP-007.1 is DONE.

### MVP-008 — Commitments

- **Status:** DONE - Slices 1-3 implemented, validated and accepted
- **Value:** Follow-ups become trackable shared records.
- **Detailed plan:** [MVP-008 - Commitments](MVP-008-COMMITMENTS.md). The approved baseline defines shared records, `OPEN`/`COMPLETED`/`CANCELLED` lifecycle, required responsible member, optional due date and immutable Activity/Customer references, independent Bearer scopes, ETags and seven-day idempotent creation. A post-acceptance correction adds Admin-only physical deletion in any status using CSRF and `If-Match`; Members and Bearer integrations remain denied. Every Activity has a Customer; PostgreSQL enforces Activity-linked Commitment same-Customer integrity with a composite FK and an Activity-requires-Customer CHECK. Slices 1-3 remain `DONE`.
- **Scope:** Shared Commitment create/list/get/update and Admin-only physical deletion in any status; description/category/responsible member, optional calendar due date, terminal status transitions, optional originating Activity and Customer, bounded filters/pagination, attribution, concurrency and Activity/customer UI integration.
- **Excludes:** Reminders, notifications, recurring work, calendar synchronization, private ownership and AI auto-creation.
- **Security/tests:** Enforce active membership, CSRF, independent `commitments.read`/`commitments.write`, same-workspace references, Activity/Customer consistency, strong ETags, idempotency, Admin-only deletion with `If-Match`, denial for Members/Bearer credentials and safe denial paths with PostgreSQL concurrency coverage. Commitment forms report actual dirty state, pending writes remain locked, and customer-scoped Activity searches issue one logical request sequence without stale-response contamination.
- **Acceptance/demo:** A Member creates a shared commitment, another Member reads and updates it, and the Activity flow can create or update a commitment without cross-customer references.
- **Dependencies:** MVP-007.
- **Implementation:** One functional increment with internal implementation slices for domain/API, Activity/customer integration and workspace UX/release hardening. Slices 1-3 and the final release review are complete; the increment is `DONE`.
- **Commit:** `feat(commitments): add activity commitments`

### MVP-008.1 — Contextual Commitments UX

- **Status:** DONE
- **Value:** Make shared commitments discoverable from the global workspace,
  a Customer detail and an Activity detail without weakening reference safety.
- **Detailed plan:** [MVP-008.1 - Contextual Commitments UX](MVP-008.1-CONTEXTUAL-COMMITMENTS-UX.md).
- **Scope:** Customer Commitments tab, customer-dependent global selectors,
  server-side Activity search/pagination and reuse of the existing Activity
  commitment section.
- **Excludes:** Changes to the Commitment model/lifecycle, reminders,
  notifications, automatic creation, private ownership and new infrastructure.
- **Security/tests:** Preserve active membership, independent commitment and
  activity read/write permissions, CSRF, ETags, idempotency and stale-response
  isolation. Verify same-customer references and negative authorization paths.
- **Dependencies:** MVP-008 DONE; Activities timeline contract.
- **Acceptance/demo:** A global or Customer-context user can find only valid
  Activities for the selected Customer, while Customer and Activity context
  lists remain bounded, deterministic and navigation-safe. The complete
  backend, PostgreSQL, contract, frontend and hardening checks passed and
  human approval recorded closure.

### MVP-009 — Private note capture and upload

- **Status:** DONE — Slices 1-3 implemented, validated and merged through PR
  #17.
- **Plan:** [MVP-009 — Private Note Capture and Upload](MVP-009-PRIVATE-NOTES.md).
- **Value:** Users provide private voice or text input safely without exposing
  personal notes to other workspace members.
- **Scope:** The Recordings module owns one strictly owner-private `PrivateNote`
  aggregate that may contain text, audio or both; owner-only text/detail CRUD,
  bounded owner list, foreground MediaRecorder capture, MP3/WAV/M4A/WebM-Opus
  upload, authenticated playback/download, explicit deletion and manual text
  fallback. Notes may have one optional owner-editable Customer reference; a
  Customer with notes cannot be deleted (`customer_has_private_notes`).
  Audio downloads default to the original stored format and may request a
  bounded, temporary local MP3 conversion without creating a second attachment.
- **Excludes:** AI transcription/extraction/summarization, persistent AI jobs,
  automatic Activity or Commitment creation, sharing, multiple independent
  audio clips, background mobile
  recording, advanced interruption recovery, calendar/map integration, external
  object storage, workers and event buses.
- **Security/tests:** Enforce active membership plus owner object
  authorization, independent `private-notes.read`/`private-notes.write`
  scopes and a verifiable user identity for Bearer (app-only integration
  credentials are denied), cookie CSRF, actual content/container validation,
  10-minute/25-MiB limits, opaque storage keys, safe logs, rate limits and
  bounded cleanup. Cover cross-user/workspace denial, invalid Bearer fallback,
  spoofed/corrupt/oversized media, retries, cancellation and partial failure
  with real PostgreSQL/Testcontainers where applicable.
- **Editing semantics:** The edit form marks persisted audio for deletion
  locally and sends `removeAudio: true` with the owner ETag-protected PATCH;
  omission or `false` preserves audio, and the existing immediate DELETE API
  remains available to API clients.
- **Acceptance/demo:** A fictional owner can create text-only, audio-only and
  combined notes; unsupported capture leaves manual text usable; another
  member cannot enumerate or access the note. The shared query cache never
  stores audio bytes or leaks notes across owner/session context.
- **Dependencies:** MVP-008 and MVP-008.1 are DONE. Final duration,
  size/media, retention, owner, Customer-association, multipart/idempotency and
  scope decisions are approved. Slices 1-3 runtime, migration, frontend,
  PostgreSQL, OpenAPI and real Docker/FFmpeg hardening checks are complete;
  human approval and merge are recorded at `c0d52fc` (PR #17).
- **Merged commit:** `feat(recordings): implement private notes and audio support (#17)`

### MVP-009.1 — Multiple Audio Clips

- **Status:** DONE — Slices 1-4 accepted; human review recorded 2026-11-01
- **Plan:** [MVP-009.1 - Multiple Audio Clips](MVP-009.1-MULTIPLE-AUDIO-CLIPS.md).
- **Value:** Let one private note retain a bounded set of independently
  playable visit recordings without weakening owner privacy or Save/Cancel.
- **Scope:** The approved design adds a `PrivateNoteAudioClip` child entity,
  an additive development-stage schema evolution, an atomic multipart Save
  bundle, nested clip playback/download and a multi-clip Private Notes editor.
  Slice 2 implements the API bundle and nested download; Slice 3 implements
  the multi-clip editor and its Save/Cancel lifecycle.
- **Excludes:** Transcription, AI processing, concatenation, sharing,
  reordering, clip titles, background uploads and external object storage.
- **Security/tests:** Preserve owner-derived authorization, active membership,
  independent `private-notes.read`/`private-notes.write`, CSRF, parent ETags,
  actor-scoped idempotency, actual media validation, aggregate quotas and
  private storage reconciliation.
- **Dependencies:** MVP-009 (`DONE`).
- **Acceptance:** The nine functional and architectural decisions are
  approved. Slices 1-3 provide the runtime, migration and frontend editor;
  automated hardening, Docker/FFmpeg smoke and manual browser MediaRecorder
  verification passed. Human acceptance was recorded 2026-11-01. Development
  databases may be recreated; no production backfill or historical filename
  recovery is in scope.

### MVP-010 — Persistent AI jobs with fake providers

- **Status:** DONE
- **Value:** The asynchronous workflow works without paid services.
- **Scope:** Job create/status/retry contract, PostgreSQL states and transitions, lease/heartbeat, restart recovery, in-process worker, narrow transcription/extraction ports, deterministic fake providers and versioned, recoverable output. Identify the exact owner-private note and ordered clip IDs used as source; preserve provenance without requiring clip concatenation.
- **Excludes:** Real provider, advanced backoff/cancellation/cleanup and separate worker.
- **Security/tests:** Owner-private recording jobs require an authenticated user and owner/active-membership authorization at creation and on subsequent reads/retries; the internal worker rechecks active owner and source before processing persisted work without a live user session, impersonation or delegated token. Current app-only integration credentials cannot access private recording jobs, so `ai.jobs.read`/`ai.jobs.create` must not be exposed to them without a separately approved user-bound identity. Bound concurrency, sanitize errors and fence workers whose leases have expired. Test restart/recovery, deactivated owner, safe limited retries, idempotency, late-worker completion, timeout/failure, private-source deletion, adversarial transcripts and manual fallback.
- **Acceptance/demo:** An owner can recover a versioned result after interruption and restart of a fake-provider job; a stale worker cannot overwrite its successor, a retry does not duplicate results, and no business record is written.
- **Dependencies:** MVP-009 and MVP-009.1 (`DONE`), including the implemented multi-clip source boundary. Provider/model selection is not required.
- **Commit:** `feat(ai): add persistent processing jobs`

### MVP-011 — First real AI adapter

- **Status:** DONE
- **Value:** An explicitly configured deployment processes fictional audio.
- **Scope:** Exactly one OpenAI transcription/extraction adapter, deployment-operator configuration through environment/secrets and fake providers as the default; keep fakes for CI. See [MVP-011 implementation plan and verification](MVP-011-REAL-AI-PROVIDER.md).
- **Excludes:** Multiple provider framework and live paid CI calls.
- **Security/tests:** Server-side secret injection, timeouts, bounded audio/transcript/output, provider-retention disclosure and no private content in logs. Simulated HTTP provider tests passed; one operator-authorized fictional-data smoke test completed against OpenAI and is documented in the implementation plan.
- **Acceptance/demo:** Confirmed a private job completes from fictional audio with a schema-v2 extraction and survives API recreation; transient failures remain retryable and permanent provider failures are visible without automatic retries. No CRM records were written.
- **Dependencies:** MVP-010 (`DONE`); OpenAI, model, budget and deployment-credential decisions approved.
- **Commit:** `feat(ai): add configured provider adapter`

### MVP-012 — Draft review and confirmation

- **Status:** DONE
- **Value:** AI suggestions help users without autonomous CRM writes.
- **Scope:** Persist one owner-private, versioned proposal per completed AI Job, generated on demand with editable fields, source evidence and individual item selection. Discarded proposals can be restored while the Job exists; confirmed proposals are terminal. For an existing verified Customer, confirm one Activity and selected associated Commitments in one PostgreSQL transaction through owning-module rules. Use extraction v3's evidence-backed actor, action, commercial and temporal semantics; preserve historical v2 literal projection and v1 summary-only compatibility. Resolve dates conservatively and retain ambiguous/unreferenced expressions for user review. Record the confirmer and an idempotent result. See [MVP-012 planning and proposed design](MVP-012-EDITABLE-AI-PROPOSALS.md).
- **Excludes:** Automatic confirmation or communication.
- **Security/tests:** Restrict proposals and transcripts to their authenticated owner; current app-only integration credentials cannot read or edit them or confirm AI changes. Reauthorize all CRM references, distrust model IDs, require Idempotency-Key and proposal version, and retain corrections after failures. Test restore, multiple extracted elements, date parsing/time zones/DST/ambiguity, edits/discards, prompt injection, altered IDs, concurrent/repeated confirmation, stale proposals and full rollback.
- **Acceptance/demo:** An owner recovers, edits, discards and restores a proposal, reviews extracted/proposed dates and sees exactly what will become shared, then explicitly confirms an Activity and selected Commitments for an existing Customer once. Any failure leaves the proposal recoverable and creates no partial CRM records; deleting the source note leaves confirmed CRM records with a safe origin marker and no private source ID.
- **Dependencies:** MVP-010; MVP-011 is required only for a live-provider demo.
- **Commit:** `feat(ai): add reviewed draft confirmation`

### MVP-012.1 — Recording-aware dates and Customer resolution/optional creation

- **Status:** DONE
- **Value:** Private Note proposals can resolve common relative dates from a defensible recording reference and can capture a visit for a new Customer without bypassing human review.
- **Scope:**
  - Keep date interpretation per clip and in the proposal timezone. Every new Activity proposal must contain an editable date: use an unambiguous absolute date from the audio first, then a coherent relative date, then the best available file-modification, recording, clip-upload or current system timestamp. If no source-backed date resolves or cues conflict, preserve the uncertainty and use the best lower-priority fallback; never leave the Activity date blank.
  - For uploaded files, accept browser `File.lastModified` only as a low-confidence hint. Prefer it for relative interpretation, then validated in-app `RecordedAtUtc`; use the persisted clip upload timestamp and current system time as final fallbacks. Label provenance. Do not treat file metadata as proof of recording or visit time. Activity time-of-day comes from exact audio cues and is never overwritten by the current clock.
  - Cross-check compound relative/weekday expressions such as “mañana martes” against the selected reference. For relative Commitment deadlines, use the resolved Activity date as the primary reference; interpret a `NEXT` weekday as the next matching local weekday strictly after that date. Preserve conflicting/ambiguous cues and do not invent a due date without a temporal cue. Existing manual date decisions remain authoritative.
  - Preserve deadline bounds during resolution: “antes de” is exclusive `BEFORE`; “como tarde” and “a más tardar” are inclusive `ON_OR_BEFORE`. Exact Commitment dates outrank relative interpretation.
  - Approved temporal-policy amendment (2026-11-15): preload useful contextual and approximate dates with visible provenance, EXACT/CALCULATED/APPROXIMATE labels and separate accessible HIGH/MEDIUM/LOW confidence. Use the approved first-Friday/month and calendar-window conventions; preserve competing cues and manual decisions instead of suppressing every uncertain date. No additional provider call or model change.
  - Reuse v3 `CUSTOMER_MENTION` and exact source evidence to prefill only Customer fields supported by the dictation. Reuse bounded authorized Customer search and duplicate-check logic. One exact normalized match may be preselected only if there is no saved user decision; fuzzy and ambiguous candidates require owner choice. When there are no candidates, initialize an editable private new-Customer draft automatically without a separate Create action. Preserve all Customer/Contact/date decisions through save and reopen. Contacts may be suggested only within the selected Customer; no new Contacts.
  - Extend the existing private proposal API and the single-screen Private Notes review flow. Do not create Customers, Activities or Commitments during transcription, extraction or proposal generation. On explicit final confirmation, create a selected new Customer, the Activity and selected Commitments in the same PostgreSQL transaction and persist the existing confirmation receipt/idempotency state.
  - Add a transaction-aware Customers operation that reuses Customer validation without chaining the public `CustomerService.CreateAsync` transaction. Recheck duplicates before final confirmation; permit explicit creation of a distinct Customer despite candidates. Do not add a shared create lock, global duplicate policy or name-only uniqueness constraint; accept and document the small concurrent name-only race. Keep all file timestamp provenance, AI evidence and proposal references private; shared CRM rows must not contain AI Job, proposal, note or clip identifiers.
- **Excludes:** AI-created Contacts, autonomous Customer writes, speculative legal-name/tax-data enrichment, treating file modification time as an authoritative creation time, extra provider calls, new CRM endpoints, and new infrastructure.
- **Security/tests:** Revalidate active membership, proposal owner, existing Customer/Contact selection, duplicate/fiscal constraints, CSRF, ETag and idempotency at confirmation. Test automatic draft initialization, exact/ambiguous/approximate matches, manual decisions across save/reopen, mandatory Activity-date fallback, timestamp priority, relative/weekday coherence and conflict, Commitment deadlines anchored to the Activity date, `NEXT` weekday boundaries, DST/day boundaries, imported timestamps, fiscal conflicts, accepted name-only race reporting, atomic rollback and idempotent confirmation. Use Fake providers and fictional data; no real AI calls.
- **Acceptance/demo:** A unique exact Customer match is editable and never overrides a prior user choice. With no candidates, an editable new-Customer draft appears automatically. Every new proposal has an Activity date, using an exact date when supported and otherwise the best timestamp fallback through current system date. Coherent relative Activity and Commitment dates resolve; conflicts remain reviewable while the Activity still has a fallback date. Extracted times and prior manual choices remain unchanged. The owner can save/reopen and explicitly confirm once to atomically create records.
- **Dependencies:** MVP-012 and existing Recordings, Customers, Activities and Commitments rules.
- **Plan:** [MVP-012.1 detailed plan](MVP-012.1-CUSTOMER-RESOLUTION-AND-RECORDING-AWARE-ACTIVITY-DATES.md). D1-D6 remain approved except for the Activity-date and relative-Commitment rules amended by explicit product approval on 2026-11-14 and 2026-11-15. Implementation and automated verification are complete; human closure was approved on 2026-11-15. Remaining extraction and temporal-suggestion precision limitations are accepted for closure and deferred for future authorized refinement.

### MVP-012.2 — Bounded natural-language queries

- **Status:** DONE
- **Value:** Users can ask common personal and team questions about structured CRM data by text or transcribed voice.
- **Scope:** `POST /api/v1/assistant/queries` accepts text questions and `/voice` accepts one short audio question; both return the same typed answer/clarification response with authorized CRM links. Allowlisted intents cover pending/overdue Commitments, recent Visits and Calls, scheduled Activities, a named Customer's last Visit or Call, Customer activity gaps, record instructions and unsupported/ambiguous requests. A bounded OpenAPI semantic context supports follow-up filters and ordinal Customer references. Interpretations are bounded; the application performs deterministic reads through the owning Customers, Activities and Commitments services. Voice uses the existing transcription provider transiently, with no Private Note or AI Job persisted.
- **Excludes:** LLM-generated SQL, arbitrary tools, private-note search, RAG, vector storage, persisted chat and unreviewed writes.
- **Security/tests:** Cookie callers require active membership and CSRF; integration callers require the exact read scopes of the interpreted query and may request team scope only. Personal filters derive from the authenticated actor. Responses are uncached. The provider receives the current user question plus compact semantic context; that context contains no CRM identifiers/names, prior answers or full records. It remains browser-memory-only across routes and clears on New conversation, logout, session expiry or account change. The server revalidates current membership, scopes and selected Customer references every time. Test personal/team filters, stale/inaccessible references, prompt injection, ambiguous Customer matches, calls/visits in English and Spanish, voice, no results, pagination, errors and no CRM writes.
- **Acceptance/demo:** Results contain only deterministically queried authorized records. Follow-ups can retain resolved periods and select a Customer by ordinal from a prior result; stale references ask for clarification. Ambiguous Customer names return candidates without selecting one. A record instruction directs the user to Private Notes and explicitly creates no draft or CRM record; the user must use the existing proposal and confirmation flow.
- **Dependencies:** MVP-005, MVP-007 and MVP-008 query capabilities; the bounded intent interpretation is part of this increment, so text queries need no AI-job or Customer-creation increment. MVP-010's transcript/result boundary is required only for voice integration, and MVP-011 for a real-voice demonstration. MVP-012.1 is not a dependency.

### MVP-012.3 — Progressive mobile Home and dashboard

- **Status:** DONE
- **Value:** An operational mobile landing page becomes useful before every assistant capability is complete.
- **Scope:** Home is the default authenticated landing page and shows up to five open Commitments with browser-local overdue labels, up to five recent Activities, up to five current-owner draft proposals and CRM shortcuts. It embeds the MVP-012.2 text/voice query panel through one integration slot with locale-specific selectable examples, compact voice controls and a direct Private Notes recording shortcut; the existing recorder and APIs are reused, with a manual start fallback when automatic capture is unavailable.
- **Excludes:** Configurable widgets, advanced analytics and a full application redesign.
- **Security/tests:** Server-side authorization is retained for all reads. Pending proposals come only from the owner-private API with `no-store`; private Job/Note IDs are not rendered. Test initial/empty/error/retry states, overdue local-date boundaries, recent Activities, proposal privacy, responsive/mobile viewport, accessibility, navigation and assistant mount.
- **Acceptance/demo:** Initial Home works from CRM data alone and final Home includes the assistant, navigable authorized results and owner-only proposals without exposing private work to teammates. The assistant contract integration depends on MVP-012.2.
- **Dependencies:** MVP-007 and MVP-008 for the conventional baseline; MVP-012 and MVP-012.2 only for their respective assistant integrations. No dependency on MVP-012.1 for initial Home work.

### MVP-012.4 — Offline audio capture and later upload

- **Status:** DONE
- **Value:** A user can capture a recording without connectivity and submit it later without silently losing the local copy.
- **Scope:** Captured microphone audio is automatically saved to a bounded owner-associated IndexedDB queue when offline; it stores audio and minimum metadata only. Show device-only, uploading, server-confirmed and unresolved states. Upload is user-initiated through the existing Private Notes multipart endpoint. Keep the same body and idempotency key on retries; delete the local Blob only after a successful response includes a persisted Note ID. Existing server key retention is seven days from first attempt; after an ambiguous result expires, preserve the Blob and block resend to avoid duplication. The existing API may omit stale `recordedAtUtc` values outside its duration-plus-15-minute plausibility window; warn that future date inference can lose that capture reference. The app shell must already be loaded to capture after connectivity drops; offline cold-start and automatic background upload are not guaranteed.
- **Excludes:** Background Sync, full offline CRM operations, bidirectional synchronization and a native app.
- **Security/tests:** Isolate pending audio by signed-in owner; hide it after logout/switch until that owner signs in again; never persist CRM text, transcripts, credentials, CSRF or server audio. Owner-ID partitioning does not provide cryptographic isolation from another person with access to the same browser profile or developer tools. Handle quota/eviction and same-origin browser storage limits. Test offline persistence/reopen, reconnect, ambiguous timeout after server receipt, idempotent retry, owner switch, quota/limits, deletion and acknowledgement-before-delete.
- **Acceptance/demo:** Offline audio survives reload and remains device-only until a user uploads it. A confirmed success removes the local copy; failures remain locally recoverable. Ambiguous requests past the seven-day server idempotency window remain preserved but cannot be resent automatically.
- **Dependencies:** MVP-009 recording and upload boundary plus the approved local-audio privacy decision. Maintain compatibility with MVP-009.1 multi-clip notes when applicable; neither the full Home nor AI processing is a functional prerequisite.

### MVP-013 — Shared calendar

- **Status:** DONE
- **Implementation evidence:** [Parallel MVP-013/MVP-014 plan](MVP-013-014-PARALLEL-IMPLEMENTATION-PLAN.md) records the approved decisions, integrated verification and owner acceptance.
- **Value:** Planned and completed work and due commitments are visible by local date.
- **Scope:** Read-only, cursor-paged Activity and due-date Commitment calendar over bounded UTC/local-date intervals; month/week/day and mobile agenda views; a default-on Commitment visibility toggle; compact event cards with hover/focus and touch long-press previews; Activity detail links and creation seeds that reuse existing Activity writes.
- **Excludes:** External sync and privileged private endpoints.
- **Security/tests:** Active membership; independent `activities.read` and `commitments.read` scopes; minimal projections without Notes/Summary/Contacts/private AI resources; protected filter-bound cursors. Test Activity overlap boundaries, date-only Commitment bounds, undated exclusion, paging, validation, scopes, DST, previews and navigation regressions.
- **Acceptance/demo:** Historical/future Activities and due-date Commitments appear; Commitments can be hidden and restored; dates remain all-day local calendar dates; hover/focus and mobile long-press show an expanded preview. Europe/Madrid DST instants remain distinct; exact Activity opens and date/time selection never saves automatically.
- **Dependencies:** MVP-007 Activities. FullCalendar Standard and the timezone behavior are approved in the implementation plan; no AI-processing dependency.
- **Commit:** `feat(calendar): add shared activity calendar`

### MVP-014 — Map and location correction

- **Status:** DONE
- **Implementation evidence:** [Parallel MVP-013/MVP-014 plan](MVP-013-014-PARALLEL-IMPLEMENTATION-PLAN.md) records the approved decisions, additive migration, integrated verification and owner acceptance.
- **Value:** Users locate customers and visits without blocking incomplete records.
- **Scope:** Optional WGS84 coordinate pairs on CustomerAddress and Activity, additive migration, bounded cursor-paged Customer/Visit projections, Leaflet map/list, explicit numeric/map coordinate correction through existing CRM writes, Geoapify address suggestions, primary-address Customer markers and initial fit to all filtered primary-address bounds.
- **Excludes:** Route optimization, bulk geocoding and geocoding of Activity free-text locations.
- **Security/tests:** Independent `customers.read` and combined Visit-read permissions, address-suggestion access requires `customers.write`, no private fields, pair/range SQL constraints, ETag/CSRF/idempotency preserved; tiles default off and receive no CRM data. Only partial address text and country code reach Geoapify through the server; provider credentials stay server-side; requests are bounded, rate-limited, uncached and unlogged. Test provider HTTP with mocks, manual fallback, authorization, primary-only markers, filtered extents, migration preservation, antimeridian, cursor binding and pair validation.
- **Acceptance/demo:** Located primary Customer addresses and Visits appear in bounded views; selecting an address suggestion fills editable address fields and recenters its coordinate preview; initial Customer map fits all matching primary addresses. Users can save or clear address/Activity coordinates and explicitly copy only same-Customer address coordinates to an Activity draft. Unlocated records remain usable and never receive invented coordinates.
- **Dependencies:** MVP-005 Customers and MVP-007 Activities. Leaflet, optional tile provider behavior and coordinate snapshot semantics D2–D4 are approved in the implementation plan; no AI-processing dependency.
- **Commit:** `feat(maps): add customer and visit map`

### MVP-015 — MVP development closure

- **Status:** `DONE` when MVP-015.3 is integrated through [PR #31](https://github.com/pabl-eks/dictatia/pull/31). Before integration, `IN_REVIEW`.
- **Value:** A new operator can install, protect, back up and demonstrate Dictatia.
- **Implementation plan:** [MVP-015 Bilingual Application, Demo Data and Release Readiness](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md).
- **Delivery order:** MVP-015.1 localization and MVP-015.2 demo data are DONE. The [integration closure](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#integration-closure) records owner acceptance and successful CI for [PR #29](https://github.com/pabl-eks/dictatia/pull/29). The owner accepted MVP-015.3 for technical closure after the private ARM64 pilot. Preparation of the first public release is a separate activity. Rate-limit hardening and localization/AI retry idempotency follow-up are merged in PRs #27 and #28.
- **Security/tests:** Keep API codes and data locale-neutral; user language is not authorization. Demo seeding remains Admin-only, opt-in, atomic, version-marked and restricted to an empty workspace. No live providers or real customer data.
- **Dependencies:** Accepted MVP-009.1, MVP-010, MVP-011, MVP-012, MVP-012.1, MVP-012.2, MVP-012.3, MVP-012.4, MVP-013 and MVP-014. MVP-015 remains the global MVP closure gate.

### MVP-015 supplemental experience work (unnumbered)

- **Status:** Integrated through [PR #29](https://github.com/pabl-eks/dictatia/pull/29) after owner acceptance. See the [integration closure](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#integration-closure). This work has no separate increment number.
- **Scope:** Complete the authorized Conversational Home context/voice/recording improvements and review the existing Login Experience implementation for compatibility with merged rate-limit and localization behavior. The provider returns structured semantic and temporal intent; the backend validates it, resolves calendar/rolling/relative/absolute/modified date ranges deterministically, resolves exact Customer filters and applies only supported authorized queries. Context refinements retain intent, scope, period, activity type, overdue state and Customer filter across successive questions without persistent conversation storage. Voice remains one multipart assistant operation and can return its bounded transcript only in a non-cacheable Problem Details response after transcription succeeds and a later phase fails. Preserve existing bootstrap, login, invitation, recovery and password-change flows. This work precedes MVP-015.3 and is part of the accepted functional baseline.
- **Security/tests:** Provider context is minimal and structured, excludes CRM names/IDs and previous answers, and never determines SQL or authorization. Entity references and permissions are revalidated server-side. CSRF remains enabled for JSON and multipart requests; errors are localized and logs correlate sanitized processing phases without questions, transcripts, audio, provider output or CRM data. Login retains bounded abuse controls and localized feedback. The assistant performs read-only CRM queries and keeps conversation state in session memory.
- **Integration note:** [PR #29](https://github.com/pabl-eks/dictatia/pull/29) integrated Home, Login, the deterministic Invitation test and the [final architecture resolution](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#final-modular-architecture-resolution) at `4c317cb796c1addfea980607433aff70bb0e44c3`. The assistant and the Activities timeline use owning-module read contracts.

### MVP-015.1 — Complete application localization

- **Status:** DONE
- **Value:** Every application screen and transactional identity email can be used in English or Castilian Spanish.
- **Scope:** Typed en/es-ES catalogs, selector on public and authenticated screens, persisted account and invitation language, email resource localization, locale-aware date/number/country formatting, and localized stable API errors. CRM text, transcripts, AI content, API field names and enum values remain unchanged.
- **Security/tests:** Preference writes require an active cookie session and CSRF; Bearer integrations are denied. Invitation locale is allowlisted and the recipient locale carries through OTP registration; recovery email uses account preference. Test both catalogs, language precedence, auth/CSRF, email language, migration compatibility and representative frontend flows.
- **Verification:** GitHub PR #25 backend, frontend and Compose CI checks passed. Release build, backend unit/integration/contract tests, frontend lint, all 262 frontend tests, production build, OpenAPI checks and dotnet format passed. The production bundle still reports the existing greater-than-500-kB chunk warning. dotnet-ef is not installed, so the dedicated pending-model-changes CLI check could not run; migration model and historical-schema integration tests passed.
- **Commit:** feat(i18n): add English and Spanish application localization

### MVP-015.2 — Opt-in fictional demo data

- **Status:** DONE
- **Value:** An Admin can populate a fresh workspace with a complete fictional dataset for manual demonstrations.
- **Scope:** Versioned fixture with two groups of three Customers, four ungrouped Customers, two fictional Contacts and two Commitments per Customer, and 100 Activities with distinct customer-specific VISIT and MEETING scenarios plus date-seeded, weekday-only schedules spread across several past/future months; explicit opt-in, preview/skip and atomic idempotent one-time seeding. No audio or AI records. `creationOrigin` is read-only on Customers, Activities and Commitments; human-confirmed AI-created Customers use `HUMAN_CONFIRMED_AI_PROPOSAL`.
- **Security/tests:** Admin cookie + CSRF only; refuse non-empty workspaces; preserve Admin attribution; test group/contact/commitment relationships, retries, concurrency, rollback and Customer provenance compatibility.
- **Acceptance:** Human acceptance recorded on 2026-11-25 after PR #26 was merged to `main` and its backend, frontend and Compose CI checks passed.
- **Verification:** Local Release build, 306 backend unit tests, 24 OpenAPI contract tests, 272 frontend tests, frontend lint/build, `dotnet format --verify-no-changes` and Redocly validation passed. The focused PostgreSQL/Testcontainers suite could not run locally because Docker named-pipe access was denied; GitHub backend CI passed. Existing NU1900, Redocly `allOf` and Vite bundle-size advisories remain.

### MVP-015.3 — Release readiness and deployment operations

- **Status:** `DONE` upon merge of [PR #31](https://github.com/pabl-eks/dictatia/pull/31). Before integration, `IN_REVIEW` with owner acceptance of development and the private pilot.
- **Plan:** [Closure assessment](MVP-015.3-RELEASE-READINESS-PLAN.md#8-closure-assessment) and [ARM64 pilot installation guide](MVP-015.3-ARM64-PILOT-INSTALLATION.md). The [first public release](#rel-pub-001--first-public-release-preparation) and [private pilot operations](#ops-pilot-001--private-pilot-operational-follow-up) have independent follow-up records.
- **Value:** A new operator can securely install, back up, restore and verify a production-oriented deployment.
- **Scope:** Digest-pinned private distribution, native AMD64/ARM64 smoke, restricted HTTPS deployment, migrations, persistence, representative functional pilot acceptance, coordinated recovery and documented evidence limits. REC-2 is verified. C3 upgrade succeeded and the rollback rehearsal covers earlier candidates.
- **Excludes:** First public release qualification, expanded public exposure, Kubernetes and mandatory external observability.

## Post-MVP release and operations

### REL-PUB-001 — First public release preparation

- **Status:** `PLANNED`. Begins after technical MVP closure and separate authorization. Official GHCR packages remain private with independent access. Repository visibility, release publication, tags and image publication each require explicit approval.
- **First security priority (P1-1):** The C3 API image reports FFmpeg/FFprobe `6.1.1-3ubuntu5` on both architectures. Canonical documents later fixed revisions. Assess applicable advisories against the exact images and the authenticated media path, then document remediation or justified disposition. Exploitability in Dictatia is unverified. Keep exposure restricted and do not expand public access while this assessment or an applicable material risk remains open. [Canonical advisory](https://ubuntu.com/security/notices/USN-8915-1)
- **Artifacts and ingress (P1-5/6, REL-1):** Assess OS/runtime, builder and base dependencies by digest. Verify provenance attestations and SBOM, exact native AMD64/ARM64 artifacts, both HTTPS modes and operational TLS renewal for the supported release config. Prepare version-to-digest mapping, installation bundle, release notes, support and security reporting. Keep the pre-publication audit of source, Git history, GitHub surfaces, secrets, licenses and trademarks within this separate activity.
- **Functional and operational evidence (PILOT-2/3, P1-3/4/7, REL-2/3):** Reuse the existing [evidence matrix](MVP-015.3-RELEASE-READINESS-PLAN.md#functional-acceptance-evidence-map). Close remaining supported-browser, mobile/accessibility, offline retry, mail/OTP and AI-outage fallback gaps. Complete controlled Swagger and scoped credentials, OpenAPI warning disposition and the Assistant date fallback check. Qualify the supported release rollback, backup retention, resource baseline and recovery objectives using [OPS-PILOT-001](#ops-pilot-001--private-pilot-operational-follow-up) evidence where applicable.
- **Acceptance:** Complete the [public release matrix](MVP-015.3-RELEASE-READINESS-PLAN.md#public-release-matrix) and obtain separate owner sign-off before publishing.

### OPS-PILOT-001 — Private pilot operational follow-up

- **Status:** `PLANNED`. Preserve the accepted REC-2 scope and restrict pilot access.
- **Evidence to collect (PILOT-4, REC-3, OPS-1/2, REL-3):** Summarize existing resource measurements, verify a scheduled backup and safe retention behavior, check firewall persistence during approved maintenance, and exercise C3 rollback in isolation with the matching pre-update set. Record coverage for persisted proposals and audio. Keep the RTO and RPO targets separate from measured outcomes.
- **Later improvements (OPS-3):** Independent-operator restore, monitoring beyond existing controls and broader resilience exercises are outside MVP closure. Coordinate any release dependencies with [REL-PUB-001](#rel-pub-001--first-public-release-preparation).

## V1

| ID | Status | Value and scope | Security/tests and acceptance | Dependency / commit |
|---|---|---|---|---|
| V1-001 | PLANNED | Robust start/pause/resume/stop recording, permission UX, progress and documented interruption limits. | Permission denial, interruption, retry, mobile viewport and consent reminder; no silent loss. | MVP-015 / `feat(recordings): improve in-app recording resilience` |
| V1-002 | PLANNED | Bounded backoff, cancellation, retention cleanup and job metrics; split Worker only with measured need. | Crash/restart, duplicate lease, cancellation race and exhaustion; no duplicate visits. | MVP-012 / `feat(ai): harden durable job execution` |
| V1-003 | PLANNED | Assigned tasks/reminders from confirmed commitments; in-app reminders only. | Authorization, timezone, reassignment and overdue-boundary tests. | MVP-008 / `feat(tasks): add assigned reminders` |
| V1-004 | PLANNED | ICS export/import or subscription with stable identifiers. | Malicious input, timezone, deduplication and repeat-import tests. | MVP-013 / `feat(calendar): add ICS interoperability` |
| V1-005 | PLANNED | Optional approved Google/Microsoft sync after directionality/conflict decisions. | PKCE/state, revocation, replay, conflict and redaction tests. | V1-004 / `feat(calendar): add approved provider sync` |
| V1-006 | PLANNED | On-demand pre-visit briefing with links to source activities. | Adversarial text, missing evidence and restricted admin-data tests; no writes. | MVP-012 / `feat(ai): add cited pre-visit briefing` |
| V1-007 | PLANNED | Retention, audio deletion, export and erase workflows. | Cascade, audit exception, backup/provider-disclosure and authorization tests. | V1-002 / `feat(privacy): add retention export and erasure controls` |
| V1-008 | PLANNED | Investigate intermittent Home Assistant latency. Correlate browser, proxy and API timings, inspect HTTP/2 and persistent connections, compare service worker and development/production behavior, and add bounded internal timings only if needed. | Reproduce using fictional requests, redact telemetry, and establish the cause before proposing optimizations. | Coordinate with future observability and reuse V1-002 metrics where applicable. [Accepted MVP risk](MVP-015.3-RELEASE-READINESS-PLAN.md#accepted-assistant-latency-risk) |

## V2

| ID | Status | Value and scope | Security/tests and acceptance | Dependency / commit |
|---|---|---|---|---|
| V2-001 | PLANNED | pgvector, embedding versions and membership-authorized hybrid retrieval; SQL stays authoritative. | Authorization before prompt construction; migration/version tests. | V1 release / `feat(memory): add authorized hybrid retrieval` |
| V2-002 | PLANNED | Cited customer-memory answers with insufficient-evidence behavior. | Prompt injection, citation integrity and restricted-data tests. | V2-001 / `feat(memory): add cited customer answers` |
| V2-003 | PLANNED | Evidence-backed change and opportunity suggestions requiring review. | Sources, contradiction, uncertainty and no-auto-write tests. | V2-002 / `feat(insights): add reviewed customer change insights` |
| V2-004 | PLANNED | Daily recap of commitments and upcoming/unlogged activity. | Timezone, authorization and deterministic-fact tests. | V1-003 + V2-002 / `feat(assistant): add daily commercial recap` |
| V2-005 | PLANNED | Deterministic route optimization with optional AI explanation. | Fixed inputs yield fixed routes; no LLM distances. | MVP-014 / `feat(routes): add deterministic visit planning` |
| V2-006 | PLANNED | Time-boxed offline/native feasibility decision; implementation only after approval. | Define conflicts, encryption and lost-device behavior before code. | Product evidence / `docs: decide offline and native strategy` |

## Change log

| Date | Change |
|---|---|
| 2026-10-10 | Created backlog from the approved roadmap; PLAN-001 moved to IN_REVIEW after documentation implementation. |
| 2026-10-10 | MVP-001 moved from IN_REVIEW to DONE after human approval and successful completion of its acceptance checks. |
| 2026-10-10 | MVP-002 remains PLANNED because the browser-auth decision is still open; completing MVP-001 does not authorize the next increment. |
| 2026-10-10 | Approved MVP-002 browser-cookie authentication and operational decisions; expanded acceptance criteria and moved MVP-002 to READY pending implementation-plan approval. |
| 2026-10-10 | Implementation started after explicit approval; MVP-002 moved to IN_PROGRESS. |
| 2026-10-10 | MVP-002 implementation and verification completed; moved to IN_REVIEW pending human acceptance. |
| 2026-10-10 | Human review approved MVP-002 acceptance criteria and verification; moved MVP-002 to DONE. MVP-003 remains PLANNED pending separate authorization. |
| 2026-10-10 | MVP-003 implementation and verification completed; moved MVP-003 to IN_REVIEW pending human acceptance. |
| 2026-10-10 | Human review approved MVP-003 acceptance criteria, frontend fixes and the real SMTP end-to-end flow; moved MVP-003 to DONE. MVP-004 remains PLANNED pending separate authorization. |
| 2026-10-10 | Documented the proposed MVP-003.1 password lifecycle and account recovery extension. It remains PLANNED; no implementation or OpenAPI operations were authorized. |
| 2026-10-10 | Approved MVP-003.1 OTP recovery decisions, centralized security-stamp validation, no-Idempotency-Key confirmation and contract-first operations; moved MVP-003.1 to READY. Runtime implementation remains unauthorized. |
| 2026-10-10 | Implemented MVP-003.1 password recovery, authenticated password change, centralized security-stamp validation, persistence, frontend flows and tests; moved MVP-003.1 to IN_REVIEW pending human approval. |
| 2026-10-11 | Human review approved the MVP-003.1 implementation and reported verification; moved MVP-003.1 from IN_REVIEW to DONE. |
| 2026-10-11 | Aligned MVP-004 documentation with Admin-managed inbound `IntegrationCredential` records, 365-day default immutable expiration, create-and-revoke replacement, creation idempotency, integration deactivation invalidation and resource-specific permissions added by later increments. At that review point MVP-004 remained PLANNED. |
| 2026-10-13 | Recorded MVP-004 as integrated and DONE after implementation, security remediation and regression verification; added the consolidated MVP-005.1 Customers and Addresses planning document. At that review point MVP-005 remained PLANNED pending reconciliation. |
| 2026-10-13 | Reconciled MVP-005.1 address deletion, EU fiscal validation and PostgreSQL extension decisions across planning and architecture documents. Planning is ready for explicit Slice 1 authorization; MVP-005 remains PLANNED and unimplemented. |
| 2026-10-13 | Human authorization received for MVP-005.1 Slice 1 Customer Foundation implementation; MVP-005 is IN_PROGRESS while Slice 2 and later capabilities remain out of scope. |
| 2026-10-13 | MVP-005.1 Slice 1 marked DONE after implementation, migration metadata correction and review; MVP-005 remains IN_PROGRESS and Slice 2/3 remain not started. |
| 2026-10-13 | MVP-005.1 Slice 2 implementation started with search, optimistic editing, address mutations, contract coverage and customer UI; Slice 3 remains out of scope. |
| 2026-10-14 | MVP-005.1 Slice 3 implementation, PostgreSQL validation, regression coverage and final human review completed; MVP-005.1 moved to DONE. MVP-005 remains IN_PROGRESS. |
| 2026-10-14 | Approved MVP-005.2 Commercial Groups decisions, prepared the OpenAPI contract and moved MVP-005.2 to READY; Slice 1 implementation has not started. |
| 2026-10-14 | Implemented MVP-005.2 Slice 1 group lifecycle persistence, API, authorization, idempotency and regression coverage; moved the increment to IN_PROGRESS/IN_REVIEW. Slice 2 remains not started. |
| 2026-10-14 | Implemented MVP-005.2 Slice 2 customer assignment/filtering, additive PostgreSQL relation migration, concurrency protection and regression coverage; Slices 1-2 remain in review and MVP-005.2 is not DONE. |
| 2026-10-15 | Implemented MVP-005.2 Slice 3 PWA group management and customer UX with accessible dialogs, protected group assignment/filter flows and frontend regression coverage; Slices 1-3 remain in review and Slice 4 hardening is not started. |
| 2026-10-15 | Completed MVP-005.2 Slice 4 hardening: addressed customer-detail form state and confirmation-dialog keyboard focus, added paginated-catalog and runtime OpenAPI regression coverage, and executed the applicable PostgreSQL, contract and frontend checks. MVP-005.2 remains IN_REVIEW pending human approval. |
| 2026-10-16 | Human approval and GitHub squash-and-merge of PR #12 verified on `main` at commit `a49d596`; Slice 4 acceptance checks, frontend/backend suites, PostgreSQL integration, contract and runtime OpenAPI checks are recorded as passing. MVP-005.2 moved to `DONE`. A separate uncommitted local `.github/workflows/ci.yml` change is outside this increment and remains untouched. |
| 2026-10-16 | Consolidated the approved MVP-006 Shared Contacts decisions, staged the five-operation OpenAPI contract, reconciled permissions and restrictive customer deletion, and kept MVP-006 `PLANNED` pending explicit implementation authorization. |
| 2026-10-16 | Explicit human approval moved MVP-006 Shared Contacts from `PLANNED` to `READY`; implementation is complete within the approved scope and release review remains pending. |
| 2026-10-17 | MVP-006 Shared Contacts implementation, runtime/contract comparison, PostgreSQL and frontend validation were completed; human release approval moved the increment to `DONE` (merged as `99216f9`). |
| 2026-10-17 | Consolidated MVP-007 Manual Activities and Timeline, registered future MVP-007.1 AI-generated Activity Summaries and recorded Dashboard/Home Overview as future functionality. The approved Activity contract is staged in OpenAPI and MVP-007 remains `PLANNED` pending the explicit transition approval. |
| 2026-10-17 | Human approval verified CI/OpenAPI compatibility and moved MVP-007 Manual Activities and Timeline from `PLANNED` to `READY`. The four-slice implementation plan is documented; runtime implementation, migrations and MVP-007.1 remain unauthorized. |
| 2026-10-18 | MVP-007 Slices 1-4 were integrated in `main` at `9e6f7e9` and passed the final Release build/test matrix, PostgreSQL/Testcontainers migration and integrity checks, runtime OpenAPI/contract validation, frontend tests/lint/build, formatting and `git diff --check`. Human acceptance moved MVP-007 to `DONE`; browser visual review and persistent local migration-history inspection remain documented non-blocking limitations. MVP-007.1 was not started. |
| 2026-10-18 | Approved the MVP-007.1 draft-based generation decision: the independent AI-summary endpoint may process current unsaved Notes for new or existing Activities, never persists during generation, and uses existing workspace/CSRF/`activities.write` controls. Added ADR-005 and moved MVP-007.1 to `READY`; runtime, OpenAPI and provider implementation remain pending. |
| 2026-10-18 | Implemented MVP-007.1 Slice 1: reviewed OpenAPI proposal endpoint, provider-neutral application port, default-disabled safe generator, active-membership/`activities.write` authorization, CSRF, dedicated rate limiting, RFC 9457 errors and unit/contract/integration coverage. No provider, persistence, migration or frontend work was started; MVP-007.1 is `IN PROGRESS`. |
| 2026-10-18 | Implemented MVP-007.1 Slice 2: server-only OpenAI Responses API adapter via `IHttpClientFactory`, minimized Notes/type payload, versioned prompt, `store=false`, no tools/retries, timeout/cancellation, concurrency bound, safe configuration validation and simulated-HTTP tests. AI remains disabled by default; Activity form/PWA and final hardening remain pending. |
| 2026-10-18 | Audited MVP-007.1 Slice 4: verified security/privacy boundaries, runtime OpenAPI parity, frontend and backend checks; corrected acceptance of provider `output_text` without terminal `status: "completed"` and added a regression test. Docker-backed PostgreSQL/Testcontainers and the manual fictional-data run with a real provider remain pending, so the increment stays `IN_PROGRESS`. |
| 2026-10-18 | Human confirmation recorded for the PostgreSQL/Testcontainers checks and the fictional-data real-provider validation. Slice 4 was accepted and MVP-007.1 moved to `DONE`. |
| 2026-10-18 | Consolidated the approved MVP-008 Commitments model, lifecycle, security, persistence and staged OpenAPI contract. Human authorization moved MVP-008 from `PLANNED` to `READY`; runtime, migration and frontend implementation remain pending. |
| 2026-10-18 | Implemented MVP-008 Slice 1 backend domain, persistence migration, secured four-operation API, OpenAPI metadata and unit/contract/integration coverage. Runtime OpenAPI was manually reconciled; Docker-backed PostgreSQL verification and later slices remain pending, so MVP-008 is `IN_PROGRESS`. |
| 2026-10-19 | Corrected Commitment response enum serialization to the approved JSON strings, added explicit POST/GET/list/PATCH/replay assertions and direct PostgreSQL FK/restrictive-delete coverage. Rebuilt and passed 145 integration, 108 unit and 15 contract tests, format and `git diff --check`; MVP-008 Slice 1 is `DONE` while the increment remains `IN_PROGRESS`. |
| 2026-10-19 | Implemented MVP-008 Slice 2 Activity-context integration: filtered paged Commitment list, create/edit/terminal transitions with Activity-derived references, stable creation idempotency, per-resource ETags and frontend regression coverage. Slice 2 is `DONE`; workspace UX and final release review remain pending. |
| 2026-10-19 | Implemented MVP-008 Slice 3 workspace UX and release hardening: independent navigation, server-side pagination and filters, bounded reference selectors, date handling, ETag/idempotency editing, terminal-state controls and navigation-guard regressions. Backend, PostgreSQL/Testcontainers, contract, frontend, build, format, migration and diff checks passed; MVP-008 moved to `DONE`. |
| 2026-10-21 | Closure hardening for MVP-008/MVP-008.1: added the incremental composite Commitment Activity/Customer FK and Activity-requires-Customer CHECK with deterministic legacy-data validation, direct SQL/EF/concurrency regressions, response relationship assertions, actual Commitment dirty-state propagation, central App navigation-guard regression, duplicate Activity-search elimination and OpenAPI Merge Patch/runtime nullability alignment. Rebuilt validation passed with 108 unit, 151 PostgreSQL/Testcontainers integration, 15 contract and 118 frontend tests plus lint/build/format/EF checks. Human approval recorded closure; MVP-008 and MVP-008.1 are `DONE`. |
| 2026-10-23 | Human approval resolved all MVP-009 design blockers: strict owner-derived privacy, user-bound Bearer requirement with app-only integration denial, optional owner-editable Customer reference and restrictive deletion, 10-minute/25-MiB MP3/WAV/M4A/WebM-Opus validation, atomic multipart creation, non-replacement audio attachment, scoped idempotency and private storage reconciliation. MVP-009 moved to `READY`; runtime implementation remains pending. |
| 2026-10-23 | Implemented and validated MVP-009 Slice 1: owner-private text notes, optional owner-editable Customer references with ETag-protected association changes, restrictive customer deletion, CSRF/ETag/idempotency controls, app-only Bearer rejection, additive PostgreSQL migration and cached PWA CRUD surface. Runtime audio paths remain deferred to Slice 2; MVP-009 stays `IN_PROGRESS`. |
| 2026-10-24 | Completed MVP-009 Slice 3 hardening: 169 PostgreSQL/Testcontainers integration tests passed in three consecutive runs, runtime OpenAPI and contract checks passed, frontend tests/lint/build passed, migrations and formatting passed, and the isolated Docker smoke path verified real WebM/Opus upload, FFmpeg MP3 conversion, private storage, cleanup and restart/recreation persistence. MVP-009 is `IN_REVIEW`; human review and merge remain before `DONE`. |
| 2026-10-25 | Human review approved MVP-009 and GitHub squash-and-merge completed PR #17 at `c0d52fc`; the documented release matrix and Docker/FFmpeg smoke evidence close MVP-009 as `DONE`. Multiple independent audio clips remain deferred to planned MVP-009.1. |
| 2026-10-25 | Created the planning baseline for MVP-009.1 Multiple Audio Clips. The proposal covers the child model, migration, bounded limits, multipart Save/Cancel semantics, legacy compatibility, security and test slices; explicit decisions and implementation remain pending. |
| 2026-10-25 | Human approval finalized MVP-009.1 architecture and the staged OpenAPI contract. The increment moved to `READY`; development-stage schema evolution may recreate databases, and no production backfill or historical filename recovery is required. |
| 2026-10-25 | Implemented MVP-009.1 Slice 2 API: repeated-file create, parent-ETag multipart Save, bounded aggregate validation, actor/resource-scoped idempotency, nested owner-authorized clip downloads and legacy ambiguity conflicts. The multi-clip frontend and release review remain pending; MVP-009.1 stays `READY`. |
| 2026-10-25 | Implemented MVP-009.1 Slice 3 PWA editor: multiple local uploads and sequential recordings, per-clip playback/download, deferred deletion with Undo, multipart Save/Cancel, bounded limit feedback, retry-safe ETag/idempotency handling and navigation/cache regressions. Slice 4 release review remains pending; MVP-009.1 stays `READY`. |
| 2026-11-01 | Docker/FFmpeg smoke passed with two WebM clips, original-byte verification, MP3 conversion/probe, private-storage denial, temporary-file cleanup and persistence after API restart/recreation. Human review confirmed the browser MediaRecorder, multi-clip editing, persistence, privacy and recovery checks. MVP-009.1 moved to `DONE`; no subsequent increment is authorized automatically. |
| 2026-11-02 | Human approval closed MVP-010 Persistent AI Jobs. The four slices and global validation passed Release build, unit, contract, PostgreSQL/Testcontainers AI Jobs integration, runtime/static OpenAPI, format and diff checks. The creation-rate-limit/OpenAPI correction is included. MVP-010 is `DONE`; MVP-011 remains unstarted. |
| 2026-11-03 | Implemented MVP-011 with OpenAI transcription/extraction adapters, extraction schema v2, private streamed audio access, provider failure classification and additive failure-code migration. Simulated provider tests, all 156 unit tests, 17 contract tests, all 209 PostgreSQL/Testcontainers integration tests, Release build, format and diff checks passed without paid calls or real recordings. MVP-011 remains `IN_REVIEW` for human approval. |
| 2026-11-04 | Human approval closed MVP-011 after final build, unit, contract, PostgreSQL/Testcontainers, format, OpenAPI and secret/diff checks passed. One isolated fictional UI recording completed through OpenAI transcription and schema-v2 extraction in one automatic attempt; the result survived API recreation, with estimated provider cost about $0.00245. MVP-011 moved to `DONE`; MVP-012 remains unstarted. |
| 2026-11-06 | Implemented MVP-012 on `feat/mvp-012-editable-ai-proposals`, including persistent private proposals, v1 summary-only compatibility, atomic human-confirmed CRM writes, `creationOrigin`, and the Private Notes review flow. Functional review corrections improve evidence-local date targeting, exact/deadline/period handling, Activity type/status/time projection, transcript readability, compact ownerless Commitment drafts, and one final confirmation. Release build, 182 unit, 211 PostgreSQL/Testcontainers integration, 18 contract and 167 frontend tests, frontend lint/build, .NET format, OpenAPI lint and diff/scope checks passed without provider calls. MVP-012 remains `IN_REVIEW`; MVP-012.1 was not started. |
| 2026-11-07 | Implemented the approved extraction v3 semantic extension within MVP-012: one strict mocked-provider extraction request, commercial/action semantics, evidence-linked temporal references, conservative date/time proposals, and confirmed temporal values in the private idempotent receipt. Preserved extraction v1/v2 readers and added an additive migration for existing databases. Release solution build, 189 unit, 212 PostgreSQL/Testcontainers integration, 18 contract and 167 frontend tests, frontend lint/build, .NET format and Redocly lint passed without real AI calls; Redocly reports the same two non-blocking `CommitmentMergePatch` warnings. MVP-012 remains `IN_REVIEW`; MVP-012.1 was not started. |
| 2026-11-08 | Human approval closed MVP-012 after the extraction v3 semantics, conservative temporal projection and fail-soft optional-field validation were completed. Final Release build passed with 0 warnings/errors; 202 unit, 218 PostgreSQL/Testcontainers integration, 18 contract and 169 frontend tests passed; frontend lint/build, .NET format and OpenAPI lint passed. Redocly reports two non-blocking `CommitmentMergePatch` `allOf` warnings. No live provider calls, credentials or real recordings were used. MVP-012 is `DONE`; MVP-012.1 remains `PLANNED` and was not started. |
| 2026-11-08 | Corrected the forgotten umbrella status for MVP-005 to `DONE`; MVP-005.1 Customers and Addresses and MVP-005.2 Commercial Groups are already implemented, validated and approved. No runtime changes were needed. |
| 2026-11-08 | Approved D1-D6 for MVP-012.1 and moved the increment to `READY`. Planning now specifies automatic editable new-Customer draft initialization on no match, exact-only editable Customer suggestions, persistent manual-decision precedence, completed-visit recording-date fallback, separately stored low-confidence imported-file timestamps, and the accepted name-only duplicate race without a shared create lock. Implementation has not started. |
| 2026-11-08 | Implemented MVP-012.1 on the existing feature branch: owner-private Customer matching and saved-draft duplicate candidates, proposal schema v2 with v1 compatibility, transaction-aware Customer creation, duplicate/fiscal revalidation, imported-file metadata and recording-aware date defaults, scoped Contact suggestions and the Private Notes review flow. Release build, 207 unit, 222 PostgreSQL/Testcontainers integration, 18 contract and 174 frontend tests, frontend lint/build, .NET format, OpenAPI lint, diff and credential scans passed. No real AI calls or sensitive fixtures were used. Redocly reports two non-blocking existing `allOf` warnings; frontend build reports a non-blocking bundle-size warning. MVP-012.1 moved to `IN_REVIEW`; MVP-012.2 was not started. |
| 2026-11-13 | Hardened MVP-012.1 extraction failure handling: result document v3 preserves result/extraction/proposal version independence, drops only items with unverified exact transcript evidence and their dependent temporal links, retains readable transcript/summary/grounded items, and returns a private warning for review. Added migration `20261113160000_AiJobResultWarnings`; result v1/v2 remain readable. Release build, 210 unit, 223 PostgreSQL/Testcontainers integration, 18 contract and 175 frontend tests, frontend lint/build, .NET format and Redocly lint passed; no real AI calls were made. MVP-012.1 remains `IN_REVIEW` pending human approval. |
| 2026-11-14 | Implemented the approved Activity-date rule extension: unambiguous spoken dates win, relative dates use file/capture/upload/system references with weekday-coherence checks, and every new Activity proposal receives an editable fallback date. Relative Commitment dates resolve when coherent; ambiguous cues stay visible; spoken Activity times remain unchanged. Added persisted clip-upload timestamp plumbing using existing `CreatedAtUtc`, provenance values, OpenAPI updates and extraction prompt v3.6. Release build passed with 0 warnings/errors; 223 unit, 225 PostgreSQL/Testcontainers integration, 18 contract and 175 frontend tests passed; frontend lint/build, .NET format, Redocly lint and diff checks passed. Redocly reports two existing `CommitmentMergePatch` `allOf` warnings; frontend bundle is 509.06 kB with the existing 500 kB advisory. No real AI calls were made. MVP-012.1 is `IN_REVIEW` pending human approval. |
| 2026-11-14 | Extended MVP-012.1 commitment-date resolution: prompt v3.7 requires evidence-backed temporal interpretations for commitment deadlines; the proposal projector resolves relative durations and `NEXT` weekdays against the resolved Activity date, preserves `ON_OR_BEFORE`, and keeps exact Commitment dates higher priority. For the example Activity date 2026-11-07, “antes de una semana” proposes 2026-11-13 and “como tarde el lunes que viene” proposes 2026-11-09. Release build passed with 0 warnings/errors; 225 unit, 226 PostgreSQL/Testcontainers integration, 18 contract and 175 frontend tests passed; frontend lint/build, .NET format, Redocly lint and diff checks passed. Redocly reports two existing `CommitmentMergePatch` `allOf` warnings; frontend bundle remains above its 500 kB advisory. No real AI calls were made. MVP-012.1 remains `IN_REVIEW` pending human approval. |
| 2026-11-14 | Added a PostgreSQL integration regression proving an exact spoken Commitment date (2026-11-12) outranks a relative “antes de una semana” suggestion (2026-11-13) for the same Commitment; the focused test passed 1/1. The increment remains `IN_REVIEW` for human acceptance. |
| 2026-11-14 | Fixed conflicting extraction guidance after a reproduced relative-deadline failure: prompt v3.9 requires every relative Commitment deadline to be a separate `DATE` whose text is only the exact spoken temporal phrase, whose evidence contains that phrase verbatim, and whose `relatedItemIndex` targets the owning action. Added examples for “antes de una semana” and “como tarde el lunes que viene”; strengthened integration fixture so normalized action text differs from transcript evidence. Focused prompt unit tests passed 31/31 and PostgreSQL/Testcontainers integration passed 1/1; problem checks and `git diff --check` found no issues. No real AI calls were made; MVP-012.1 remains `IN_REVIEW`. |
| 2026-11-15 | Human approval closed MVP-012.1 as `DONE` after implementation, recorded automated verification and manual review. Remaining extraction and temporal-suggestion precision limitations are explicitly accepted for closure and deferred for future authorized refinement. Documentation-only closure: no runtime changes, new tests, provider calls or Git publication operations; no later increment started. |
| 2026-11-15 | Implemented MVP-012.2, MVP-012.3 and MVP-012.4 on three isolated worktrees from the same `main` commit. Bounded text/transient-voice queries, the mobile Home with owner-private draft access, and the owner-associated IndexedDB audio queue are ready for review. Review order is MVP-012.2 first, then MVP-012.3 because the Home mounts the assistant query panel; MVP-012.4 is independent. MVP-012.2 verification: Release build; 19 contract, 255 unit and 236 PostgreSQL integration tests; OpenAPI runtime/Redocly checks; frontend 184 tests/lint/build. MVP-012.3 integrated Home verification: frontend 185 tests/lint/build. MVP-012.4 verification: frontend 191 tests/lint/build. Existing Redocly allOf and Vite bundle-size advisories remain; no real provider calls or migrations. All three increments are `IN_REVIEW`; no commits, pushes, PRs or merges were made. |
| 2026-11-22 | Human approval closed MVP-015.1 as `DONE` after PR #25 was merged and its backend, frontend and Compose CI checks passed. At that point MVP-015.2 and MVP-015.3 were still `PLANNED`; MVP-015 remained `IN_PROGRESS`. |
| 2026-11-22 | Implemented the initial MVP-015.2 demo package with 10 Customers, 100 Activities, Customer `creationOrigin`, and a transactional/idempotent seed API. The package was subsequently extended in `demo-v2`; see the 2026-11-23 entry for its current contents and verification. |
| 2026-11-23 | Extended MVP-015.2 to `demo-v2`: two groups of three Customers, four ungrouped Customers, two generic Contacts and two Commitments per Customer, plus the existing 100 Activities. The seed response and bilingual preview report all counts; legacy `demo-v1` markers prevent reseeding. MVP-015.2 remains `IN_REVIEW` pending human acceptance. |
| 2026-11-24 | Refined `demo-v2` with customer-specific fictional VISIT/MEETING and Commitment text plus date-seeded weekday-only schedules over several months: completed work is past, planned Activities include past-due and future dates, and each Customer has one past and one future Commitment with distinct due dates. Calendar starts Monday and desktop hover animates its expanded details preview. Release build, 284 unit, 24 OpenAPI contract and 8 focused CalendarPage tests passed; frontend lint/build, format and Compose health checks passed. The fresh Compose workspace has zero business records. Focused PostgreSQL/Testcontainers tests remain unverified because the sandbox denies Docker named-pipe access. |
| 2026-11-25 | Human acceptance closed MVP-015.2 as `DONE` after PR #26 was merged to `main` and backend, frontend and Compose CI checks passed. The local focused PostgreSQL/Testcontainers run remains unverified because Docker named-pipe access was denied; MVP-015.3 remains planned and the global MVP-015 gate stays `IN_PROGRESS`. |
| 2026-11-25 | Follow-up localization audit corrected Spanish deletion and duplicate-customer confirmations, translated reference-load and native request errors, synchronized the document language/metadata, and localized map zoom accessibility labels. Both frontend catalogs retain matching keys/placeholders, and the transactional email resource catalogs retain matching keys. This is a post-acceptance defect fix; MVP-015.1 remains `DONE`. |
| 2026-11-26 | Human approval closed MVP-015.2 as `DONE`. The Docker access restriction was resolved by running outside the sandbox; the complete PostgreSQL integration suite passed 273/273. A Release build, 311 unit and 24 contract tests, frontend 280 tests/lint/build, OpenAPI lint and isolated Compose smoke stack also passed. MVP-015.3 remains `PLANNED`; MVP-015 remains `IN_PROGRESS`. |
| 2026-11-26 | Integrated the approved unnumbered Conversational Home and Login Experience on `integration/mvp-015-final-validation` from `origin/main` `526bcdc`; Home, Login and deterministic Invitation test commits were cherry-picked in order. The integrated Release build, 311 unit, 273 PostgreSQL/Testcontainers integration, 24 contract and 290 frontend tests passed, along with format, lint, build, OpenAPI, dependency, credential and isolated Compose smoke checks. Manual acceptance and publication had not been recorded in that run. |
| 2026-11-27 | The owner confirmed manual acceptance of the latest assistant changes, direct navigation, conversation continuity and reset, calendar return after cancellation, and notification cleanup at session end. The [closure evidence](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#functional-closure-evidence) records the completed scope and remaining gates. MVP-015.3 remains `PLANNED`. |
| 2026-11-28 | Consolidated the [final integration evidence](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#final-candidate-closure-evidence) for eight resolved architecture findings and assistant v8.1. The owner confirmed eight manual regression checks and separately accepted the latest-call correction in the updated demo. Remote CI and merge remain pending. MVP-015.3 remains `PLANNED`. |
| 2026-11-28 | The owner authorized the squash merge of [PR #29](https://github.com/pabl-eks/dictatia/pull/29). Backend, frontend and Compose passed in both final CI runs. MVP-012.2, MVP-012.3, MVP-012.4, MVP-013 and MVP-014 are `DONE`. See the [integration closure](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#integration-closure) for the squash SHA and validation links. MVP-015.3 remains `PLANNED`. |

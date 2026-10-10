# Decision Register

Architectural decisions receive ADRs. Reversible product or configuration choices remain here until evidence justifies an ADR. An implementation increment may not silently resolve an open decision that its `Required by` column marks as blocking.

## Accepted decisions

| Decision | Outcome | Source |
|---|---|---|
| Collaborative model | One shared workspace per self-hosted deployment; Admin and Member roles; shared CRM records. | [ADR-001](../adr/ADR-001-single-workspace-collaborative-crm.md) |
| Workspace persistence | Singleton Instance plus memberships; no WorkspaceId on every business row. | ADR-001 |
| Member provisioning | Admin creates a time-limited invitation for a normalized email; the recipient completes registration through a six-digit email OTP at the normal application URL. No invitation token or personalized URL is used. | [ADR-002](../adr/ADR-002-email-otp-invitation-registration.md), superseding the earlier wording in ADR-001 |
| Invitation lifetime | Store the invitation expiration on each invitation. The per-instance default is 30 days, configurable from 1 to 365 days through deployment configuration; changing configuration affects new invitations only. A general runtime settings UI is deferred. | Persisted expiration keeps existing invitations deterministic. Required by MVP-003. |
| Email verification | OTPs are six numeric digits, valid for 15 minutes by default, limited to five failed attempts, and separated by at least 60 seconds per normalized email. A new request supersedes the previous challenge. | Shorter lifetimes reduce replay exposure; a new request is safer than extending a failed challenge. Required by MVP-003. |
| OTP protection | Store only an HMAC digest using a protected per-instance secret. Compare digests in constant time and never log or return the clear code. | A plain hash is insufficient for a six-digit offline-guessing space. Required by MVP-003. |
| SMTP delivery | Use a minimal `IEmailSender` application port with a MailKit adapter. Configuration and credentials come from environment variables or secret mounts. | No dictatia.com dependency, provider SDK abstraction or external delivery service is introduced. Required by MVP-003. |
| SMTP recovery | Persist bounded challenge delivery markers, timestamps and safe failure codes. Fail closed on SMTP errors; do not run periodic retries or an outbox in MVP. A later OTP request recovers after the configured limits. | An outbox improves delivery reliability but adds operational and duplicate-send complexity. Required by MVP-003. |
| Public invitation privacy | OTP request and registration responses are generic for unknown, expired, revoked, consumed and existing-user cases. IP and normalized-email rate limits apply in addition to the 60-second interval. | Distinguishing invitation state would enable account enumeration. Required by MVP-003. |
| Invitation concurrency | Derive invitation state from `ExpiresAtUtc`, `RevokedAtUtc`, `ConsumedAtUtc` and a transactional `ClosedAtUtc` marker; enforce one open invitation per normalized email and one active OTP per invitation with partial unique indexes plus a normalized-email lock. No periodic expiration worker is required. | A scheduled cleanup process is unnecessary for correctness and would add deployment work. Required by MVP-003. |
| Member permissions | Active Members view, create and update shared CRM records; hard deletion and administration are Admin-only. | ADR-001 |
| Recording phase | Basic foreground browser capture is MVP; robust pause/resume/interruption handling is V1. | Approved roadmap |
| Job durability | MVP uses PostgreSQL-persisted jobs with leases and restart recovery; advanced retry/cancellation/cleanup is V1. | Approved roadmap |
| Delivery size | The first voice-to-visit flow is a milestone split into focused increments, not one pull request. | Approved roadmap |
| OpenAPI contract rollout | Approved: expand the authoritative v1 contract incrementally, adding only operations implemented by the current approved increment while preserving global API conventions. | Approved before MVP-001; a complete contract upfront would create a large unimplemented surface and changing conventions later would create compatibility risk. |
| Browser authentication | Approved: ASP.NET Core Identity primitives with server-managed cookie sessions, HttpOnly/SameSite cookies, Secure cookies outside local HTTP development and CSRF protection. Session tickets last at most eight hours, do not slide and have no Remember Me option. | External OIDC would add a deployment dependency; custom authentication is rejected. | MVP-002 |
| Bootstrap initialization | Approved: initialization state is owned exclusively by the singleton `Instance`; PostgreSQL enforces singleton uniqueness and the initialized state is one-way. Deleting users or memberships cannot reopen bootstrap. | Recomputing state from user or membership counts is vulnerable to accidental reopening and race conditions. | MVP-002 |
| Session authorization | Approved: every protected request revalidates active membership server-side; cookie claims are not sufficient. The design must support future membership deactivation without advanced session-management UI. | Claims-only authorization would leave deactivated users active until ticket expiry. | MVP-002 |
| Login and bootstrap rate limiting | Approved: use bounded quotas partitioned by remote IP and normalized identity where present, with resettable windows, generic authentication failures and bounded `Retry-After`; never create permanent lockouts or account-enumeration signals. | IP-only limits allow identity spraying; identity-only limits allow IP rotation; permanent lockout creates an administrative recovery problem. | MVP-002 |
| CSRF flow | Approved: expose `GET /api/v1/auth/csrf`, require the returned token in the documented header for bootstrap, login and logout, reject missing/invalid/expired tokens, and renew tokens as required by the antiforgery implementation. | Same-origin deployment and the Vite proxy reduce cross-origin exposure but do not replace CSRF protection for cookies. | MVP-002 |
| Logout and ticket revocation | Approved: logout clears the current browser cookie only. Effective invalidation comes from ticket expiry, active-membership authorization, Identity security-stamp rotation on membership state changes or Data Protection key changes; advanced per-session revocation is outside MVP-002. | A revocation store would add persistence and operational complexity before it is needed. | MVP-002/MVP-003 |
| Browser/API origin | Approved: production serves the PWA and API under one origin; development uses the Vite proxy. Direct cross-origin browser access is not the default integration path. | Broad CORS would increase the cookie attack surface; external clients use the documented API with their later approved authentication mechanism. | MVP-002 |
| Identity migration execution | Approved: apply EF Core migrations automatically during startup for the single-instance MVP, serialize startup migration execution, and keep migration artifacts usable by an independent production migration command later. | A separate migration container is operationally cleaner but unnecessary for the single-process MVP. | MVP-002 |
| Data Protection key persistence | Approved: persist the ASP.NET Core Data Protection key ring in a dedicated protected deployment volume; losing the volume invalidates existing tickets and must not expose keys in Git or logs. | External vault integration is deferred until deployment requirements justify it. | MVP-002 |
| Session invalidation on membership changes | Approved: protected requests revalidate active membership, and both membership deactivation and reactivation rotate the Identity security stamp to invalidate older tickets. No advanced per-session management UI is added to MVP-003. | A session-revocation store would increase persistence and operational complexity. Required by MVP-003. |

## Open decisions

| Decision | Recommended default | Alternatives and consequences | Required by |
|---|---|---|---|
| Password recovery challenge transport | Keep the recovery page on the normal application URL and use a one-time challenge exchange that does not expose a secret in server-visible URLs, referrers or logs. Confirm the exact user interaction before implementation. | A bearer token in a query, path or fragment is simpler but conflicts with the existing no-secrets-in-URLs rule or weakens observability guarantees; a second email code preserves the rule but adds user friction. | MVP-003.1 design approval. |
| Password recovery persistence | Persist a one-time challenge record with a protected digest, expiry, attempt and delivery metadata, consumed/superseded timestamps and concurrency protection. | ASP.NET Core Identity's stateless token provider reduces schema work but provides less explicit single-use, audit and concurrent-consumption control. | MVP-003.1 design approval. |
| Password recovery lifetime and abuse controls | Start with a short deployment-configurable lifetime, a resettable request interval and bounded IP/email quotas; exact defaults require approval with the contract. | Longer lifetimes improve convenience but increase replay exposure; permanent account lockout is rejected because it creates an administrative recovery dependency. | MVP-003.1 design approval. |
| Password recovery session behavior | Do not automatically sign the user in after a reset. Rotate the Identity security stamp so existing tickets are rejected, reusing the current active-membership revalidation policy. | Auto-login is more convenient but extends the impact of a compromised recovery flow; advanced per-session management remains out of scope. | MVP-003.1 design approval. |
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
| 2026-10-10 | Approved cookie authentication and the MVP-002 singleton, session, rate-limit, CSRF, membership-authorization, logout, origin, migration and Data Protection key decisions. |
| 2026-10-10 | Accepted the completed MVP-002 implementation and its reported verification results; no authorization was granted to begin MVP-003. |
| 2026-10-10 | Accepted administrative invitations with email OTP registration, MailKit delivery, generic public responses, bounded OTP limits, transactional registration and the no-periodic-expiration/no-outbox MVP boundary. |
| 2026-10-10 | Recorded the proposed MVP-003.1 password lifecycle and account recovery extension. Transport, persistence and abuse-control defaults remain open; no implementation or OpenAPI operations are approved. |

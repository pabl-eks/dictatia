# MVP-015 — Bilingual Application, Demo Data and Release Readiness

**Status:** IN_PROGRESS — MVP-015.1 is IN_REVIEW; MVP-015.2 and MVP-015.3 remain PLANNED.
**Phase:** MVP
**Purpose:** Close the global MVP release gate through three ordered slices: MVP-015.1 localization, MVP-015.2 opt-in demo data, and MVP-015.3 release readiness. Demo data and release operations follow localization; the global MVP-015 gate remains open until all required slices are accepted.

## 1. Entry conditions and boundaries

- Start only after MVP-013 and MVP-014 have been accepted, together with the other MVP prerequisites recorded in `BACKLOG.md`.
- Keep MVP-015 as the final global release gate. Do not mark earlier increments complete as a consequence of this plan.
- Implement in this order: **(A) localization, (B) demo data, then (C) existing deployment/release operations**.
- Keep product content, Customer records, Activities and provider outputs unchanged unless a user explicitly edits them. Translation affects interface/system text, not CRM content or AI results.
- Demo data is fictional, opt-in and created through an explicitly authorized Admin action after the first Owner/Admin has initialized the workspace. No seed runs automatically on application startup or in a migration.
- Do not introduce Kubernetes, mandatory external observability, live AI calls, live customer data or a new general-purpose workflow/audit framework.

## 2. Work package A — complete English and Castilian Spanish localization

### Experience

- Support two UI locales: `en` and Castilian Spanish `es-ES`, with an accessible language selector on unauthenticated authentication/onboarding pages and in the authenticated application shell.
- On first use, select Spanish when the browser prefers a supported Spanish locale; otherwise select English. Once chosen, retain the selection across reloads and sign-in. A persisted user preference is authoritative after sign-in; the browser preference is only the initial fallback.
- Translate all user-facing product text: navigation, headings, field labels, placeholders, help, status/type names, date filters, tooltips, dialogs, empty/loading/error states, success notifications, validation messages and accessibility labels. Include AI-processing/review, Private Notes, Home, Calendar, Maps, Customers, Contacts, Activities and Commitments.
- Format dates, numbers and calendar labels according to the selected locale while preserving the current timezone, UTC API values and calendar-date semantics.
- Do not translate user-entered CRM text, stored transcripts, AI-generated content, product/company names or the public API's stable field names/enums.
- Localize transactional invitation, verification and password-recovery emails to the recipient's preferred language. Preserve the current email delivery and security workflow.

### Recommended implementation

- Audit all visible strings first, including server `ProblemDetails` paths rendered by the PWA. Keep RFC 9457 machine codes, DTO fields and enum values language-neutral; map stable codes and validation fields to localized client messages.
- Add a small typed English/Spanish message catalog and React locale context; avoid a new localization dependency unless the audit demonstrates a concrete need for pluralization or message formatting that the existing platform cannot support.
- Persist a `PreferredLanguage` (`en` or `es-ES`) for authenticated users. The unauthenticated selector uses browser storage until bootstrap/login is complete, then reconciles with the server preference.
- Persist the intended recipient language on invitations so invite emails and OTPs use the recipient's choice. New users inherit the invitation language; password-recovery mail uses the user's stored preference.
- Add only the small authenticated API surface needed to read/update the current user's language preference and the optional locale field on invitation creation. Define these OpenAPI changes before implementing the operations. Bearer integrations cannot change interactive user preferences.
- Use existing ASP.NET localization/resource mechanisms for server-generated email text. Keep the application language catalogs and email resources versioned with the code.
- Use `Intl` formatting in the browser; do not change API date/time contracts, stored CRM content or timezone rules.

### Acceptance and tests

- The selector is available before and after authentication, supports keyboard/screen-reader use and displays the language names clearly.
- Spanish and English render all supported screens and common success, validation, authorization and provider-failure states without missing translation keys; fallback behavior is explicit and tested.
- A selected preference survives a reload and a new browser session for an authenticated user. An invitation and its resulting user retain the recipient locale.
- Invitation, verification and recovery email templates use the intended locale without changing OTP lifetime, single-use, rate-limit or enumeration-resistance behavior.
- Date, time, number and calendar rendering changes locale only; UTC persistence, timezone conversion, IDs, API fields, enum values and dates remain unchanged.
- Test catalog key parity, selector behavior, pre-/post-auth locale resolution, representative screens in both languages, API preference authorization/CSRF and localized email generation.

## 3. Work package B — opt-in, one-time demo data package

### Dataset

- Version a compact fictional dataset in the repository, for example `demo-v1.json`; do not embed real people, companies, recordings, transcripts, provider responses or secrets.
- Seed **10 Customers**, each with one primary fictional address and explicit coordinates so the Customer map can show the demo records. Use clearly labeled fictional names and sample text.
- For each Customer, seed **two Activities of each current Activity type** (`VISIT`, `CALL`, `EMAIL`, `MEETING`, `MESSAGE`): one historical `COMPLETED` Activity and one `PLANNED` Activity whose start is in the past and therefore overdue. This is 10 Activities per Customer, **100 Activities total**, including 20 `VISIT` records.
- Visits are represented by the existing `VISIT` Activity type; do not introduce a separate Visit entity or duplicate visit records.
- Compute historical and overdue instants from an injected `TimeProvider` at seed time, rather than fixed dates that eventually stop being past. Give VISIT examples coordinate snapshots consistent with their fictional primary address.
- Attribute all seeded CRM records to the bootstrapping Owner/Admin and use `creationOrigin: STANDARD`. Do not create Contacts, Commitments, AI Jobs, proposals or audio in this package; these were not requested.

### Recommended one-time flow

- After first-user bootstrap, show an Admin-only, explicitly confirmed **Load demo data** action with a count preview and a clear statement that the operation creates shared CRM records. Offer an explicit Skip action.
- Implement it through the documented API, proposed as `POST /api/v1/admin/demo-data/seed`. Require an active Admin cookie session, CSRF protection and `Idempotency-Key`; do not permit Bearer integrations to seed data.
- Permit seeding only while the workspace contains no business records. Refuse a non-empty workspace with a stable `409` Problem Details code rather than mixing fixtures into real CRM data.
- Create the Customers, Activities and a versioned one-time seed marker in one PostgreSQL transaction, using existing owning-module business rules/operations. A failure rolls back the whole package. A unique seed version protects concurrent/repeated attempts; same-key retries return the stored result without duplicates.
- Add only a narrow marker model/migration for the completed seed version, timestamp and initiating user. Do not add generic audit/workflow infrastructure or a destructive “reset demo data” operation.
- The operation is optional and must never run during startup, migrations, normal application restart or production deployment without the Admin's explicit action.

### Acceptance and tests

- A fresh, initialized workspace may opt in and receives exactly 10 Customers and 100 Activities with the distribution and statuses above; map, calendar, Customer timelines and Activity lists can display the results.
- The Spanish/English selector is usable on the post-bootstrap demo-data choice and its confirmation/error messages follow the selected locale.
- Skip leaves the workspace empty. A non-empty workspace is rejected with no writes. A second user cannot trigger the operation; inactive, anonymous and integration callers are denied.
- Concurrent requests and retries produce one seed marker and no duplicate records. Injected failures at multiple creation points roll back all seed rows. Application restart does not seed again.
- Database migration tests preserve existing Customers and Activities. Tests assert exact Customer/activity counts, Activity types/statuses, past/overdue time relationships using a fixed `TimeProvider`, attribution, primary addresses and map coordinates.
- Tests use only fictional package data and mock boundaries. They make no real AI, geocoding, email-provider or map-provider calls.

## 4. Work package C — existing deployment and release operations

Only after A and B pass their checks, complete the currently planned MVP-015 work: production-oriented Compose configuration, reverse-proxy and HTTPS guidance, persistent volumes, database migrations, backup/restore drill, controlled Swagger, integration-credential walkthrough, fictional end-to-end flows and mobile/accessibility review. Preserve the existing AI-provider outage/manual fallback checks and run the full MVP release acceptance matrix.

## 5. Security, privacy and architectural boundaries

- User preference values are constrained to the two supported locale identifiers; reject arbitrary culture names and never treat a locale as authorization.
- Keep API contracts stable apart from the reviewed preference and invitation fields/operations. Maintain current CSRF, active membership, Admin-only setup, integration-scope, rate-limit, idempotency and Problem Details policies.
- Language preference is user/account metadata, not a change to shared CRM ownership. Demo records are shared workspace records attributed to the initiating Admin.
- Demo data is opt-in, visibly fictional and only allowed in an empty workspace. No production credentials, actual recordings, real customer/person data or live provider calls enter the fixture.
- Use module-owned creation rules and one local transaction. Avoid raw SQL business-record seeding, a generic Unit of Work, distributed workflow, queue or new service.
- Review migration rollback/forward behavior and ensure secrets remain in the existing environment/secret-management path.

## 6. Implementation and verification sequence

1. Confirm MVP-013/MVP-014 are accepted and freeze the MVP-015 preference, invitation-language and seed contracts in OpenAPI.
2. Implement and verify MVP-015.1 localization.
3. Implement the versioned fictional dataset, Admin confirmation flow, one-time marker/migration, atomic seed operation and PostgreSQL/API/security/concurrency tests in MVP-015.2.
4. Complete deployment, restore, credential, end-to-end, mobile and accessibility checks in MVP-015.3.
5. Update acceptance evidence and leave each delivered slice IN_REVIEW for human approval. Do not merge or mark the global MVP-015 gate DONE automatically.

## 7. Ratified implementation decisions

- Persist user and invitation recipient language using the allowlist `en` and `es-ES`. The server preference wins after authentication; before authentication, retain a local choice, otherwise use a supported browser language, then English.
- The authenticated language update is cookie-session-only, requires CSRF and an active membership, and is not available to Bearer integrations.
- Invitation language may be explicitly selected; if omitted, it inherits the inviter's saved preference, falling back to English. The accepted user inherits the invitation locale, and password recovery uses the user's saved locale.
- Only interface/system text and transactional email text are translated. CRM data, transcripts, AI outputs, stable API fields/enums and UTC/timezone behavior are unchanged.
- Demo data is Admin-only, opt-in, one-time, atomic and limited to an empty workspace. “One past and one overdue” means one completed historical Activity and one planned Activity with a start before seed time for each type and Customer.

## 8. MVP-015.1 implementation record

**Status: IN_REVIEW.** The approved localization slice is implemented on `feat/mvp-015.1-localization`. MVP-015.2 demo data and MVP-015.3 release readiness remain PLANNED and are not included.

### Delivered

- Added a typed English/Spanish frontend catalog, accessible selector before and after authentication, local browser preference retention, authenticated preference reconciliation and persistence, and translation of API problem codes into localized messages.
- Added the API-first preference operation and invitation recipient-language field. `AuthenticatedUserResponse` reports the saved preference. The additive migration adds nullable, allowlisted preference columns to Users and Invitations; existing rows remain valid with null preferences.
- Localized transactional invitation, OTP verification and password-recovery emails through ASP.NET resource files. Invitation locale flows through OTP registration to the new account; recovery email uses the account preference.
- Localized the active PWA screens, controls, statuses, validation/error messages and accessibility labels. Date, number and country-name presentation uses `Intl`; stored timestamps and CRM data are unchanged.
- Added frontend localization and language-switch tests, API preference authorization/CSRF and persistence tests, invitation inheritance/override and email-language tests, and OpenAPI contract assertions.

### Verification results

- `dotnet build Dictatia.slnx --no-restore --configuration Release`: passed with zero warnings/errors.
- Backend unit tests: 270 passed.
- Backend integration tests: 251 passed, including PostgreSQL migration compatibility and identity/email locale flows.
- OpenAPI contract tests: 23 passed.
- `dotnet format --verify-no-changes Dictatia.slnx --no-restore`: passed.
- Frontend lint: passed.
- Frontend tests: 255 passed.
- Frontend production build: passed. Vite reports the main JavaScript chunk is above its 500 kB advisory threshold.

The dedicated `dotnet ef migrations has-pending-model-changes` command could not run because dotnet-ef is not installed in the environment. The migration model test and historical-schema integration tests passed. No provider calls, CRM data changes, secrets, commits, pushes or pull requests were made.

# MVP-015 — Bilingual Application, Demo Data and Release Readiness

**Status:** PLANNED
**Phase:** MVP
**Purpose:** Extend the final MVP increment with complete English/Spanish application localization and an opt-in demo data package. Both work packages must be completed before MVP-015 deployment and release operations begin. They remain part of one MVP-015 implementation and approval, not separate increments.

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

1. Confirm MVP-013/MVP-014 are accepted and freeze the MVP-015 API preference, invitation-locale and seed contracts in OpenAPI.
2. Implement locale persistence, selectors/catalogs, complete interface/email coverage and focused unit/frontend/contract/security tests.
3. Implement the versioned fictional dataset, Admin confirmation flow, one-time marker/migration, atomic seed operation and PostgreSQL/API/security/concurrency tests.
4. Run the existing MVP-015 deployment, restore, credential, end-to-end, mobile and accessibility checks after both product work packages are complete.
5. Update acceptance evidence and leave MVP-015 `IN_REVIEW` for human approval. Do not merge or mark `DONE` automatically.

No implementation, OpenAPI change, migration, branch, commit or release operation is authorized by this planning document alone.

## 7. Decisions to ratify at MVP-015 implementation start

- Approve user/invitation preferred-language persistence and the small API/migration changes needed to translate email flows. Recommended because the browser's local setting alone cannot choose email language across devices or before login.
- Approve an Admin-only, one-time seed action rather than automatic seeding. Recommended to prevent demo records appearing in a real workspace without explicit intent.
- Confirm that “one past and one overdue” means one completed historical Activity and one planned Activity with a start before seed time, for every Activity type and Customer. The plan uses this interpretation.
- Confirm the initial-locale rule: saved preference, otherwise supported browser locale, otherwise English.

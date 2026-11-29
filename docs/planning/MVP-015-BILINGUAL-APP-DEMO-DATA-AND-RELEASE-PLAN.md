# MVP-015 — Bilingual Application, Demo Data and Release Readiness

**Status:** IN_PROGRESS — MVP-015.1 and MVP-015.2 are DONE. [PR #29](https://github.com/pabl-eks/dictatia/pull/29) completed functional and architecture closure. MVP-015.3 remains PLANNED.
**Phase:** MVP
**Purpose:** Close the global MVP release gate through three numbered slices: MVP-015.1 localization, MVP-015.2 opt-in demo data, and MVP-015.3 release readiness. The approved unnumbered Conversational Home and Login Experience completion is performed after the first two slices and before MVP-015.3; the global MVP-015 gate remains open until all required work is accepted.

## 1. Entry conditions and boundaries

- Start only after MVP-013 and MVP-014 have been accepted, together with the other MVP prerequisites recorded in `BACKLOG.md`.
- Keep MVP-015 as the final global release gate. Do not mark earlier increments complete as a consequence of this plan.
- Implement in this order: **(A) localization, (B) demo data, (unnumbered) Conversational Home and Login Experience completion, then (C) existing deployment/release operations**.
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

- Keep a compact fictional dataset in the repository as a versioned fixture (`demo-v2.json` is current; `demo-v1.json` remains historical); do not embed real people, companies, recordings, transcripts, provider responses or secrets.
- Seed **two CommercialGroups** with three Customers each. The other four Customers remain ungrouped.
- Seed **10 Customers**, each with one primary fictional address and explicit coordinates so the Customer map can show the demo records. Use clearly labeled fictional names and sample text.
- Seed **two fictional Contacts per Customer** (20 total), using generic demo names and no personal email addresses or phone numbers.
- For each Customer, seed **two Activities of each current Activity type** (`VISIT`, `CALL`, `EMAIL`, `MEETING`, `MESSAGE`): one historical `COMPLETED` Activity and one `PLANNED` Activity. This is 10 Activities per Customer, **100 Activities total**, including 20 `VISIT` records. Completed visits span several past months; planned examples span past-due and future dates over several months, with each type having five of each across the ten Customers. Schedule all Activities Monday-Friday.
- Seed **two actionable Commitments per Customer** (20 total), assigned to the bootstrapping Admin, associated with that Customer and one of its demo visit Activities, and using distinct Monday-Friday past/future due dates spread over several months around the injected seed time.
- Visits are represented by the existing `VISIT` Activity type; do not introduce a separate Visit entity or duplicate visit records.
- Compute activity instants and Commitment due dates relative to the injected `TimeProvider` at seed time. Use a deterministic date-seeded random sequence so each load is varied across several months around the current day but reproducible for tests and retries on that day. Keep completed Activities in the past and include both overdue and upcoming planned Activities and Commitments with little same-day concentration. Move weekend dates to the preceding Friday for past records and the following Monday for future records. Give VISIT examples coordinate snapshots consistent with their fictional primary address.
- Attribute all seeded records to the bootstrapping Owner/Admin. Customers, Activities and Commitments use the read-only `creationOrigin: STANDARD` field; Contacts and CommercialGroups use their existing attribution fields. Normal Customer/Activity/Commitment creation defaults to `STANDARD`, and human-confirmed AI Customer creation uses `HUMAN_CONFIRMED_AI_PROPOSAL`. Do not create AI Jobs, proposals or audio in this package.

### Recommended one-time flow

- After first-user bootstrap, show an Admin-only, explicitly confirmed **Load demo data** action with a count preview and a clear statement that the operation creates shared CRM records. Offer an explicit Skip action.
- Implement it through the documented API, proposed as `POST /api/v1/admin/demo-data/seed`. Require an active Admin cookie session, CSRF protection and `Idempotency-Key`; do not permit Bearer integrations to seed data.
- Permit seeding only while the workspace contains no business records. Refuse a non-empty workspace with a stable `409` Problem Details code rather than mixing fixtures into real CRM data.
- Create CommercialGroups, Customers, Contacts, Activities, Commitments and the versioned one-time seed marker in one PostgreSQL transaction, using existing owning-module business rules/operations. A failure rolls back the whole package. A unique seed version protects concurrent/repeated attempts; same-key retries return the stored result without duplicates. Existing `demo-v1` markers remain valid and prevent a second seed; do not rewrite an already loaded dataset.
- Add only a narrow marker model/migration for the completed seed version, timestamp and initiating user. Do not add generic audit/workflow infrastructure or a destructive “reset demo data” operation.
- The operation is optional and must never run during startup, migrations, normal application restart or production deployment without the Admin's explicit action.
- The API returns a minimal seed result (version, counts for Groups, Customers, Contacts, Activities and Commitments, timestamp and replay flag). It does not return seeded CRM identifiers. Customer `creationOrigin` is response-only and does not appear in Customer create/update request schemas.

### Acceptance and tests

- A fresh, initialized workspace may opt in and receives exactly two groups with three Customers each, four ungrouped Customers, 20 Contacts, 100 Activities with the distribution and statuses above, and 20 Commitments. Map, calendar, Customer timelines, Contact lists, Commitment views and Activity lists can display the results.
- The Spanish/English selector is usable on the post-bootstrap demo-data choice and its confirmation/error messages follow the selected locale.
- Skip leaves the workspace empty. A non-empty workspace is rejected with no writes. A second user cannot trigger the operation; inactive, anonymous and integration callers are denied.
- Concurrent requests and retries produce one seed marker and no duplicate records. Injected failures at multiple creation points roll back all seed rows. Application restart does not seed again.
- Database migration tests preserve existing Customers, Contacts, Activities and Commitments. Tests assert group assignment, exact record counts, distinct customer-specific VISIT/MEETING and Commitment content, Activity type/status and multi-month past/future date distribution, weekday-only scheduling, Commitment relationships/owners/due dates, date-seeded variation using a fixed `TimeProvider`, attribution, primary addresses and map coordinates.
- Tests use only fictional package data and mock boundaries. They make no real AI, geocoding, email-provider or map-provider calls.

## 4. Supplemental experience work (unnumbered, before MVP-015.3)

This approved package completes the current Conversational Home implementation and prepares the existing Login Experience for later joint integration. It does not create MVP-015.4 or another numbered backlog increment.

### Conversational Home

- Keep the visible conversation history, compact semantic context and authorized CRM data as separate representations. History and context exist only in the authenticated browser session's memory, survive route navigation, and clear on New conversation, logout, session expiry or account change.
- Use a small structured context containing the last supported intent, scope, resolved date/activity filters and at most ten ordinal Customer references. Do not persist chat, send previous assistant answers or complete CRM records to the intent provider, or trust client-supplied context as authorization. The provider receives the current question plus allowlisted semantic context; that context contains no CRM identifiers or Customer names.
- Revalidate active membership, integration permissions and any Customer reference selected from context on each request. Keep queries deterministic through the owning CRM services; preserve the existing private proposal confirmation boundary for record instructions.
- Support common English and Castilian Spanish questions and follow-ups for Commitments, Visits and Calls, including preserving the previous resolved period when a clear follow-up changes only the activity type. Capability discovery offers localized, selectable example questions.
- The Home recording shortcut opens the existing Private Notes creation flow and attempts to start its existing microphone recorder. If browser policy, microphone permission or device support prevents automatic capture, retain the normal explicit Start recording and upload controls.

### Login Experience

- Preserve the existing Login Experience design while retaining bootstrap, login, invitation, OTP, recovery, password-change and logout flows.
- Review compatibility with merged PR #27 rate-limit behavior and PR #28 localization, including localized retry countdown/expiry, current typed catalog keys, and existing authentication/accessibility tests. Correct only concrete integration incompatibilities; do not redesign authentication or change its API contract.

### Acceptance and verification

- Test session-memory clearing and route persistence, structured context limits and validation, stale Customer references, personal/team and integration scopes, date carry-forward, Visit/Call intent handling, no CRM writes, localized selectable examples, voice request serialization and direct recorder fallback.
- Run the affected Assistant Query unit, contract and PostgreSQL integration tests, focused Home/Private Notes frontend tests, Login/App tests and the wider release verification matrix. Do not require separate manual validation for either worktree; conduct one functional validation on the future integrated version.
- Preserve the existing worktree-local `InvitationIntegrationTests.cs` determinism improvement and `.gitignore` change for later review. Keep the PowerPoint outside Git. Do not clean stale worktree metadata.
- The Home and Login worktrees both touch `App.tsx` and `localization.tsx`. Future integration starts from updated `origin/main`, applies Home first, then Login, and reconciles the shared typed catalog and app shell before one integrated validation. No branch/worktree merge or release-readiness work is part of this package.

## 5. Work package C — existing deployment and release operations

Only after A, B and the supplemental experience work pass their checks, complete the currently planned MVP-015 work: production-oriented Compose configuration, reverse-proxy and HTTPS guidance, persistent volumes, database migrations, backup/restore drill, controlled Swagger, integration-credential walkthrough, fictional end-to-end flows and mobile/accessibility review. Preserve the existing AI-provider outage/manual fallback checks and run the full MVP release acceptance matrix.

## 6. Security, privacy and architectural boundaries

- User preference values are constrained to the two supported locale identifiers; reject arbitrary culture names and never treat a locale as authorization.
- Keep API contracts stable apart from the reviewed preference and invitation fields/operations. Maintain current CSRF, active membership, Admin-only setup, integration-scope, rate-limit, idempotency and Problem Details policies.
- Language preference is user/account metadata, not a change to shared CRM ownership. Demo records are shared workspace records attributed to the initiating Admin.
- Demo data is opt-in, visibly fictional and only allowed in an empty workspace. No production credentials, actual recordings, real customer/person data or live provider calls enter the fixture.
- Use module-owned creation rules and one local transaction. Avoid raw SQL business-record seeding, a generic Unit of Work, distributed workflow, queue or new service.
- Review migration rollback/forward behavior and ensure secrets remain in the existing environment/secret-management path.

## 7. Implementation and verification sequence

1. Confirm MVP-013/MVP-014 are accepted and freeze the MVP-015 preference, invitation-language and seed contracts in OpenAPI.
2. Implement and verify MVP-015.1 localization.
3. Implement the versioned fictional dataset, Admin confirmation flow, one-time marker/migration, atomic seed operation and PostgreSQL/API/security/concurrency tests in MVP-015.2.
4. Complete and jointly integrate the approved unnumbered Conversational Home/Login Experience work; preserve the existing authentication and localization flows.
5. Only then complete deployment, restore, credential, end-to-end, mobile and accessibility checks in MVP-015.3.
6. Update acceptance evidence, leave each delivered slice IN_REVIEW until human approval, and mark only that slice DONE after acceptance. Do not mark the global MVP-015 gate DONE automatically.

## 8. Ratified implementation decisions

- Persist user and invitation recipient language using the allowlist `en` and `es-ES`. The server preference wins after authentication; before authentication, retain a local choice, otherwise use a supported browser language, then English.
- The authenticated language update is cookie-session-only, requires CSRF and an active membership, and is not available to Bearer integrations.
- Invitation language may be explicitly selected; if omitted, it inherits the inviter's saved preference, falling back to English. The accepted user inherits the invitation locale, and password recovery uses the user's saved locale.
- Only interface/system text and transactional email text are translated. CRM data, transcripts, AI outputs, stable API fields/enums and UTC/timezone behavior are unchanged.
- Demo data is Admin-only, opt-in, one-time, atomic and limited to an empty workspace. “One past and one overdue” means one completed historical Activity and one planned Activity with a start before seed time for each type and Customer.

## 9. MVP-015.1 implementation record

**Status: DONE.** Human approval was recorded on 2026-11-22 and the implementation was merged through [PR #25](https://github.com/pabl-eks/dictatia/pull/25). MVP-015.2 is tracked below; MVP-015.3 release readiness remains PLANNED.

### Delivered

- Added a typed English/Spanish frontend catalog, accessible selector before and after authentication, local browser preference retention, authenticated preference reconciliation and persistence, and translation of API problem codes into localized messages.
- Added the API-first preference operation and invitation recipient-language field. `AuthenticatedUserResponse` reports the saved preference. The additive migration adds nullable, allowlisted preference columns to Users and Invitations; existing rows remain valid with null preferences.
- Localized transactional invitation, OTP verification and password-recovery emails through ASP.NET resource files. Invitation locale flows through OTP registration to the new account; recovery email uses the account preference.
- Localized the active PWA screens, controls, statuses, validation/error messages and accessibility labels. Date, number and country-name presentation uses `Intl`; stored timestamps and CRM data are unchanged.
- Added frontend localization and language-switch tests, API preference authorization/CSRF and persistence tests, invitation inheritance/override and email-language tests, and OpenAPI contract assertions.

### Verification results

- `dotnet build Dictatia.slnx --no-restore --configuration Release`: passed with no errors. The local environment emitted NU1900 warnings because NuGet vulnerability metadata was unreachable.
- Backend unit tests: 270 passed.
- Backend integration tests: 251 passed, including PostgreSQL migration compatibility and identity/email locale flows.
- OpenAPI contract tests: 23 passed.
- `dotnet format --verify-no-changes Dictatia.slnx --no-restore`: passed.
- Frontend lint: passed.
- Frontend tests: 262 passed.
- Frontend production build: passed. Vite reports the main JavaScript chunk is above its 500 kB advisory threshold.
- GitHub PR #25 backend, frontend and Compose CI checks passed after the follow-up fixes to runtime OpenAPI metadata, Activity expansion and localized CSRF errors.

The dedicated `dotnet ef migrations has-pending-model-changes` command could not run because dotnet-ef is not installed in the environment. The migration model test and historical-schema integration tests passed. No provider calls, CRM data changes or secrets were used.

## 10. MVP-015.2 implementation record

**Status: DONE.** Human acceptance was recorded on 2026-11-25 after PR #26 was merged to `main` and its backend, frontend and Compose CI checks passed. The earlier local PostgreSQL/Testcontainers verification gap was closed on 2026-11-26 by running the complete integration suite outside the sandbox (273/273 passed). The global MVP-015 release gate remains `IN_PROGRESS`, and MVP-015.3 has not started.

### Delivered

- Added the API-first Admin-only `POST /api/v1/admin/demo-data/seed` contract and runtime endpoint. It requires the cookie session, active Admin membership, CSRF and `Idempotency-Key`; Bearer security is excluded. It refuses non-empty workspaces, replays the stored response for the same key, and reports stable conflicts for a different key or concurrent workspace change.
- Added the embedded `demo-v2` fictional fixture with two CommercialGroups, three assigned Customers per group, four ungrouped Customers, one primary address and map coordinates per Customer, two generic Contacts per Customer, and two Commitments per Customer. It creates 100 Activities with two of every Activity type per Customer, one historical `COMPLETED` and one `PLANNED` item for each type. VISIT and MEETING titles and summaries use distinct customer-specific fictional commercial scenarios rather than repeating a single template. Completed Activities are dated across several past months; planned Activities are date-seeded across past and future, with five upcoming and five overdue examples per type. Activities and due dates fall Monday-Friday. VISIT coordinate snapshots match their primary fictional address. The `demo-v1` fixture and existing seed markers remain compatible and are never rewritten.
- The API creates Groups, Customers, Contacts, Activities and Commitments through owning-module validation/operations in one PostgreSQL transaction. Each Commitment is assigned to the bootstrapping Admin and linked to the same Customer's demo VISIT Activity; each Customer gets one past-due and one future-due Commitment with distinct descriptions and due dates spread over several months. A pseudo-random sequence seeded from the current UTC calendar day changes the sample schedule each day while remaining reproducible for tests and retries on that day. A serialized seed lock, serializable transaction and one-time version marker protect concurrency and atomicity. No startup seeding, reset endpoint, provider call, AI data or external-service call was added.
- Added `creationOrigin` to Customer persistence and read responses only. Existing rows migrate to `STANDARD`; ordinary creates and demo data use `STANDARD`; human-confirmed AI Customer creation uses `HUMAN_CONFIRMED_AI_PROPOSAL`. Customer create/update requests cannot write this field.
- Added an English/Spanish post-bootstrap confirmation and later Admin page listing exact group/customer/contact/activity/commitment counts, plus an explicit Skip action. The API result persists and returns the same counts without record identifiers. Skipping does not seed, and login does not show the prompt again.
- Updated Calendar to start weeks on Monday. Desktop card hover animates a slight card enlargement and the expanded event-details preview; keyboard focus and mobile long-press previews remain available.
- Added failure-path, PostgreSQL transaction rollback/retry, exact relationship/cardinality, per-Customer VISIT/MEETING title and summary variation, same-key replay, concurrent request, non-empty workspace, Admin-versus-Member, legacy `demo-v1` marker, Customer provenance, migration and frontend coverage. Updated historical migration test fixtures to insert against their intended old schema.

### Verification results

The initial `demo-v1` implementation checks on 2026-11-22 passed 283 unit, 259 PostgreSQL integration, 24 OpenAPI contract and 264 frontend tests. The `demo-v2` extension checks on 2026-11-23 and content refinements on 2026-11-24 are:

- Release solution build: passed with 0 errors. NU1900 warnings remain because NuGet vulnerability metadata was unreachable.
- Backend unit tests: **284 passed**, including migration snapshot/target-model consistency and the relationship migration operation checks.
- OpenAPI contract tests: **24 passed**, including the `demo-v2` response version and all five count fields.
- PostgreSQL/Testcontainers integration tests: the initial sandbox attempt was denied access to `npipe://./pipe/docker_engine`; the final 2026-11-26 run outside the sandbox passed the full IntegrationTests suite (**273 passed**), including fixture relationship/cardinality, rollback, legacy-marker, concurrency and endpoint checks.
- Frontend tests: **264 passed**; TypeScript lint passed; production build passed. Vite reports the existing main JavaScript chunk above its 500 kB advisory threshold.
- `dotnet format Dictatia.slnx --verify-no-changes --no-restore`: passed.
- Redocly OpenAPI lint: valid with two existing warnings in `CommitmentMergePatch` `allOf` schemas.
- No `.env` changes or real AI, Geoapify, email or map-provider calls were made. Review of the changed fixture and configuration found only fictional sample data and no credentials.
- 2026-11-24 demo/calendar refinement: Release build passed; 284 unit tests, 24 contract tests and 8 focused CalendarPage tests passed; frontend lint/build and `dotnet format --verify-no-changes` passed. Fixture checks assert customer-specific descriptions, month-spanning past/future dates and weekday-only scheduling. Compose images rebuilt with the corporate CA override; API returned Healthy, frontend returned 200, PostgreSQL was healthy, and aggregate business-record counts were zero. The remaining integration-test gap was closed by the full 2026-11-26 Testcontainers run above.

### Remaining review risks

- Demo addresses and coordinates are entirely synthetic and suitable only for product demonstration; the points are approximate and must not be treated as real navigation data.
- Seeding is intentionally irreversible through the product API. An Admin must choose carefully; a workspace with any business records is rejected.
- MVP-015.3 deployment and restore verification remains outstanding. This MVP-015.2 review does not close the global release gate.

## 11. Unnumbered Conversational Home and Login Experience implementation record

**Status: INTEGRATED** through [PR #29](https://github.com/pabl-eks/dictatia/pull/29) after the owner accepted the [documented manual scope](#functional-closure-evidence). The global MVP-015 gate remains open.

### Delivered

- Replaced free-text prior-question forwarding with one compact, typed `conversationContext` in the text and voice API contracts. The server bounds/validates the context and rechecks the selected Customer reference and current permissions on each query. OpenAI receives the current question plus allowlisted context fields; the context contains only intent, scope, date/activity filters and available ordinal aliases, never CRM identifiers/names, previous answers or full records. No conversation persistence was added.
- Replaced the unused `lookbackDays`-only temporal path with a strict structured interpretation for calendar periods, rolling past/future windows, relative points, absolute ranges and modifications to a previous range. The provider describes temporal meaning but does not calculate relative dates. The backend validates the structure, resolves exact boundaries in the supplied time zone, uses the structured result ahead of the legacy bounded phrase fallback, and returns the period actually applied for localized UI summaries.
- Extended the bounded follow-up context with explicit intent continuity, scope/filter actions, `overdueOnly`, temporal descriptors and a server-resolved Customer filter. Supported refinements preserve unaffected dimensions; exact Customer-name resolution, workspace membership and integration permissions are checked before the owning CRM query. Unsupported filter combinations produce a clarification instead of silently widening or inventing results.
- Added safe assistant phase logs carrying the existing request correlation id across transcription, interpretation, intent validation, context resolution, temporal resolution, CRM query execution and response finalization. Logs include phase/status, problem code, HTTP status and duration where applicable; questions, transcripts, audio, provider output and CRM content are excluded.
- Kept voice as one multipart assistant operation. When transcription succeeds but a later phase fails, the no-store Problem Details response can return the bounded transcript only to that authenticated caller; the transcript is neither persisted nor logged. The browser renders it as the user's turn and offers a deliberate retry using the same turn, while failures without a returned transcript remain generic and do not invent a question.
- Reorganized the conversation view so message history precedes the composer, removed nested history scrolling and duplicate transcript labels, bounded in-memory history to forty turns, and added compact content-width message bubbles, a voice-processing state, composer clearing/auto-growth, IME-safe Enter handling, near-bottom auto-scroll, reduced-motion behavior and same-turn manual retry.
- Investigated CSRF handling. Text JSON and voice multipart requests both fetch a fresh CSRF token with cookies and send the token in the same header; the voice request remains a single assistant request. A failed antiforgery check now has correlated, sanitized application logging and a localized frontend message. The available log events do not establish that the historical antiforgery failures caused the reported assistant failures; regression tests cover repeated text/voice requests and rejection behavior without weakening CSRF.
- Kept visible transcript and semantic context in a provider mounted for the authenticated app session. Context survives route navigation and is cleared by New conversation, logout/session expiry and user change.
- Added recent Call and last-Call query support, Visit/Call filters and date-preserving follow-up behavior. Added English and Castilian Spanish capability examples.
- Made the Home recording shortcut open the existing Private Notes form and attempt direct microphone capture, while retaining the explicit recorder/upload fallback.
- Reviewed Login Experience: it continues to use the existing login submission, password recovery, invitation and rate-limit callbacks; no authentication contract or persistence change was needed. The existing design and language catalog entries were retained.
- Replaced the multipart text-field length check with a bounded read loop after the new voice-context test exposed that partial StreamReader reads could be misclassified as oversized.

### Verification results (2026-11-26)

- Release solution build: passed with 0 errors; one NU1900 warning reported that the sandbox could not fetch vulnerability metadata. A later NuGet vulnerability audit completed outside the sandbox and found no vulnerable packages.
- Release backend unit tests: **311 passed**. Release integration tests with Docker/Testcontainers: **273 passed**. OpenAPI contract tests: **24 passed**. TRX files are written under each test project's `TestResults` directory.
- Additional focused Assistant Query tests: 8 unit, 17 PostgreSQL integration and all 22 OpenAPI contract tests passed after the structured-context change.
- Follow-up refinements add structured temporal coverage for future numeric/word windows, calendar and absolute dates, period expansion/reduction, multi-turn scope/overdue/Customer filtering, transcript-bearing voice failures, CSRF rejection/no-store behavior, localized applied-period summaries and manual retry without a duplicate conversation turn. Their final execution results are recorded below after the integrated validation run.
- `dotnet format Dictatia.slnx --verify-no-changes --no-restore`: passed; the formatter emitted a workspace-load advisory but no formatting differences.
- Frontend tests: **280 passed**; `npm run lint` and `npm run build` passed. The main Vite bundle remains above the 500 kB advisory threshold (733.17 kB in Home, 728.89 kB in Login).
- Login/App focused tests: **112 passed**; Login worktree TypeScript lint and production build passed.
- Redocly OpenAPI lint passed with two pre-existing warnings in `CommitmentMergePatch` `allOf` schemas. Runtime OpenAPI tests confirm the voice context is one JSON text form field.
- `dotnet list ... package --vulnerable --include-transitive`: no vulnerable NuGet packages. `npm audit --audit-level=high`: no high/critical vulnerabilities; one moderate Vite 6.4.4 advisory remains, and the current audit reports no fix available. Dependency updates are outside this implementation's scope.
- Credential-pattern scan found no matches in tracked files. Compose configuration validation passed; an isolated Compose project built and passed API readiness plus frontend HTTP 200 checks, then its own containers, network and volumes were removed.
- The Invitation test determinism change replaces a timing delay with an explicit second-delivery-start signal; its focused integration suite passed **25/25**. It was independently committed as `3d17b99` and cherry-picked into the integration branch. The local `.gitignore` addition remains unstaged; a verified backup is retained in `stash@{0}`. The commercial PowerPoint remains ignored and untracked at `presentations/Dictatia-presentacion-comercial-ES.pptx` and is not included in any commit.

### Integration state and remaining review

- PR #27 rate-limit hardening and PR #28 localization/AI retry corrections are included in the `origin/main` base at `526bcdc`. Home, Login and Invitation test commits were assembled on that base. At closure, `integration/mvp-015-final-validation` and its locally cached remote-tracking ref both pointed to `842f7c0`. The live remote was not queried.
- The Home/Login `App.tsx` and localization changes now coexist with PR #28 behavior. The authenticated session-scoped assistant context survives route navigation and clears with session/user changes; both English and Spanish catalogs retain the assistant and Login Experience copy. The app retains the existing auth callbacks, Private Notes flow and Visit/Call queries.
- MVP-015.3 remains PLANNED and has not started. Its review items are: the moderate Vite 6.4.4 advisory (npm audit currently reports no fix available), the frontend main bundle exceeding 500 kB (739.34 kB in the integrated build), and two Redocly `CommitmentMergePatch` `allOf` warnings for `category` and `status`. No dependency upgrade or bundle optimization was made.

### Integrated validation (2026-11-26)

- Release build: passed with 0 warnings and 0 errors. `.NET` format verification passed.
- VSTest TRX: 311/311 unit tests, 273/273 PostgreSQL/Testcontainers integration tests and 24/24 contract tests passed. The integration TRX is `tests/Dictatia.IntegrationTests/TestResults/integration-postgres.trx`; unit and contract TRX files are under their respective `TestResults` directories.
- Frontend: 290/290 tests across 23 files, lint and production build passed. Vite reports the 739.34 kB main chunk advisory.
- OpenAPI: Redocly validation passed with the two `CommitmentMergePatch` warnings listed above. NuGet audit found no vulnerable API dependencies. npm audit found no high/critical vulnerabilities and one moderate Vite 6.4.4 advisory with no fix available.
- The CI-pattern credential scan and isolated Compose configuration validation passed. The full stack built; API readiness and frontend returned HTTP 200. Only the test project's containers, network and volumes were removed afterward.
- Manual functional validation remains pending; the implementation has not been declared functionally accepted.

### Follow-up assistant validation (2026-11-27)

- Release solution build passed with **0 warnings and 0 errors**. `dotnet format --verify-no-changes Dictatia.slnx --no-restore` passed.
- Full Release VSTest TRX: **318 unit tests**, **279 PostgreSQL/Testcontainers integration tests** and **24 contract tests** passed. Integration coverage includes the five-step refinement example, capability-context preservation, exact Customer filtering and integration-scope enforcement, unsupported-filter clarification, repeated JSON and multipart CSRF-token use, CSRF rejection with `no-store`, and voice transcript preservation after a post-transcription failure.
- Full frontend suite: **295 tests across 23 files** passed. `npm run lint` and `npm run build` passed. The main JavaScript bundle is **746.72 kB**, above Vite's existing 500 kB advisory threshold.
- Runtime and static OpenAPI tests passed. Redocly validation passed with the two existing `CommitmentMergePatch` `allOf` warnings. NuGet reported no vulnerable packages. `npm audit --audit-level=high` passed with one existing moderate Vite 6.4.4 advisory and no fix available. The CI credential-pattern scan found no matches.
- Compose config and an isolated Compose smoke test passed: API readiness and frontend HTTP 200 were verified using remapped validation ports. Only the temporary validation project's containers, network, volumes and temporary Compose file were removed; `dictatia-demo` was not contacted or changed.
- Small real-provider checks used only synthetic questions with the configured `gpt-6-luna` model and no CRM data. A Spanish calendar-period query and a later request using the current strict prompt/schema for the next eight weeks both returned structured intents without provider-calculated dates. An earlier exploratory batch also produced one transport/request failure and one response without usable structured text; their causes were not confirmed. No provider response body or credential was recorded. Controlled provider-response tests separately validate parsing of rolling windows and refinement filters.
- The fake-interpreter and Testcontainers suites passed in that run. The unsuccessful exploratory synthetic requests were not reproduced or attributed to a specific cause. See [functional closure evidence](#functional-closure-evidence) for later manual acceptance and final candidate validation.

### Historical manual validation checklist

The 2026-11-27 follow-up for manual findings corrected a prompt/schema continuity mismatch (`FOLLOW_UP` versus the accepted `REFINEMENT` enum), added sanitized provider response diagnostics, improved relevant Customer matching and candidate continuation, made capability discovery deterministic in English and Spanish, and removed the cited customer ETag guidance and repeated authenticated welcome block. The original provider response body was not retained, so the exact model output that triggered the reported 502 remains unconfirmed.

This checklist describes the original review. Only the scenarios listed in the closure evidence have confirmed owner acceptance. Use existing workspace data for any later demonstration.

From the repository root, confirm the integrated branch and rebuild only the application services while preserving named volumes:

```powershell
git switch integration/mvp-015-final-validation
docker compose --env-file .env -f deploy/compose.yaml -f deploy/compose.corporate.yaml -p dictatia-demo up --build -d api frontend
docker compose --env-file .env -f deploy/compose.yaml -f deploy/compose.corporate.yaml -p dictatia-demo ps
```

Do not run `down --volumes`, remove volumes, run demo seeding, or issue reset operations. With the repository's default port mappings, open `http://localhost:5173`; if the existing project uses a local port override, use that configured frontend port. Check `http://localhost:18080/health/ready` for API readiness.

Assistant text and voice queries share a per-identity budget of 30 requests per minute and 600 per hour. The existing source-IP limit of 30 requests per minute remains in effect. Run capability discovery separately from a long refinement chain, or wait for the applicable quota window to expire before continuing.

Run one pass through these areas:

1. **Login and recovery:** Sign in with the existing test account, verify invalid credentials remain localized, open recovery and confirm the established authentication flow still works. Use only a test mailbox if SMTP delivery is enabled.
2. **Languages:** Switch English/Spanish before and after sign-in, navigate between pages, and confirm the selected locale remains consistent.
3. **Capability discovery:** Ask “What can I ask?” / “¿Qué puedo preguntarte?” by text, discovery button and voice. Verify the answer is localized and the previous CRM context remains available without a provider interpretation request.
4. **Temporal interpretation:** Ask “¿Qué compromisos tengo esta semana?”, then “Amplía la búsqueda a ocho semanas.” Repeat with “Increase the search period to eight weeks.” Confirm the displayed applied period matches the returned CRM date range and that the previous intent and filters remain. Also try an absolute range and a past window, for example “¿Qué visitas completó el equipo entre el 1 y el 15 de noviembre?” and “¿Qué llamadas completó el equipo durante las últimas cuatro semanas?”.
5. **Customer resolution:** Ask for the last call with “Demo Este 02, S.L.” while other similarly named demo Customers exist. Confirm the exact relevant Customer is selected. Ask about a genuinely duplicated name, choose one of the displayed candidates, and confirm the original last-visit/last-call question continues without retyping it. Also try a small transcription-like spelling difference and verify the resolver remains conservative.
6. **Successive filters:** Continue with “Incluye los del equipo.”, “Solo los vencidos.” and “¿Y los de Acme?”. Confirm the earlier date range and unchanged filters remain in effect and the final Customer filter is exact. Ask for an unsupported combination and confirm the assistant clarifies instead of widening the query.
7. **History and navigation:** Ask several questions, navigate to another workspace page and back, then confirm history and semantic context survive. Start a new conversation and verify the prior context is cleared. Sign out or expire the session and confirm context is cleared before another user signs in.
8. **Voice and notes:** Record a short query, wait for the processing status, and confirm the transcript appears once as the user's turn while the composer clears. Record a private note using the existing flow and verify it remains private and is not turned into a CRM change without review.
9. **Customer interface:** In Spanish, edit a Customer and verify the save action reads “Guardar cliente”. Confirm the customer form and Addresses tab do not show ETag implementation guidance, and authenticated screens no longer repeat the global welcome block.
10. **Rate limit and regressions:** Complete the five-step refinement chain at a normal pace, then use the existing Customers, Activities, Calendar, Map and Commitments screens. A `429` response should be surfaced clearly; capture its correlation id if normal use is unexpectedly limited.
11. **Responsive/accessibility:** Repeat a short conversation on a narrow/mobile viewport; verify the page has one vertical history scroll, the composer stays below messages, Enter submits, Shift+Enter inserts a line break, IME composition is not submitted, and reduced-motion settings are respected.

### Functional closure evidence

The project owner confirmed manual acceptance of the latest conversational assistant improvements, direct navigation to records, conversation continuity between modules, explicit conversation reset, calendar return after canceling an Activity and notification cleanup at session end.

| Increment | Evidence | Status after PR #29 |
|---|---|---|
| MVP-012.2 | Text/voice, permissions, refinements, filtering, navigation and session lifecycle have integration and frontend coverage. The owner accepted the assistant and navigation updates and confirmed the long-Commitment regression in the updated demo. | DONE |
| MVP-012.3 | Home, dashboard and private proposal rendering have frontend coverage. The latest Home assistant navigation is included in the owner's manual acceptance. | DONE |
| MVP-012.4 | Queue tests cover reconnect, retry, owner isolation and acknowledgement. The owner confirmed offline recording, pending audio retention, persistence after reopening the app and upload after reconnect without duplicates on a physical device. | DONE |
| MVP-013 | PostgreSQL and frontend tests cover permissions, date handling, views and navigation. The owner accepted return after cancellation, mobile viewing and navigation, and the main keyboard operations. | DONE |
| MVP-014 | PostgreSQL and frontend tests cover scope checks, primary addresses, filters and map access. The owner confirmed mobile viewing and interaction and keyboard use of the main controls. | DONE |

Owner acceptance and the [integration closure](#integration-closure) support these five status changes. The broader deployment, mobile/accessibility and end-to-end release matrix belongs to MVP-015.3, which remains `PLANNED`.

#### Integrated validation of the closure candidate

- Removed the unreachable Customer detail rendering and fixed the unsupported Calendar test option. The Spanish Customer regression now opens the editor from the Customer information region and closes it before opening Addresses. Commitment titles in assistant results fit the existing 300-character contract and keep surrogate pairs intact. The PostgreSQL regression exercises the exact limit, overflow, a Unicode boundary, search beyond the displayed title, and the record reference. The full description remains available through the Commitment API.
- Release build passed without errors or warnings in 27 seconds. The full solution test run passed 325 unit, 284 PostgreSQL/Testcontainers and 24 contract cases. TRX elapsed times were 8 seconds, 5 minutes 37 seconds and 9 seconds. Format verification passed in 58 seconds after whitespace-only corrections in two test files.
- The full frontend run executed 308 cases in 77 seconds. One Customer test failed because its selector matched two edit buttons. Only that case was repeated after the test-only fix and passed. There were 941 distinct automated test cases and one repeated case. Frontend lint and the production build including TypeScript passed in the isolated container. Build took 17 seconds and reported a 749.63 kB main bundle (205.71 kB gzip), above the existing 500 kB warning threshold.
- The agent's frontend run used the matching manifest and lockfile with dependencies from the existing local image, without network access. The agent could not run clean `npm ci` or `npm audit --audit-level=high` in that run. The owner subsequently reported completing both commands and the frontend build. The audit confirmed the moderate Vite 6.4.4 advisory [GHSA-8g5g-mxqh-grgj](https://github.com/advisories/GHSA-8g5g-mxqh-grgj), fixed in 6.4.5. The finding is below CI's high-severity failure threshold. Track the fix in MVP-015.3 and treat exposure of the Vite development server as an operational concern pending the fix.
- Redocly passed with the existing `CommitmentMergePatch.category` and `.status` warnings. The NuGet vulnerability check completed and reported no vulnerable packages. The CI credential patterns and artifact inventory checks passed. Runtime OpenAPI and the contract tests ran with the solution tests.
- At the functional closure checkpoint, the existing single-project assertion passed, and the suite lacked focused checks for module dependency direction and storage ownership. The architecture follow-up below records the subsequently added checks and their scope.
- The isolated Compose stack built and passed frontend and API readiness checks. A repeated startup using the same images verified 37 applied migrations after correcting the migration metadata query. The isolated containers, volumes, network and tagged images were removed. No real-provider requests were made during validation.
- Demo preflight confirmed healthy PostgreSQL and matching standard Compose settings and persistent volumes. The agent's rebuild was blocked in that run. The owner subsequently reported rebuilding and updating the demo and confirmed its operation. The agent did not repeat the deployment or manual checks.
- `assistantNavigation.ts` and `assistantNavigation.test.ts` are part of the tested candidate. The local `.gitignore` change is outside the candidate. The integration-preparation review left the index empty because of the blocker below.

#### Final integration preparation

- `git fetch origin` completed on 2026-11-27. HEAD and `origin/integration/mvp-015-final-validation` were `842f7c0`. `origin/main` stayed at `526bcdc` and was an ancestor of HEAD, with five committed changes ahead and zero behind. The closure work remains in the working tree.
- **Integration blocker:** [SPECS.md, sections 3 and 8](../../SPECS.md) requires automated module-boundary checks. The single-project assertion and functional tests do not verify dependency direction or direct access to tables owned by other modules. The changed assistant reads through the owning application services and has no direct database access on the reviewed query paths. However, `ActivityQueryService.SearchAsync` returns domain `Activity` entities that Assistant Queries consumes directly. This crosses the domain-object boundary expressly prohibited by the [module rules](../../ARCHITECTURE.md#5-logical-modules-and-ownership). The review found no applicable exception.
- Staging and consolidation were blocked at that checkpoint. Remote PR CI still needs to run on the eventual candidate.

#### Architecture boundary follow-up

- Assistant Queries now receives `ActivitySearchItem` from Activities, projected by PostgreSQL from the same filtered and ordered query. The projection contains the Activity and Customer IDs, title, start time and response status. The Activities application contract owns the Visit/Call filter and maps it to its internal type. The two assistant result consumers and the inactivity filter use that boundary.
- Adjacent Assistant Queries paths use a Customer reference projection, a paged open-Commitment projection built from the existing shared list query, and an active user ID supplied by Identity after the same authentication checks. The public API, permission rules, prompt and database schema are unchanged.
- `AssistantModuleBoundaryTests` is included in the existing unit test project and CI solution test command. It inspects compiled signatures, locals and IL member references, including generic arguments and async state machines. It checks all Assistant Queries types for foreign domain or direct persistence access, and the two Activities read operations used by the assistant for foreign entities and raw relational access. The owning Activities queries may use EF and the shared context to read their own data. There are no per-type exemptions.
- At this checkpoint the scoped check covered direct, compiled references without inferring ownership from SQL text, dynamic dispatch or arbitrary call chains. The legacy Activities timeline still accessed Customer storage at that checkpoint. See the cross-module follow-up below for the correction and remaining gates.
- Release build passed in 8 seconds with zero warnings and errors. Format verification passed in 39 seconds. The focused unit and architecture run passed 51 cases after replacing the Identity user entity reference with the active user ID. The focused PostgreSQL run passed 46 cases in 82 seconds.
- The full backend run passed 640 distinct cases: 325 other unit tests, seven architecture cases, 284 PostgreSQL/Testcontainers integration cases and 24 contract cases. TRX elapsed times were 2.9 seconds for the combined unit project, 208 seconds for PostgreSQL integration, and 3 seconds for contract tests. Focused runs are counted separately. Frontend tests were outside this backend-only follow-up. No real provider was called and the integration branch, index and demo were preserved.

#### Cross-module read boundary follow-up

- The Activities timeline reuses the Customer-owned existence check. Customers exposes a deferred `IQueryable<Guid>` for current Commercial Group membership. The projection contains only IDs and runs in the same scoped PostgreSQL provider. Activities composes it as a subquery before applying its existing title, date, status, ordering and cursor rules. Group paging keeps one SQL query per page. The separate existence query remains for the nested Customer route. The API exposes `hasMore` and the cursor for this timeline and has no total field.
- Identity owns display-name lookup, the active-member catalogue, and shared membership checks and locks used by Activities and Commitments. Customer attribution crosses into Identity as IDs. Map read projections now belong to its application layer. These changes keep the existing authorization paths, transactional locks and transport payloads.
- The review covers Activities, AI Processing, Assistant Queries, Calendar, Commitments, Contacts, Customers, Demo Data, Identity, Maps, Recordings and Shared. Documented dependencies include owning-module application reads, Identity's application-facing authentication/authorization, the common coordinate value, EF model composition, and the single-transaction Demo Data and AI confirmation coordinators. A transaction may coordinate owning-module operations. It does not grant unrestricted access to their storage or entities.
- Remaining confirmed boundaries include direct use of the Customer idempotency table from Activities, Commitments, Contacts, Recordings and AI Processing, foreign entities used by AI confirmation and several API adapters, Demo Data checks of foreign tables for workspace emptiness, and the ASP.NET Identity model in the Identity domain layer. The AI job worker also embeds a Membership existence condition in SQL that protects lease/state changes. Resolve the shared idempotency ownership, authenticated actor contract and transaction-safe coordination explicitly. These fixes span existing write, retry and locking paths. No blanket exemption was added.
- The unit suite examines compiled signatures, generics and IL across the MVP modules for foreign domain objects, Entity Framework table access, direct relational dependencies in API/domain/read-only orchestration and outward layer dependencies. It includes the timeline and negative examples with `DbSet`, `Set<T>`, foreign result types and relational connections. EF model composition is scoped separately and the rule distinguishes scalar enum vocabulary and shared value primitives from owned entities. The analysis does not establish ownership from raw SQL text or resolve dynamic dispatch or arbitrary indirect calls. The remaining violations deliberately fail the applicable module checks and keep integration blocked. MVP-015.3 remains `PLANNED`.
- Release build passed in 5 seconds and format verification in 57 seconds. The targeted PostgreSQL timeline regression passed and measured one data query per group page, including the Customer membership subquery, ordering and limit. The general module rules pass for Assistant Queries, Calendar, Maps and Shared. They fail for Activities, AI Processing, Commitments, Contacts, Customers, Demo Data, Identity and Recordings.
- The single full backend run executed 657 distinct cases. All 325 other unit cases, 284 PostgreSQL integration cases, and 24 contract cases passed. Sixteen of 24 architecture cases passed. The eight failures are the module checks listed above. The solution test command exited 1. TRX elapsed times were 3.7 seconds for the unit project, 233.1 seconds for PostgreSQL integration and 3.4 seconds for contracts. The initial 24-case architecture diagnostic and one targeted PostgreSQL case were repeats outside the distinct count. Frontend, dependency audits and Compose smoke were not rerun. No Git staging or changes to the demo were made.

#### Final modular architecture resolution

- [ADR-011](../adr/ADR-011-shared-idempotency-and-transaction-participation.md) records the approved shared operation store and local transaction participation. Customers, Activities, Contacts, Commitments, Recordings and AI job retry use the store in their existing scoped context. Each owner retains its conflict and replay response semantics. The Customer table name, UUIDs, fingerprints, unique index, seven-day expiry and cleanup remain in place.
- Identity keeps the same ASP.NET Identity model in infrastructure and exposes active user ID or actor ID and role to other modules. AI confirmation and Demo Data obtain IDs and explicit outcomes from the owning services. The demo emptiness check delegates each existing table predicate to its owner. The coordinators retain the original commit points and required intermediate flushes.
- The worker acquires active membership before updating a job. Partial and final results acquire the source lock between membership and the job update. The heartbeat uses the membership service and context from its own scope. Expiry and fencing remain in the PostgreSQL update, including expected JSON where applicable. Retry retains its original advisory, source and job locking sequence.
- All original boundary checks remain enabled. A new negative case verifies that the relocated Identity persistence model is still forbidden in other modules. The model comparison in the unit tests found no relational differences from the accepted migration and snapshot. The focused PostgreSQL checks confirmed the physical index's `NULLS NOT DISTINCT` property and replay through a legacy-format row. They also covered deactivation winning or losing the membership lock, expiry while blocked, retry during renewal and preservation of a partial result when final authorization is revoked.
- The single complete backend run exercised 663 distinct cases. The 325 functional unit cases, 25 architecture cases and 24 contract cases passed. PostgreSQL initially reported 287 of 289 passing in 210 seconds. Two failures exposed altered UTF-8 text in the recovery assertion and proposal inference literals. The original text was restored and verified against the pre-change text. The two affected integration suites then passed all 61 cases in 114 seconds. The final Release build passed with zero warnings and errors, format verification passed in 44 seconds, and a final 36-case boundary and model check passed. The focal runs repeat cases already counted in the total.
- Architecture, schema compatibility, transactional regressions and local backend validation are complete. The candidate may proceed to human review for integration. No files were staged. No frontend validation, dependency audit, demo deployment or real AI request was repeated. Existing increment statuses remain in review where merge is required. MVP-015.3 remains `PLANNED`.

#### Final candidate closure evidence

- The final modular resolution closed all eight failed module checks. The recorded backend validation covers 663 distinct passing cases, including 25 architecture checks. The initial full run exposed two UTF-8 regressions in the password recovery assertion and proposal inference literals. Both original literals were restored, and the two affected PostgreSQL suites passed all 61 cases on the focused rerun. Release build and .NET format passed at that checkpoint. The recorded model and PostgreSQL checks verified schema compatibility, legacy idempotency replay, preservation of the `NULLS NOT DISTINCT` index and the transaction, concurrency and lease guarantees. The modular resolution required no migration or public OpenAPI change. [ADR-011](../adr/ADR-011-shared-idempotency-and-transaction-participation.md) is Accepted.
- The prior frontend validation covered 308 distinct cases, including the focused passing rerun after fixing one test selector. The earlier Compose smoke passed. The owner separately confirmed clean dependency installation, the dependency audit and the frontend build. These results and the backend results cover successive revisions of the candidate.
- After the architecture checkpoint, `assistant-query-intent-v8.1` corrected the standalone latest-call question. It reads one most recent completed call from the authorized history when no period is specified and retains the Customer scope for an explicitly named or referenced Customer. The English and Castilian Spanish example use the existing authorized Activities read service. The correction changes interpretation and selection criteria while keeping the existing permission checks and read boundaries. It introduces no persistence, transaction, public contract or schema change. v8.1 is the final MVP assistant prompt version.
- The agent's focused v8.1 validation passed 46 unit, 31 PostgreSQL integration and 24 contract cases. Those counts may overlap the earlier backend total. For final preparation, the agent checked source checksums in the available Debug build artifacts for all 58 locally changed or new C# files. The current files matched, including the assistant correction and its tests. The agent reused the recorded validation for this preparation. CI on the final Pull Request remains pending.
- The owner confirmed updating the demo and passing final manual regression checks for (1) sign-in and sign-out, (2) Customer and Contact creation, (3) Visit and Commitment creation, (4) voice note recording and processing, (5) AI proposal confirmation, (6) conversational Assistant Activity queries, (7) Commercial Group timeline filtering, and (8) access to records that predate the architecture changes. The owner separately confirmed that “¿Cuándo fue la última llamada?” worked in the demo with v8.1 deployed. These are owner-reported manual results.
- The final fetch on 2026-11-28 confirmed `integration/mvp-015-final-validation` at `842f7c0`, matching its remote and five commits ahead of its base `origin/main` at `526bcdc`. The increments that require merge remain `IN_REVIEW`. MVP-015.3 remains `PLANNED`, including the production deployment matrix, backup and restore, operational documentation, accessibility and performance. The previously recorded Vite advisory, bundle-size warning and two OpenAPI composition warnings remain for that slice.

#### Integration closure

- On 2026-11-28, the owner authorized the squash merge of [PR #29](https://github.com/pabl-eks/dictatia/pull/29) after confirming acceptance and final validation. The squash commit on `main` is [`4c317cb796c1addfea980607433aff70bb0e44c3`](https://github.com/pabl-eks/dictatia/commit/4c317cb796c1addfea980607433aff70bb0e44c3). Its tree matches the accepted candidate `0a225777c0650c5d682703f4da74275ed928b6f7`.
- Backend, frontend and Compose passed in both [push CI](https://github.com/pabl-eks/dictatia/actions/runs/46128392419) and [pull request CI](https://github.com/pabl-eks/dictatia/actions/runs/46128399261) for the accepted candidate. Both frontend runs passed 309 cases. The selected-Commitment test waits for the heading to receive focus and retains the accessibility and conversation-return assertions. Validation of the squash commit is recorded separately in [main CI](https://github.com/pabl-eks/dictatia/actions/runs/46130615718).
- MVP-015.3 remains `PLANNED`. Release readiness includes evaluating a production container layout and replacing the Vite development server with a static production distribution, security and dependency hardening, backup and recovery, observability, performance, accessibility, operational documentation and first release preparation. The Vite advisory, bundle-size warning, two OpenAPI composition warnings and pre-existing Assistant activity-date fallback encoding issue remain recorded.

The [current MVP-015.3 assessment](MVP-015.3-RELEASE-READINESS-PLAN.md#8-closure-assessment) supersedes the status at this integration checkpoint. The owner accepted the technical development and private pilot scope for closure upon merge of [PR #31](https://github.com/pabl-eks/dictatia/pull/31). The remaining release evidence is governed by [REL-PUB-001](BACKLOG.md#rel-pub-001--first-public-release-preparation).

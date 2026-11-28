# MVP-013 / MVP-014 — Parallel Implementation Plan

**Status:** `DONE` — MVP-013 and MVP-014 were accepted and integrated through [PR #29](https://github.com/pabl-eks/dictatia/pull/29).
**Prepared:** 2026-11-18
**Scope:** MVP-013 Shared Calendar and MVP-014 Map and Location Correction only
**Baseline inspected:** `main` at `bb1b7bc`, including merged PR #23
**Execution:** one coordinator and two implementation subagents, one per increment

This document records the approved decisions, parallel implementation and review
evidence for both increments. Two feature worktrees and one detached integration
worktree were created from `bb1b7bc`. The main checkout was already at the synced
base, but contained planning-only backlog/document changes; these were preserved
and copied to the feature worktrees. No commits, pushes, pull requests or merges
were created during that implementation checkpoint. See [owner acceptance](#8-owner-acceptance-follow-up-2026-11-27) for the subsequent closure.

## 1. Objective, boundaries and actual starting point

Deliver a shared calendar for past and future Activities and a map of explicitly
located Customer addresses and visits. Both increments use existing CRM modules;
neither depends on AI, private proposals or audio processing. Each increment is
one complete API/persistence-as-needed/UI/test delivery. Internal work stages do
not require separate human approvals after authorization of the complete plan.

Sources: [SPECS](../../SPECS.md), [architecture](../../ARCHITECTURE.md),
[backlog](BACKLOG.md), [decision register](DECISIONS.md) and
[development workflow](DEVELOPMENT_WORKFLOW.md).

| Existing component | Reuse and verified limitation |
| --- | --- |
| Activities domain and service | Required Customer, types/states, UTC start/end, free-text Location, attribution, ETags and existing create/update operations. End may be absent or equal start. No coordinates or address relationship exist. |
| ActivityQueryService | Query validation, filtering, bounded SQL and protected cursor patterns. Existing timeline splits history/upcoming and filters start times with inclusive upper bounds; it cannot directly provide a complete overlapping calendar interval. |
| Customers domain/service | Shared Customers and child addresses, countries, group filters, attribution, parent Customer concurrency and existing address mutations. Addresses have no latitude/longitude. |
| ActivityTimelinePage | Existing detail/editor, local/UTC editing, navigation guards and mutation handling. There is no existing exact-Activity deep link or calendar creation seed. |
| App / EntityFormDialog / selectors | Authenticated shell, navigation, reusable dialogs, dirty-state protection and reference lookup. No Calendar/Maps routes exist. |
| Public API / security | Active membership, independent Customers/Activities read/write scopes, CSRF for cookie mutations, creation idempotency and strong If-Match handling. |
| Tests / CI | Unit, PostgreSQL/Testcontainers, contract/runtime metadata and Vitest suites; Release build, formatting, OpenAPI lint, dependency and Compose checks. |

Relevant implementation sources:

- [Activity query](../../src/backend/Dictatia.Api/Activities/Application/ActivityQueryService.cs),
  [Activity domain](../../src/backend/Dictatia.Api/Activities/Domain/Activity.cs),
  [Activity endpoints](../../src/backend/Dictatia.Api/Activities/Api/ActivityEndpoints.cs).
- [Customer/address domain](../../src/backend/Dictatia.Api/Customers/Domain/Customer.cs),
  [Customer service](../../src/backend/Dictatia.Api/Customers/Application/CustomerService.cs),
  [Customer DTOs](../../src/backend/Dictatia.Api/Customers/Api/CustomerContracts.cs).
- [Activities UI](../../src/frontend/src/Activities.tsx),
  [application shell](../../src/frontend/src/App.tsx),
  [package manifest](../../src/frontend/package.json),
  [CI](../../.github/workflows/ci.yml).

The [backlog](BACKLOG.md) records acceptance and integration of MVP-012.2 through MVP-012.4.

## 2. Decisions proposed for approval

| ID | Recommendation | Impact |
| --- | --- | --- |
| D1 | FullCalendar Standard React v7, month/week/day plus a mobile agenda/list view; browser-local time zone visibly identified. | Adds the standard React package and required Temporal peer dependency, with compatible versions pinned together. MIT notices retained. No Premium, recurrence, drag/resize, ICS or external sync. |
| D2 | Leaflet stable 1.x, packaged locally, without a React wrapper or clustering plugin initially. | Adds Leaflet and matching development types. The official site currently advertises a 2.0 beta; do not adopt a beta for this increment. Preserve BSD notices. |
| D3 | Optional deployment-enabled raster tiles; approve OSM public tiles only for suitable development/small-instance use under their policy. Numeric correction and the record list work with tiles disabled/unavailable. User-approved extension: optional server-mediated Geoapify address suggestions. | Tile requests disclose browser IP and viewed area, but no CRM content. The address-suggestion endpoint sends only user-entered partial address text and country code to Geoapify. It sends no customer name, CRM ID, notes, private content or credentials; selection is explicit; calls are rate-limited, uncached and unlogged by Dictatia. No Activity free-text geocoding, bulk geocoding, tile proxy, prefetch or offline maps. Manual entry remains available. |
| D4 | Optional coordinates on each CustomerAddress and an independent optional coordinate snapshot on Activity. An explicit user action can copy coordinates from an address of the same Customer into the existing Activity draft. The Customer map uses only the explicitly primary address; the initial map view fits all matching primary-address coordinates. | Additive migration. No PostGIS, Activity-to-address FK, automatic coordinate propagation or historical relocation. Editing/deleting an address does not move a saved visit. |

D1 resolves the blocking calendar-component decision in the decision register.
D2/D3 resolve its map-provider/privacy decision; D4 defines how actual visits are
located when the current model provides no such information. Approval must cover
these dependency, privacy and persistence choices before runtime implementation.
Technical bounds below are concrete conservative defaults, not extra approval stages.

### Verified external sources

Checked on 2026-11-18:

- [FullCalendar React](https://fullcalendar.io/docs/react) documents React 17–19,
  MIT licensing and the v7 installation model. Use current v7 plugin subpaths;
  do not mix installation examples from v6.
- [FullCalendar licensing](https://fullcalendar.io/license) distinguishes Standard
  MIT plugins from Premium. Only Standard is proposed.
- [FullCalendar time zones](https://fullcalendar.io/docs/timeZone) describes local
  rendering of offset/UTC instants. Accessibility integration still needs testing.
- [Leaflet](https://leafletjs.com/) and its
  [license](https://github.com/Leaflet/Leaflet/blob/main/LICENSE) establish the
  cartography library choice; verify the selected stable release's own notices.
- [OSM tile policy](https://operations.osmfoundation.org/policies/tiles/) requires
  visible attribution, valid browser Referer, normal HTTP cache behavior and no
  bulk/prefetch/offline downloading. Public tiles have no SLA and can be blocked.

Use a configurable HTTPS tile origin/template and attribution, with no secrets in
public frontend settings. An origin-only Referer avoids exposing record query
parameters while satisfying the browser Referer requirement. Tile HTTP caching
is separate from CRM responses, which remain `no-store`. Document configuration
and provider substitution; do not promise that public OSM capacity suits production.
Exact dependency versions and compatibility are verified again when implementing.

Additional Geoapify and URI-logging review on 2026-11-21:

- [Geoapify Address Autocomplete API](https://apidocs.geoapify.com/docs/geocoding/address-autocomplete/)
  returns structured address components and coordinates from partial text; its
  documentation counts one autocomplete request as one credit.
- [Geoapify pricing](https://www.geoapify.com/pricing/) currently advertises
  3,000 free credits per day and a 5-request-per-second rate limit on the Free
  plan, subject to attribution and account terms. There is no unlimited public
  free quota.
- [.NET URI query redaction](https://learn.microsoft.com/en-us/dotnet/core/compatibility/networking/9.0/query-redaction-logs)
  confirms that `IHttpClientFactory` redacts URI query strings in default logs
  beginning with .NET 9. Dictatia adds no provider request or response body logs.

## 3. MVP-013 — Shared calendar

### User experience

- Add a Calendar route and navigation item; month, week and day views, Today and
  previous/next navigation. Provide a readable agenda alternative on narrow screens.
- Show all Activity types/states by default, past and future, including overdue
  PLANNED Activities. Filter by Customer, type, state and responsible user.
- Show due-date Commitments by default with a separate `Show Commitments` toggle.
  Commitments are all-day events on their stored date; records without a due date
  cannot be placed and remain available in the Commitments workspace. Show their
  category and status in compact event cards. A mouse hover or keyboard focus
  opens an expanded preview; a 550 ms touch long-press opens a dismissible mobile
  preview. Clicking an Activity still opens its exact detail; clicking a
  Commitment opens its preview and performs no write.
- Clearly display browser time zone. Compute the actual visible local boundaries
  and convert to UTC; never treat every local day as exactly 24 hours.
- Open the selected Activity through its exact existing detail API. Creating or
  editing a planned visit uses the existing Activity form and normal POST/PATCH.
  A month date seeds only the draft date and still requires a time in the editor;
  it never means a confirmed midnight visit. A week/day time-slot selection may
  seed both editable date and time. Neither action saves automatically.
- Unknown end times remain unknown. A component's visual event height is not a
  stored or asserted duration. Equal start/end is a point event.
- Loading, empty, error, retry, progressive paging and incomplete-result states
  are explicit. Discard stale requests when view/filters change.

### Proposed contract

`GET /api/v1/calendar/activities` — `listCalendarActivities`

- Required `fromUtc`, `toUtc`: explicit-offset timestamps normalized to UTC;
  half-open `[fromUtc,toUtc)`, start before end, maximum 62 elapsed days.
- Optional `customerId`, `type`, `status`, `responsibleUserId`; validate all inputs.
- `limit`: default 100, maximum 100; opaque cursor bound to range and all filters.
- Stable order: `startsAtUtc ASC, id ASC`. Return `items`, `nextCursor`, `hasMore`.
- Minimal item: public Activity/Customer IDs, title, type, state, UTC start/end and
  responsible-user reference/authorized label. Do not include Notes, Summary,
  Contacts or private resources. Customer names are not bundled under an
  Activities-only permission; resolve separately if permitted.
- Positive-duration overlap: `start < to AND end > from`. Null/equal end:
  `from <= start AND start < to`. Include multi-day events starting before the
  range; exclude events ending exactly at its lower boundary.
- Cookie users: active Admin/Member. Bearer: `activities.read`; write permission
  alone is insufficient. No write endpoint exists under Calendar.
- Document validation, authorization, cursor, rate-limit and common Problem
  Details errors using the existing API conventions, plus `Cache-Control: no-store`.

`GET /api/v1/calendar/commitments` — `listCalendarCommitments`

- Required `fromDate`, `toDate`: ISO local calendar dates in a half-open
  `[fromDate,toDate)` interval, with `fromDate < toDate` and a maximum of 62 days.
  Date-only due dates are not converted through UTC or guessed from a timezone.
- Optional `customerId`, `status`, `assignedUserId`; `limit` defaults to 100 and
  is capped at 100. The protected cursor is bound to the date range and filters.
- Include only Commitments with a non-null due date; order by `dueDate ASC, id ASC`.
  Return the shared description, category, status, date, customer reference and
  assigned-user label; never include private Note, Recording, AI Job or Proposal data.
- Cookie users need active workspace membership. Bearer clients need
  `commitments.read`; `commitments.write` or `activities.read` alone is insufficient.
  The endpoint is read-only and uses `Cache-Control: no-store`.

The Calendar module composes the existing Activities-owned projection and a
Commitments-owned bounded projection; neither endpoint reads another module's
tables. The frontend loads the two event types independently so hiding
Commitments does not suppress Activity results or require a combined permission.

Calendar owns transport/orchestration. A small Activities-owned query returns a
bounded DTO projection; Calendar never reads Activities tables directly. Preserve
existing timeline semantics and cursors. No materialized view, new table or
functional migration is required. Add an index only if query-plan evidence warrants it.
Pagination offers ordinary limited consistency, not a transaction snapshot.

### Acceptance and tests

- Calendar shows both historical and future records; filtering, paging and exact
  navigation work independently of timeline sections and initial page contents.
- UTC/local day differences, midnight and multi-day overlaps are correct.
- Cover Europe/Madrid spring 2026-03-29 and autumn 2026-10-25: 23/25-hour days,
  missing local hour and both distinct autumn 02:30 instants. Preserve actual offsets.
- Unit/API tests reject missing, reversed or excessive ranges, offsetless timestamps,
  malformed GUID/enums/limits, tampered cursors and reuse with different filters.
- PostgreSQL tests cover exact boundaries, absent/equal ends, all states and stable
  order for equal starts. No silent truncation or fixed unlimited client fetch.
- Security tests cover anonymous/inactive access, shared Member visibility,
  independent read/write scopes and expired/revoked credentials.
- Frontend tests cover view changes, stale responses, multiple pages, explicit
  hasMore, opening exact details and preserving edits on errors/412.
- PostgreSQL and contract tests cover date-only Commitment bounds, absent due
  dates, stable paging, protected cursors, active membership and the independent
  `commitments.read` scope. Frontend tests cover the default-visible toggle,
  all-day rendering, hover/focus preview and touch long-press dismissal.
- Reuse Activity mutation regressions for CSRF, ETag, idempotent creation and
  dirty/pending navigation. Verify keyboard/focus and mobile behavior manually.

## 4. MVP-014 — Customer/visit map and manual correction

### User experience and location semantics

- Add a Maps route with Customers and Visits layers, bounded viewport loading,
  record list, Customer/group filters and local-date range filters for visits.
- Render one Customer marker from its primary address when it has coordinates;
  secondary addresses remain visible in Customer address management. Render visits
  only when their own saved Activity coordinates exist and type is VISIT.
- At the start of the Customer layer and when its filters change, request server-
  aggregated bounds for matching primary-address markers and fit the map once.
  Do not download an unbounded marker list or re-fit on each pan/zoom. If no extent
  is available, keep the Spain regional fallback view.
- Offer optional Geoapify address autocomplete in Customer address forms. Search
  after a short debounce using only the current address text and country code;
  selecting a result populates editable address components and coordinates, which
  immediately recenter the coordinate preview. The user still saves through the
  existing Customer API. Preserve manual entry when the provider is unavailable.
- Do not derive a location from free-text Activity Location, an assumed primary
  address, device GPS or an AI response. Do not fabricate coordinates for old records.
- Correct coordinates in existing Address/Activity forms using numeric fields and,
  when tiles are enabled, point selection. Preview changes; only explicit Save
  invokes the existing mutation. Cancel and navigation guards preserve the current
  behavior. Clearing location is explicit.
- Explicit address-to-Activity copying is restricted to the Activity's Customer;
  it copies the current numeric pair into the draft, with no enduring relationship.
- Records without coordinates remain valid and available through normal Customer/
  Activity lists and editing. Explain missing location rather than implying that
  absence from the viewport means no record exists.
- Preserve an accessible list and coordinate editor when tiles fail or are disabled.
  Co-located points remain individually accessible through the list. Add no cluster
  dependency initially; revisit only on measured density problems.

### Proposed contract and model

| Operation | Permission / purpose |
| --- | --- |
| `POST /api/v1/customers/address-suggestions` | Active cookie membership + CSRF or Bearer `customers.write`; sends only address text and country code to Geoapify. |
| `GET /api/v1/maps/customers` | `customers.read`; bounded primary CustomerAddress markers and public Customer labels. |
| `GET /api/v1/maps/customers/extent` | `customers.read`; server-aggregated bounds for matching primary addresses, without returning records. |
| `GET /api/v1/maps/visits` | `activities.read` AND `customers.read`; located VISIT projections with Customer labels. |
| Existing Address POST/PATCH and Customer responses | Optional `coordinates`; existing Customers rules, parent ETag, attribution and scopes. |
| Existing Activity POST/PATCH and responses | Optional `coordinates`; existing Activities rules, Activity ETag and attribution. |

- Proposed optional `coordinates: { latitude, longitude } | null` is atomic:
  omission on PATCH preserves it; null clears it; an object requires both numbers.
  WGS84 latitude `[-90,90]`, longitude `[-180,180]`; `(0,0)` is valid.
- Store nullable Latitude/Longitude `numeric(9,6)` columns in CustomerAddresses and
  Activities. Define six-decimal normalization and validate range before rounding.
  PostgreSQL CHECKs enforce complete/null pairs and valid ranges. Preserve existing
  records as both null; do not recreate the database or invent a backfill.
- Maps supplies the owning-module model/mapping changes; after integration the
  coordinator generates and reviews one additive migration and its model snapshot.
  No PostGIS, spatial service or address relationship is introduced.
  Verify fresh and populated-database upgrade, SQL integrity and persistence.
- Both map reads require finite `west,south,east,north` bounds, with west/east in
  `[-180,180]`, south/north in `[-90,90]`, `south < north` and unequal longitudes.
  Define inclusive spatial edges; support
  antimeridian crossing explicitly with `west > east` as two longitude intervals.
- Page size default 100, maximum 200; stable Customer/address IDs for Customer
  markers and start/Activity ID for visits. Scope protected cursors to all filters
  and bounds; return `hasMore/nextCursor` and never claim a partial map is complete.
- Customer layer filters: `customerId`, `commercialGroupId`, optional active state.
  Visit filters: `customerId`, `commercialGroupId`, `responsibleUserId`, `status`,
  required half-open UTC start-date range, maximum 93 elapsed days. Unlike calendar
  overlap, map date filtering concerns the visit's start, stated explicitly.
- Address suggestion requests use a bounded JSON body (partial text up to 200
  characters, supported ISO country code); return at most five normalized
  candidates, no provider-specific payloads. Require CSRF for cookie callers and
  `customers.write` for Bearer integrations, with per-IP and per-identity limits.
  Keep the provider API key server-side, rely on .NET's built-in outgoing-URI
  query redaction, and never log provider request/response bodies. Return generic 502/503
  Problem Details without provider bodies, addresses or secrets. Responses use
  `Cache-Control: no-store`.
- Return only required shared IDs, labels, coordinates and visit instants/state.
  No private note/job/proposal references, full CRM notes or credentials.
- Apply ordinary active-member/Bearer validation; independent write scopes do not
  grant reads. Existing writes retain CSRF, POST idempotency, 404/412/428 semantics.
  Document malformed/invalid input, authorization, cursor and rate-limit errors.
- Maps orchestrates bounded owning-module projections. No direct cross-module
  table access, unbounded N+1 reads, provider-side CRM lookups or internal HTTP chain.
- Respect WGS84 storage versus Web Mercator display limits near poles; never clamp
  persisted data into an invented point. Provide the valid coordinates in the list.

### Acceptance and tests

- Only a Customer's primary address appears as its map marker; secondary addresses
  do not duplicate the Customer. Missing coordinates never block creation.
- Initial Customer-map view and filter changes fit all matching primary-address
  coordinates using server-side bounds; zooming or panning does not repeat that fit.
- Selecting a Geoapify suggestion fills the address draft and coordinates and
  recenters the preview. Nothing is saved until the user submits the existing form.
  Provider failure leaves manual entry usable. Customer and Activity cards open at
  the actual selected records.
- Correction/copy/clear/cancel persist only on explicit Save through existing APIs.
- Changing/deleting an address never alters an Activity's coordinate snapshot.
- Unit/domain/API/SQL tests cover pair atomicity, null/omitted semantics, range,
  precision, poles, antimeridian, zero and invalid/non-finite input encodings.
- Migration tests use preexisting fictional Customers, addresses and Activities;
  assert unchanged business fields and null coordinates after upgrade.
- PostgreSQL queries test viewport edges, outside/unlocated rows, date filters,
  equal-key paging and cursors bound to current filters.
- Authorization tests cover each read/write scope independently, cross-Customer
  address access, inactive/revoked/expired callers and shared Member visibility.
- Concurrent corrections use real parent/Activity ETags: 412 preserves the user's
  draft; missing If-Match yields 428; no overwrite of unrelated changes.
- Frontend tests cover stale viewport/extent responses, bounded pages, fit-once
  behavior, point/numeric editing, accessible suggestion selection and keyboard
  navigation, manual fallback, explicit save, same-Customer copy and accessible list.
- Mock Geoapify HTTP and map tiles in automated tests; no paid or real-address calls.
  Assert suggestion requests contain only address text/country code, no customer
  identifiers/names/notes in provider requests or Referer, and no key in responses.

## 5. Parallel execution, ownership and integration

The branches and worktrees were created after implementation authorization from
the same verified `main`/`origin/main` base (`bb1b7bc`). Main's pre-existing
planning-only changes were preserved. The feature worktrees remain isolated, and
the integration worktree uses its own Compose project and volumes. Automated tests
use Testcontainers and fictional data.

| Role | Exclusive responsibility |
| --- | --- |
| Coordinator | API-first OpenAPI edits/review; shared frontend deep links and creation entry; App routing/navigation/icons/global styles; dependency manifest/lockfile and notices; Program/DI registration; deployment/public tile settings; general documentation; final migration generation/review and integration. |
| Calendar subagent | `feat/mvp-013-shared-calendar`; new Calendar module, new Activities-owned calendar query file, Calendar components/styles and focused unit/integration/contract/frontend tests. No coordinate model or migration edits. |
| Maps subagent | `feat/mvp-014-customer-visit-map`; new Maps module, owning-module map projection files, Customer/Activity coordinate domain/service/DTO/mapping changes, coordinate editor component, Maps components/styles and focused tests. Supplies migration model changes to coordinator. |

Workers are explicitly told they are not alone: do not revert others' work, do not
edit coordinator-owned files, and hand off small patches for shared integration.
Existing query services should remain stable: new owning-module read operations
go in focused files, not a shared generic query framework. The coordinator applies
the Maps UI changes to existing Address/Activity forms after the shared deep link
baseline, avoiding concurrent edits to App/Activities.

### Execution order

1. **Shared preparation:** D1–D4 were approved; the base, branch worktrees, OpenAPI
   operations and coordinate additions were checked before endpoint implementation.
2. **Shared navigation seam:** implement exact Activity opening using validated
   `customerId` and `activityId` query parameters and the existing nested detail GET;
   do not depend on record presence in a timeline page. Define a validated creation
   entry that seeds a local date into the existing form without automatic writes.
3. **Parallel vertical deliveries:** Calendar agent implements calendar read + UI +
   tests; Maps agent implements coordinate rules/read/correction components + tests.
   Each runs focused checks and hands off a complete feature, not an isolated layer.
4. **Coordinator convergence:** wire both routes/forms, compose dependencies and
   deploy settings; generate the sole coordinate migration from the combined model.
   Review contracts, migration, module boundaries and cross-feature regressions.
5. **Integrated verification:** run the Release matrix on the combined worktree,
   resolve the discovered coordinate request integration gap, and prepare one
   isolated Compose QA instance with separate ports and fresh volumes. The QA
   stack remains available for manual testing.
6. **Human review:** leave both `IN_REVIEW`, report evidence and residual risks.
   Commits/publication/PRs/merge require separate explicit authorization. Preserve
   per-increment attribution and reviewable changes; no automatic MVP-015 work.

Steps 2 and the backend portions of step 3 can overlap after contracts are frozen;
the new UI components can develop against the agreed navigation props. Only final
composition, migration generation and combined acceptance need serial execution.
Plan one combined manual review, with calendar/map acceptance reported separately.

## 6. Verification and release evidence

Verification below was executed on the combined QA worktree. Unit and PostgreSQL
suites use fictional data; no real AI provider or map-tile request was made by
automated tests.

| Check | Result |
| --- | --- |
| `dotnet build Dictatia.slnx --no-restore --configuration Release` | Passed, 0 warnings and 0 errors. |
| `dotnet format Dictatia.slnx --verify-no-changes --no-restore` | Passed with no formatting differences. |
| `dotnet test Dictatia.slnx --no-build --no-restore --configuration Release --logger trx` | Passed: 22 contract, 265 unit and 248 PostgreSQL integration tests. Includes mocked Geoapify HTTP, CSRF/scope denials, provider failure/no-key fallback, primary-address-only markers and filtered extents. |
| Runtime OpenAPI parity | Passed within contract and integration suites; Calendar, Maps, address suggestion and primary-address extent operations match their documented shapes. |
| `dotnet ef migrations has-pending-model-changes` | Not run for this extension because `dotnet-ef` is not installed. This change adds no entity or database model changes; no migration was created. Existing PostgreSQL migration/integrity tests passed. |
| Redocly lint of `contracts/openapi/dictatia-v1.yaml` | Passed with 2 pre-existing `allOf` warnings in Commitment merge-patch schemas. |
| `npm run lint` / `npm test -- --run` | Passed: TypeScript check and 250 frontend tests, including accessible address suggestions, manual fallback, map fit-on-filter behavior and existing calendar/map regressions. |
| `npm run build` | Passed. Vite reports a 565.69 kB main JavaScript chunk (155.82 kB gzip), above its 500 kB advisory threshold. |
| `npm audit --audit-level=high` | Reports 5 high-severity findings in the existing Vite/Vitest transitive `picomatch` toolchain. A dry-run fix cannot resolve the Vite/Vitest peer ranges without changing dependency versions; no forced or breaking update was applied. |
| .NET package vulnerability query | Not verified: the NuGet advisory endpoint failed SSL authentication in this environment. |
| Compose | `config --quiet`, isolated `up --build --wait`, API readiness, frontend HTTP 200, runtime OpenAPI paths and applied `Mvp014LocationCoordinates` migration all passed. |

Automated tests use Fake AI providers and mock Geoapify HTTP, map tiles and other
network boundaries; they make no real AI or geocoding calls. The shared QA Compose stack uses a temporary environment file
outside the repository, a unique project/volume set and ports 25173/28180. Its
API is configured for OpenAI AI Jobs and Activity summaries, and its frontend uses
the official HTTPS OpenStreetMap tile URL with visible attribution for interactive
manual testing. No OpenAI calls were made during this implementation. PostgreSQL
is not published to the host. The existing development Compose instance and its
volumes were left untouched.

Manual acceptance can use fictional Customer addresses, visits and Commitments,
Madrid DST fixtures, two concurrent Member sessions, desktop/mobile layouts,
hover/focus previews and touch long-press at `http://localhost:25173`. Full manual
keyboard/focus and handset visual review remain pending. OpenStreetMap requests
are made directly by the browser for the visible map area; they disclose viewer IP
and approximate viewport but contain no CRM record fields. OpenAI is configured
for deliberate manual tests and may incur charges if AI actions are run.
## 7. Residual risks and readiness

- Public map tiles disclose viewer IP and approximate viewport to the configured
  provider. QA uses OpenStreetMap for manual testing; production use still needs
  an operator-selected provider and a policy/capacity review.
- Existing CustomerAddress and Activity rows retain null coordinates until an
  authorized user adds them. Address changes do not move saved Activity points.
- The main frontend chunk exceeds Vite's 500 kB advisory. The five high npm audit
  findings are in the existing Vite/Vitest development dependency chain; a safe
  automatic fix was unavailable under the current peer ranges. The NuGet
  vulnerability feed could not be queried because its SSL authentication failed.
- Manual keyboard/focus and handset visual acceptance remains for human review.
  Automated accessibility and responsive behavior are not a substitute for that
  review.
- Limited consistency between bounded pages requires refresh after concurrent
  mutations; neither feature promises a snapshot across pages.
- Geoapify availability, quota, returned address quality and third-party processing
  terms remain external dependencies. Manual address entry and coordinate correction
  remain available. Bulk geocoding, Activity free-text geocoding, routes, reminders,
  recurrence, external calendar sync, GPS, offline maps, AI enhancements and general
  audit infrastructure remain excluded.

At this implementation checkpoint, the combined API, migration, frontend and
automated tests were ready for human functional review. Both increments were
`IN_REVIEW`.

## 8. Owner acceptance follow-up (2026-11-27)

The owner confirmed Calendar viewing and navigation on mobile and the main
keyboard operations. The owner also confirmed Map viewing and interaction on
mobile and keyboard use of its main controls. Both increments moved to `DONE`
after the final CI checks and squash merge of [PR #29](https://github.com/pabl-eks/dictatia/pull/29).
The [MVP integration closure](MVP-015-BILINGUAL-APP-DEMO-DATA-AND-RELEASE-PLAN.md#integration-closure)
records the commit and validation evidence. Broader accessibility and mobile validation remain part of MVP-015.3.

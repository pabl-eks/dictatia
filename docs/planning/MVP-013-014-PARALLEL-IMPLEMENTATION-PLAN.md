# MVP-013 / MVP-014 — Parallel Implementation Plan

**Status:** `PLANNED — proposal awaiting implementation authorization`
**Prepared:** 2026-11-18
**Scope:** MVP-013 Shared Calendar and MVP-014 Map and Location Correction only
**Baseline inspected:** `main` at `bb1b7bc`, including merged PR #23
**Execution:** one coordinator and two implementation subagents, one per increment

This document records the read-only calendar and map subagent analyses and their
integration plan. No executable code, OpenAPI contract, dependencies or migrations
have been changed. No branches, commits or provider calls are authorized by this
planning task. Both backlog items remain `PLANNED`.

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

Documentation still labels MVP-012.2 through MVP-012.4 `IN_REVIEW` despite human
acceptance and merge. This is tracking debt, not an absent runtime prerequisite;
this plan does not silently change those statuses.

## 2. Decisions proposed for approval

| ID | Recommendation | Impact |
| --- | --- | --- |
| D1 | FullCalendar Standard React v7, month/week/day plus a mobile agenda/list view; browser-local time zone visibly identified. | Adds the standard React package and required Temporal peer dependency, with compatible versions pinned together. MIT notices retained. No Premium, recurrence, drag/resize, ICS or external sync. |
| D2 | Leaflet stable 1.x, packaged locally, without a React wrapper or clustering plugin initially. | Adds Leaflet and matching development types. The official site currently advertises a 2.0 beta; do not adopt a beta for this increment. Preserve BSD notices. |
| D3 | Optional deployment-enabled raster tiles; approve OSM public tiles only for suitable development/small-instance use under their policy. Numeric correction and the record list work with tiles disabled/unavailable. | Browser requests disclose IP/browser and viewed area. Never send Customer names, postal addresses, CRM IDs, private content or credentials to the provider. No geocoding, tile proxy, bulk download, prefetch or offline maps. |
| D4 | Optional coordinates on each CustomerAddress and an independent optional coordinate snapshot on Activity. An explicit user action can copy coordinates from an address of the same Customer into the existing Activity draft. | Additive migration. No Activity-to-address FK, primary-address inference, automatic coordinate propagation or historical relocation. Editing/deleting an address does not move a saved visit. |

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

## 3. MVP-013 — Shared calendar

### User experience

- Add a Calendar route and navigation item; month, week and day views, Today and
  previous/next navigation. Provide a readable agenda alternative on narrow screens.
- Show all Activity types/states by default, past and future, including overdue
  PLANNED Activities. Filter by Customer, type, state and responsible user.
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
- Reuse Activity mutation regressions for CSRF, ETag, idempotent creation and
  dirty/pending navigation. Verify keyboard/focus and mobile behavior manually.

## 4. MVP-014 — Customer/visit map and manual correction

### User experience and location semantics

- Add a Maps route with Customers and Visits layers, bounded viewport loading,
  record list, Customer/group filters and local-date range filters for visits.
- Render Customer address markers per located address; a Customer can have several.
  Render visits only when their own saved Activity coordinates exist and type is VISIT.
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
| `GET /api/v1/maps/customers` | `customers.read`; bounded CustomerAddress markers and public Customer labels. |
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

- Customers/visits with saved coordinates appear; missing coordinates never block
  creation. Customer and Activity cards open at the actual selected records.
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
- Frontend tests cover stale viewport responses, bounded pages, point/numeric
  editing, explicit save, same-Customer copy, provider failure and accessible list.
- Render popup text safely, never inject CRM HTML. Mock tiles/network in tests;
  assert no CRM identifiers/text in third-party URLs or Referer query strings.

## 5. Parallel execution, ownership and integration

Proposed branches/worktrees are created only after implementation authorization,
from the same verified clean base. Keep the main checkout available. Worktrees
must use distinct development ports/Compose projects/volumes if run concurrently;
automated tests use isolated Testcontainers and fictional data.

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

1. **Shared preparation:** approve this plan's D1–D4 and authorize both increments;
   verify baseline/working tree, prepare OpenAPI operations/coordinate additions
   first, allocate worktrees and dependency versions, review permissions/errors.
   Contract is reviewed before any endpoint implementation.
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
5. **Integrated verification:** run the complete release matrix once on the
   combined tree after focused checks; resolve regressions under their owner.
   Optionally prepare a dedicated combined QA branch/worktree if authorized so
   human tests need one running instance instead of branch switching.
6. **Human review:** leave both `IN_REVIEW`, report evidence and residual risks.
   Commits/publication/PRs/merge require separate explicit authorization. Preserve
   per-increment attribution and reviewable changes; no automatic MVP-015 work.

Steps 2 and the backend portions of step 3 can overlap after contracts are frozen;
the new UI components can develop against the agreed navigation props. Only final
composition, migration generation and combined acceptance need serial execution.
Plan one combined manual review, with calendar/map acceptance reported separately.

## 6. Verification and release evidence

Planning verification is limited to repository/source/document review and official
dependency/provider documentation. No implementation tests have been run for this
plan; previous MVP test counts are not evidence for these new increments.

Implementation commands follow the actual CI:

```powershell
dotnet restore Dictatia.slnx
dotnet build Dictatia.slnx --no-restore --configuration Release
dotnet format --verify-no-changes Dictatia.slnx --no-restore
dotnet test Dictatia.slnx --no-build --no-restore --configuration Release --logger trx
npx --yes @redocly/cli@latest lint contracts/openapi/dictatia-v1.yaml
dotnet list src/backend/Dictatia.Api/Dictatia.Api.csproj package --vulnerable --include-transitive
Push-Location src/frontend
npm ci
npm run lint
npm test -- --run
npm run build
npm audit --audit-level=high
Pop-Location
git diff --check
```

Also check runtime OpenAPI parity, EF pending-model changes and additive migration
behavior, production Compose configuration/startup using fictitious secrets, and
tracked/untracked changes for secrets or private data. Consult container-tool
configuration before generating/running container commands. If sandbox Docker
access fails, retry with the user's normal permissions as required by AGENTS;
never describe unexecuted integration tests as passing.

Manual acceptance uses fictional Customer addresses and visits, Madrid DST fixtures,
two concurrent Member sessions, desktop/mobile layouts and keyboard-only access.
Test map provider failure without losing CRM access or unsaved edits. Browser/tile
behavior needs real-browser validation; mocked Vitest rendering is not equivalent.
No paid provider, AI processing or real customer data is needed.

## 7. Residual risks and readiness

- Provider metadata disclosure and public tile availability require D3 acceptance;
  numeric correction and the list remain independent of tile availability.
- Historical records have no coordinates and need explicit human correction.
- Limited consistency between pages requires refresh after concurrent mutations;
  do not advertise a complete transaction snapshot or hide pagination.
- Calendar rendering, dependency bundle size, keyboard/mobile behavior and date
  boundaries require integration validation; preserve the current form workflow.
- Future geocoding, routes, reminders, recurrence, external calendar sync, GPS,
  offline maps, AI enhancements and general audit infrastructure remain excluded.

There is no missing backend infrastructure or AI dependency blocking either
increment. The implementation can proceed in parallel once D1–D4 and the execution
authorization are approved. This planning task creates no branches or runtime changes.

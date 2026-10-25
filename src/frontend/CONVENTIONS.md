# Frontend conventions

## Iconography

`lucide-react` is Dictatia's standard icon library. Shared icon mappings live
in `src/icons.tsx`; add a mapping there before using an icon in a component.
Use the standard navigation rendering (`size={20}` and `strokeWidth={1.75}`)
for sidebar icons. Decorative SVGs must remain `aria-hidden`, while the
containing control provides its accessible name with visible text or
`aria-label`. Do not introduce emoji, Unicode glyphs or a second icon library
for UI icons.

## Searchable selectors

Use `SearchableSelect` for dropdown filters and bounded selectors that need
keyboard and pointer search. Static catalogues are filtered locally with
accent-insensitive matching. Business entities use the same visual control
with a debounced `onQueryChange` provider, bounded server results and
stale-request cancellation; the selected opaque identifier remains separate
from the temporary search text. Do not download an unbounded entity catalogue
solely to implement autocomplete.

All server-backed text searches use the same 300 ms debounce after the last
keystroke and reset pagination when the debounced query is applied. An
implementation may keep the visible query separate from the applied request
query or debounce the list-loading effect directly. A cache hit may render
immediately and revalidate in the background, but it must not change the
query semantics or display stale results for another context. Static local
filters and fixed option selectors do not issue server searches.

## Reference labels

Opaque entity identifiers remain in form state, request URLs and React keys,
but are never rendered as labels. Use `ReferenceLabel` (or
`referenceOption` for `SearchableSelect`) to show a compact loading placeholder
while a customer, activity or user label resolves, followed by a neutral
unavailable fallback after a definitive lookup failure. Retain resolved labels
during background refreshes so cards and forms do not flicker.

## Server-state caching

Use `serverStateCache` for bounded read data that benefits from navigation
reuse. Keys are built with `queryKey(cacheContextKey(userId, role), entity,
parameters)` so entity IDs, filters, sorting, pages and the current security
context remain isolated. The cache is in-memory only; never put CRM data in
localStorage, sessionStorage, IndexedDB or a service worker.

The default behavior is stale-while-revalidate with request deduplication and
bounded retention. Cached data may populate a screen immediately while a
background request refreshes it. Initial errors use the existing error state;
refresh errors retain valid data. Mutations must invalidate affected entity
prefixes. Search results use the same cache with the query, scope and cursor
as key parameters, while forms and ETags remain component state. Never cache
drafts or retry a failed write with a newer ETag. `App` clears the cache when
the authenticated user/security context changes or the session ends.

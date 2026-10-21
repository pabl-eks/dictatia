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

## Reference labels

Opaque entity identifiers remain in form state, request URLs and React keys,
but are never rendered as labels. Use `ReferenceLabel` (or
`referenceOption` for `SearchableSelect`) to show a compact loading placeholder
while a customer, activity or user label resolves, followed by a neutral
unavailable fallback after a definitive lookup failure. Retain resolved labels
during background refreshes so cards and forms do not flicker.

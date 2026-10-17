# Frontend conventions

## Iconography

`lucide-react` is Dictatia's standard icon library. Shared icon mappings live
in `src/icons.tsx`; add a mapping there before using an icon in a component.
Use the standard navigation rendering (`size={20}` and `strokeWidth={1.75}`)
for sidebar icons. Decorative SVGs must remain `aria-hidden`, while the
containing control provides its accessible name with visible text or
`aria-label`. Do not introduce emoji, Unicode glyphs or a second icon library
for UI icons.

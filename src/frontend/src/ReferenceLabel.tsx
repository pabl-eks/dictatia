export type ReferenceOption = { value: string; label: string }

type ReferenceLabelProps = {
  label?: string | null
  loading?: boolean
  loadingLabel: string
  unavailableLabel: string
  className?: string
}

/**
 * Presents an entity reference without ever using its opaque identifier as a
 * user-facing fallback. The loading text keeps the row stable while a label
 * is being resolved and the unavailable text is definitive after a failed
 * lookup.
 */
export function ReferenceLabel({ label, loading = false, loadingLabel, unavailableLabel, className }: ReferenceLabelProps) {
  const text = label || (loading ? loadingLabel : unavailableLabel)
  return <span aria-busy={loading && !label ? true : undefined} className={[className, !label && loading ? 'reference-placeholder' : undefined].filter(Boolean).join(' ') || undefined}>{text}</span>
}

export function referenceOption(value: string, label: string | null | undefined, loading: boolean, loadingLabel: string, unavailableLabel: string): ReferenceOption | undefined {
  if (!value) return undefined
  return { value, label: label || (loading ? loadingLabel : unavailableLabel) }
}

export function referenceText(label: string | null | undefined, loading: boolean, loadingLabel: string, unavailableLabel: string): string {
  return label || (loading ? loadingLabel : unavailableLabel)
}


import { KeyboardEvent, useEffect, useId, useMemo, useRef, useState } from 'react'

export type SearchableSelectOption = { value: string; label: string; disabled?: boolean }

type SearchableSelectProps = {
  label: string
  value: string
  options: SearchableSelectOption[]
  onChange: (value: string) => void
  disabled?: boolean
  required?: boolean
  placeholder?: string
  emptyLabel?: string
  loading?: boolean
  onQueryChange?: (query: string) => void
}

/**
 * Small dependency-free combobox for bounded business selectors. The hidden
 * input keeps native form serialization available while the visible input
 * provides keyboard search and an ARIA listbox relationship.
 */
export function SearchableSelect({ label, value, options, onChange, disabled = false, required = false, placeholder = 'Search options', emptyLabel = 'No matching options.', loading = false, onQueryChange }: SearchableSelectProps) {
  const listboxId = useId()
  const inputRef = useRef<HTMLInputElement>(null)
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(0)
  const selected = options.find(option => option.value === value)
  const filtered = useMemo(() => {
    const normalized = query.trim().toLocaleLowerCase()
    return normalized ? options.filter(option => option.label.toLocaleLowerCase().includes(normalized) || option.value.toLocaleLowerCase().includes(normalized)) : options
  }, [options, query])

  useEffect(() => {
    if (!open) setQuery(selected?.label ?? '')
  }, [open, selected?.label])

  useEffect(() => {
    setActiveIndex(index => Math.min(index, Math.max(0, filtered.length - 1)))
  }, [filtered.length])

  useEffect(() => {
    if (!onQueryChange || !open) return
    const timer = window.setTimeout(() => onQueryChange(query.trim()), 300)
    return () => window.clearTimeout(timer)
  }, [onQueryChange, open, query])

  const choose = (option: SearchableSelectOption | undefined) => {
    if (!option || option.disabled) return
    onChange(option.value)
    setQuery(option.label)
    setOpen(false)
    inputRef.current?.focus()
  }

  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault()
      setOpen(true)
      setActiveIndex(index => Math.min(index + 1, Math.max(0, filtered.length - 1)))
    } else if (event.key === 'ArrowUp') {
      event.preventDefault()
      setOpen(true)
      setActiveIndex(index => Math.max(0, index - 1))
    } else if (event.key === 'Enter') {
      if (open) { event.preventDefault(); choose(filtered[activeIndex]) }
    } else if (event.key === 'Escape') {
      if (open) { event.preventDefault(); setOpen(false); setQuery(selected?.label ?? '') }
    } else if (event.key === 'Home' && open) {
      event.preventDefault(); setActiveIndex(0)
    } else if (event.key === 'End' && open) {
      event.preventDefault(); setActiveIndex(Math.max(0, filtered.length - 1))
    }
  }

  return <div className="searchable-select">
    <label>{label}<input ref={inputRef} role="combobox" aria-label={label} aria-expanded={open} aria-controls={listboxId} aria-autocomplete="list" aria-activedescendant={open && filtered[activeIndex] ? `${listboxId}-option-${activeIndex}` : undefined} required={required && !value} disabled={disabled} placeholder={placeholder} value={query || selected?.label || ''} onFocus={() => { setOpen(true); setQuery('') }} onClick={() => { setOpen(true); setQuery('') }} onChange={event => { const next = event.target.value; setQuery(next); setOpen(true); const exact = options.find(option => option.value === next); if (exact) choose(exact) }} onKeyDown={handleKeyDown} onBlur={() => window.setTimeout(() => setOpen(false), 120)} /></label>
    <input type="hidden" name={label} value={value} readOnly />
    {open && !disabled && <ul id={listboxId} role="listbox" aria-label={`${label} options`} className="searchable-select-options">
      {loading ? <li role="status" className="searchable-select-empty">Loading options…</li> : filtered.length === 0 ? <li role="status" className="searchable-select-empty">{emptyLabel}</li> : filtered.map((option, index) => <li id={`${listboxId}-option-${index}`} role="option" aria-selected={option.value === value} aria-disabled={option.disabled || undefined} key={option.value} className={option.value === value ? 'selected' : ''} onMouseDown={event => event.preventDefault()} onClick={() => choose(option)}>{option.label}</li>)}
    </ul>}
  </div>
}

type SearchableMultiSelectProps = {
  label: string
  values: string[]
  options: SearchableSelectOption[]
  onChange: (values: string[]) => void
  disabled?: boolean
  placeholder?: string
  emptyLabel?: string
  loading?: boolean
  onQueryChange?: (query: string) => void
}

/** Multi-value counterpart used for activity Contact references. */
export function SearchableMultiSelect({ label, values, options, onChange, disabled = false, placeholder = 'Search contacts', emptyLabel = 'No matching contacts.', loading = false, onQueryChange }: SearchableMultiSelectProps) {
  const listboxId = useId()
  const inputRef = useRef<HTMLInputElement>(null)
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(0)
  const filtered = useMemo(() => {
    const normalized = query.trim().toLocaleLowerCase()
    return normalized ? options.filter(option => option.label.toLocaleLowerCase().includes(normalized) || option.value.toLocaleLowerCase().includes(normalized)) : options
  }, [options, query])

  useEffect(() => {
    setActiveIndex(index => Math.min(index, Math.max(0, filtered.length - 1)))
  }, [filtered.length])
  useEffect(() => {
    if (!onQueryChange || !open) return
    const timer = window.setTimeout(() => onQueryChange(query.trim()), 300)
    return () => window.clearTimeout(timer)
  }, [onQueryChange, open, query])

  const toggle = (option: SearchableSelectOption | undefined) => {
    if (!option || option.disabled) return
    onChange(values.includes(option.value) ? values.filter(value => value !== option.value) : [...values, option.value])
  }
  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown') { event.preventDefault(); setOpen(true); setActiveIndex(index => Math.min(index + 1, Math.max(0, filtered.length - 1))) }
    else if (event.key === 'ArrowUp') { event.preventDefault(); setOpen(true); setActiveIndex(index => Math.max(0, index - 1)) }
    else if (event.key === 'Enter' && open) { event.preventDefault(); toggle(filtered[activeIndex]) }
    else if (event.key === 'Escape' && open) { event.preventDefault(); setOpen(false); setQuery('') }
    else if (event.key === 'Home' && open) { event.preventDefault(); setActiveIndex(0) }
    else if (event.key === 'End' && open) { event.preventDefault(); setActiveIndex(Math.max(0, filtered.length - 1)) }
  }

  return <div className="searchable-select searchable-multi-select">
    <label>{label}<input ref={inputRef} role="combobox" aria-label={label} aria-expanded={open} aria-controls={listboxId} aria-autocomplete="list" aria-activedescendant={open && filtered[activeIndex] ? `${listboxId}-option-${activeIndex}` : undefined} disabled={disabled} placeholder={values.length ? `${values.length} selected` : placeholder} value={query} onFocus={() => { setOpen(true); setQuery('') }} onClick={() => { setOpen(true); setQuery('') }} onChange={event => { setQuery(event.target.value); setOpen(true) }} onKeyDown={handleKeyDown} onBlur={() => window.setTimeout(() => setOpen(false), 120)} /></label>
    {values.length > 0 && <button type="button" className="link-button searchable-select-clear" onMouseDown={event => event.preventDefault()} onClick={() => onChange([])} disabled={disabled}>Clear selections</button>}
    {open && !disabled && <ul id={listboxId} role="listbox" aria-label={`${label} options`} aria-multiselectable="true" className="searchable-select-options">
      {loading ? <li role="status" className="searchable-select-empty">Loading options…</li> : filtered.length === 0 ? <li role="status" className="searchable-select-empty">{emptyLabel}</li> : filtered.map((option, index) => <li id={`${listboxId}-option-${index}`} role="option" aria-selected={values.includes(option.value)} aria-disabled={option.disabled || undefined} key={option.value} className={values.includes(option.value) ? 'selected' : ''} onMouseDown={event => event.preventDefault()} onClick={() => toggle(option)}>{option.label}</li>)}
    </ul>}
  </div>
}

import { KeyboardEvent, useEffect, useId, useMemo, useRef, useState } from 'react'
import { useLocalization } from './localization'

export type SearchableSelectOption = { value: string; label: string; disabled?: boolean }

type SearchableSelectProps = {
  label: string
  ariaLabel?: string
  value: string
  options: SearchableSelectOption[]
  selectedOption?: SearchableSelectOption
  onChange: (value: string) => void
  disabled?: boolean
  required?: boolean
  placeholder?: string
  emptyLabel?: string
  loading?: boolean
  error?: string | null
  onQueryChange?: (query: string) => void
  onLoadMore?: () => void
  hasMore?: boolean
}

/**
 * Small dependency-free combobox for bounded business selectors. The hidden
 * input keeps native form serialization available while the visible input
 * provides keyboard search and an ARIA listbox relationship.
 */
export function SearchableSelect({ label, ariaLabel, value, options, selectedOption, onChange, disabled = false, required = false, placeholder, emptyLabel, loading = false, error = null, onQueryChange, onLoadMore, hasMore = false }: SearchableSelectProps) {
  const { phrase } = useLocalization()
  const listboxId = useId()
  const inputRef = useRef<HTMLInputElement>(null)
  const selectedOptionRef = useRef<SearchableSelectOption | undefined>(undefined)
  const [open, setOpen] = useState(false)
  const [searching, setSearching] = useState(false)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(0)
  // An empty value represents an unselected reference. Its option is still
  // available for explicit clearing, but it must never become the editable
  // input value merely because it is the first option in the list.
  const selected = value
    ? options.find(option => option.value === value) ?? (selectedOption?.value === value ? selectedOption : selectedOptionRef.current?.value === value ? selectedOptionRef.current : undefined)
    : undefined
  const inputAriaLabel = ariaLabel ?? label
  const filtered = useMemo(() => {
    const normalized = normalizeSearchText(query)
    return normalized ? options.filter(option => normalizeSearchText(option.label).includes(normalized) || normalizeSearchText(option.value).includes(normalized)) : options
  }, [options, query])

  useEffect(() => {
    if (selected) selectedOptionRef.current = selected
    else if (!value) selectedOptionRef.current = undefined
  }, [selected, value])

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
    setQuery(option.value ? option.label : '')
    setOpen(false)
    setSearching(false)
  }

  const beginSearch = () => {
    setOpen(true)
    setSearching(true)
    setQuery('')
  }

  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault()
      setOpen(true)
      setSearching(true)
      setActiveIndex(index => Math.min(index + 1, Math.max(0, filtered.length - 1)))
    } else if (event.key === 'ArrowUp') {
      event.preventDefault()
      setOpen(true)
      setSearching(true)
      setActiveIndex(index => Math.max(0, index - 1))
    } else if (event.key === 'Enter') {
      if (open) { event.preventDefault(); choose(filtered[activeIndex]) }
    } else if (event.key === 'Escape') {
      if (open) { event.preventDefault(); setOpen(false); setSearching(false); setQuery(selected?.label ?? '') }
    } else if (event.key === 'Home' && open) {
      event.preventDefault(); setActiveIndex(0)
    } else if (event.key === 'End' && open) {
      event.preventDefault(); setActiveIndex(Math.max(0, filtered.length - 1))
    }
  }

  return <div className="searchable-select">
    <label>{label}<input ref={inputRef} role="combobox" aria-label={inputAriaLabel} aria-expanded={open} aria-controls={listboxId} aria-autocomplete="list" aria-activedescendant={open && filtered[activeIndex] ? `${listboxId}-option-${activeIndex}` : undefined} required={required && !value} disabled={disabled} placeholder={placeholder ?? phrase('Search options')} value={searching ? query : selected?.label ?? ''} onFocus={beginSearch} onClick={beginSearch} onChange={event => { const next = event.target.value; setQuery(next); setOpen(true); setSearching(true); const exact = next ? options.find(option => option.value === next) : undefined; if (exact) choose(exact) }} onKeyDown={handleKeyDown} onBlur={() => window.setTimeout(() => { setOpen(false); setSearching(false) }, 120)} /></label>
    <input type="hidden" name={label} value={value} readOnly />
    {open && !disabled && <ul id={listboxId} role="listbox" aria-label={`${inputAriaLabel} ${phrase('options')}`} className="searchable-select-options">
      {loading ? <li role="status" className="searchable-select-empty">{phrase('Loading options…')}</li> : error ? <li role="status" className="searchable-select-empty">{error}</li> : filtered.length === 0 ? <li role="status" className="searchable-select-empty">{emptyLabel ?? phrase('No matching options.')}</li> : filtered.map((option, index) => <li id={`${listboxId}-option-${index}`} role="option" aria-selected={option.value === value} aria-disabled={option.disabled || undefined} key={option.value} className={option.value === value ? 'selected' : ''} onMouseDown={event => event.preventDefault()} onClick={() => choose(option)}>{option.label}</li>)}
      {!loading && !error && hasMore && onLoadMore && <li className="searchable-select-load-more"><button type="button" className="link-button" onMouseDown={event => event.preventDefault()} onClick={onLoadMore}>{phrase('Load more options')}</button></li>}
    </ul>}
  </div>
}

function normalizeSearchText(value: string) {
  return value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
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
export function SearchableMultiSelect({ label, values, options, onChange, disabled = false, placeholder, emptyLabel, loading = false, onQueryChange }: SearchableMultiSelectProps) {
  const { phrase } = useLocalization()
  const listboxId = useId()
  const inputRef = useRef<HTMLInputElement>(null)
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [activeIndex, setActiveIndex] = useState(0)
  const filtered = useMemo(() => {
    const normalized = normalizeSearchText(query)
    return normalized ? options.filter(option => normalizeSearchText(option.label).includes(normalized) || normalizeSearchText(option.value).includes(normalized)) : options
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
    <label>{label}<input ref={inputRef} role="combobox" aria-label={label} aria-expanded={open} aria-controls={listboxId} aria-autocomplete="list" aria-activedescendant={open && filtered[activeIndex] ? `${listboxId}-option-${activeIndex}` : undefined} disabled={disabled} placeholder={values.length ? phrase('{count} selected').replace('{count}', String(values.length)) : placeholder ?? phrase('Search contacts')} value={query} onFocus={() => { setOpen(true); setQuery('') }} onClick={() => { setOpen(true); setQuery('') }} onChange={event => { setQuery(event.target.value); setOpen(true) }} onKeyDown={handleKeyDown} onBlur={() => window.setTimeout(() => setOpen(false), 120)} /></label>
    {values.length > 0 && <button type="button" className="link-button searchable-select-clear" onMouseDown={event => event.preventDefault()} onClick={() => onChange([])} disabled={disabled}>{phrase('Clear selections')}</button>}
    {open && !disabled && <ul id={listboxId} role="listbox" aria-label={`${label} ${phrase('options')}`} aria-multiselectable="true" className="searchable-select-options">
      {loading ? <li role="status" className="searchable-select-empty">{phrase('Loading options…')}</li> : filtered.length === 0 ? <li role="status" className="searchable-select-empty">{emptyLabel ?? phrase('No matching contacts.')}</li> : filtered.map((option, index) => <li id={`${listboxId}-option-${index}`} role="option" aria-selected={values.includes(option.value)} aria-disabled={option.disabled || undefined} key={option.value} className={values.includes(option.value) ? 'selected' : ''} onMouseDown={event => event.preventDefault()} onClick={() => toggle(option)}>{option.label}</li>)}
    </ul>}
  </div>
}

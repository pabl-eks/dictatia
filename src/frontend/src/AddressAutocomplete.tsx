import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react'
import type { CoordinatePair } from './CoordinateEditor'
import { localizedFailureMessage, useLocalization } from './localization'

export type AddressSuggestion = {
  formattedAddress: string
  addressLine1: string
  addressLine2: string | null
  addressLine3: string | null
  postalCode: string | null
  locality: string | null
  province: string | null
  countryCode: string
  coordinates: CoordinatePair
}

type AddressSuggestionList = { items: AddressSuggestion[] }

type AddressAutocompleteProps = {
  value: string
  locality: string
  countryCode: string
  required: boolean
  autoFocus?: boolean
  idPrefix: string
  getCsrfToken: () => Promise<string>
  onTextChange: (value: string) => void
  onSelect: (suggestion: AddressSuggestion) => void
}

export function AddressAutocomplete({
  value,
  locality,
  countryCode,
  required,
  autoFocus = false,
  idPrefix,
  getCsrfToken,
  onTextChange,
  onSelect,
}: AddressAutocompleteProps) {
  const { t, phrase } = useLocalization()
  const generatedId = useId().replaceAll(':', '')
  const listId = `${idPrefix}-${generatedId}-suggestions`
  const [items, setItems] = useState<AddressSuggestion[]>([])
  const [loading, setLoading] = useState(false)
  const [searched, setSearched] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [activeIndex, setActiveIndex] = useState(-1)
  const suppressNextLookup = useRef(false)
  const query = [value.trim(), locality.trim()].filter(Boolean).join(', ')

  useEffect(() => {
    if (suppressNextLookup.current) {
      suppressNextLookup.current = false
      return
    }
    if (query.length < 3 || !/^[A-Z]{2}$/.test(countryCode)) {
      setItems([])
      setLoading(false)
      setSearched(false)
      setError(null)
      return
    }
    if (query.length > 200) {
      setItems([])
      setLoading(false)
      setSearched(true)
      setError(t('error.addressSearchLimit'))
      return
    }

    const controller = new AbortController()
    const timeout = window.setTimeout(() => {
      setLoading(true)
      setError(null)
      setSearched(false)
      void (async () => {
        try {
          const csrfToken = await getCsrfToken()
          const response = await fetch('/api/v1/customers/address-suggestions', {
            method: 'POST',
            credentials: 'include',
            cache: 'no-store',
            signal: controller.signal,
            headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken },
            body: JSON.stringify({ text: query, countryCode }),
          })
          if (!response.ok) throw new Error(t('error.addressSuggestionsUnavailable'))
          const result = await response.json() as AddressSuggestionList
          if (!controller.signal.aborted) {
            setItems(Array.isArray(result.items) ? result.items.slice(0, 5) : [])
            setSearched(true)
            setActiveIndex(-1)
          }
        } catch (reason) {
          if (!controller.signal.aborted) {
            setItems([])
            setSearched(true)
            setError(reason instanceof TypeError ? t('error.addressSuggestionsUnavailable') : localizedFailureMessage(reason, t))
          }
        } finally {
          if (!controller.signal.aborted) setLoading(false)
        }
      })()
    }, 300)

    return () => {
      window.clearTimeout(timeout)
      controller.abort()
    }
  }, [countryCode, getCsrfToken, query])

  const select = (suggestion: AddressSuggestion) => {
    suppressNextLookup.current = true
    setItems([])
    setActiveIndex(-1)
    setError(null)
    onSelect(suggestion)
  }

  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown' && items.length > 0) {
      event.preventDefault()
      setActiveIndex(current => (current + 1) % items.length)
    } else if (event.key === 'ArrowUp' && items.length > 0) {
      event.preventDefault()
      setActiveIndex(current => current <= 0 ? items.length - 1 : current - 1)
    } else if (event.key === 'Enter' && activeIndex >= 0 && items[activeIndex]) {
      event.preventDefault()
      select(items[activeIndex])
    } else if (event.key === 'Escape' && items.length > 0) {
      event.preventDefault()
      setItems([])
      setActiveIndex(-1)
    }
  }

  return <div className="address-autocomplete">
    <label htmlFor={`${idPrefix}-address-line-1`}>{phrase('Address line 1 *')}
      <input
        id={`${idPrefix}-address-line-1`}
        name="addressLine1"
        required={required}
        maxLength={200}
        value={value}
        autoFocus={autoFocus}
        role="combobox"
        aria-autocomplete="list"
        aria-expanded={items.length > 0}
        aria-controls={listId}
        aria-activedescendant={activeIndex >= 0 ? `${listId}-option-${activeIndex}` : undefined}
        onChange={event => onTextChange(event.target.value)}
        onKeyDown={handleKeyDown}
      />
    </label>
    <small className="address-suggestion-attribution">
      {phrase('Address text and country are sent to')} <a href="https://www.geoapify.com/" target="_blank" rel="noreferrer">Geoapify</a> {phrase('for suggestions. You can always enter the address manually.')}
    </small>
    {loading && <span className="field-hint" role="status">{phrase('Searching addresses…')}</span>}
    {error && <span className="field-hint" role="status">{error}</span>}
    {searched && !loading && !error && items.length === 0 && <span className="field-hint" role="status">{phrase('No address suggestions. You can enter the address manually.')}</span>}
    {items.length > 0 && <>
      <ul className="address-suggestions" id={listId} role="listbox" aria-label={phrase('Address suggestions')}>
        {items.map((item, index) => <li key={`${item.coordinates.latitude}:${item.coordinates.longitude}:${item.formattedAddress}`}>
          <button
            id={`${listId}-option-${index}`}
            type="button"
            role="option"
            aria-selected={activeIndex === index}
            onMouseDown={event => event.preventDefault()}
            onClick={() => select(item)}
          >
            <span>{item.formattedAddress}</span>
          </button>
        </li>)}
      </ul>
      <small className="address-suggestion-attribution">© <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noreferrer">OpenStreetMap contributors</a></small>
    </>}
  </div>
}

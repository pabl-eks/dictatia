import { useState } from 'react'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AddressAutocomplete, type AddressSuggestion } from './AddressAutocomplete'

const candidate: AddressSuggestion = {
  formattedAddress: 'Calle de Alcalá 1, Madrid, Spain',
  addressLine1: 'Calle de Alcalá 1',
  addressLine2: null,
  addressLine3: null,
  postalCode: '28014',
  locality: 'Madrid',
  province: 'Madrid',
  countryCode: 'ES',
  coordinates: { latitude: 40.4168, longitude: -3.7038 },
}

function Harness({ onSelect }: { onSelect: (value: AddressSuggestion) => void }) {
  const [value, setValue] = useState('')
  const select = (suggestion: AddressSuggestion) => {
    setValue(suggestion.addressLine1)
    onSelect(suggestion)
  }
  return <AddressAutocomplete
    value={value}
    locality="Madrid"
    countryCode="ES"
    required
    idPrefix="customer-address"
    getCsrfToken={async () => 'fictional-csrf-token'}
    onTextChange={setValue}
    onSelect={select}
  />
}

describe('AddressAutocomplete', () => {
  afterEach(() => {
    cleanup()
    vi.unstubAllGlobals()
  })

  it('sends only debounced address text and country, then fills from an explicit suggestion selection', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ items: [candidate] }), {
      status: 200, headers: { 'Content-Type': 'application/json' },
    }))
    vi.stubGlobal('fetch', fetchMock)
    const onSelect = vi.fn()
    render(<Harness onSelect={onSelect} />)

    fireEvent.change(screen.getByRole('combobox', { name: 'Address line 1 *' }), { target: { value: 'Calle de Alcalá' } })
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1), { timeout: 2_000 })

    const [url, request] = fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe('/api/v1/customers/address-suggestions')
    expect(request.method).toBe('POST')
    expect(request.credentials).toBe('include')
    expect(request.cache).toBe('no-store')
    expect(new Headers(request.headers).get('X-CSRF-TOKEN')).toBe('fictional-csrf-token')
    expect(JSON.parse(String(request.body))).toEqual({ text: 'Calle de Alcalá, Madrid', countryCode: 'ES' })

    fireEvent.click(await screen.findByRole('option', { name: candidate.formattedAddress }))
    expect(onSelect).toHaveBeenCalledWith(candidate)
    expect(screen.getByRole('combobox', { name: 'Address line 1 *' })).toHaveValue(candidate.addressLine1)
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('keeps manual entry available when Geoapify is unavailable', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 503 })))
    render(<Harness onSelect={vi.fn()} />)

    fireEvent.change(screen.getByRole('combobox', { name: 'Address line 1 *' }), { target: { value: 'Gran Vía' } })
    expect(await screen.findByRole('status')).toHaveTextContent('You can enter the address manually.')
    expect(screen.getByRole('combobox', { name: 'Address line 1 *' })).toBeEnabled()
  })
})

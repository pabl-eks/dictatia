import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { MapWorkspace, type MapViewport } from './MapWorkspace'

vi.mock('./MapCanvas', () => ({
  MapCanvas: ({ onBoundsChange, markers, customerFitVersion, customerExtent }: {
    onBoundsChange: (viewport: MapViewport) => void
    markers: Array<{ kind: 'customer'; legalName: string } | { kind: 'visit'; customerLegalName: string }>
    customerFitVersion: number
    customerExtent: { southWest: { latitude: number; longitude: number }; northEast: { latitude: number; longitude: number } } | null
  }) => <div>
    <output data-testid="map-markers">{markers.map(marker => marker.kind === 'customer' ? marker.legalName : marker.customerLegalName).join(', ')}</output>
    <output data-testid="map-fit-version">{customerFitVersion}</output>
    <output data-testid="map-extent">{customerExtent ? JSON.stringify(customerExtent) : 'none'}</output>
    <button type="button" onClick={() => onBoundsChange({ west: -10, south: 35, east: 5, north: 45 })}>Change map viewport</button>
  </div>,
}))

describe('MapWorkspace', () => {
  afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals() })

  it('loads a bounded page and opens the exact selected Customer', async () => {
    const openCustomer = vi.fn()
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers?')) return jsonResponse({
        items: [{ addressId: 'address-1', customerId: 'customer-1', legalName: 'Fictional Tools Ltd', tradeName: null, coordinates: { latitude: 40.4, longitude: -3.7 } }],
        nextCursor: null,
        hasMore: false,
      })
      if (url.includes('/api/v1/commercial-groups?')) return jsonResponse({ items: [] })
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={openCustomer} onOpenActivity={vi.fn()} />)

    const openButton = await screen.findByRole('button', { name: 'Open customer' })
    expect(openButton.closest('li')).toHaveTextContent('Fictional Tools Ltd')
    fireEvent.click(openButton)
    expect(openCustomer).toHaveBeenCalledWith('customer-1')

    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('limit=100'), expect.objectContaining({ cache: 'no-store' })))
    const mapRequest = fetchMock.mock.calls.find(([input]) => String(input).includes('/api/v1/maps/customers?'))
    expect(String(mapRequest?.[0])).toContain('west=-180')
    expect(String(mapRequest?.[0])).toContain('isActive=true')
  })

  it('shows customer search results in the map filter overlay', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/customers?q=')) return jsonResponse({ items: [{ id: 'customer-search', legalName: 'Demo Customer', tradeName: null }] })
      if (url.includes('/api/v1/maps/customers?')) return jsonResponse({ items: [], nextCursor: null, hasMore: false })
      if (url.includes('/api/v1/commercial-groups?')) return jsonResponse({ items: [] })
      throw new Error(`Unexpected request ${url}`)
    }))
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)

    const customerSearch = screen.getByRole('combobox', { name: 'Customer' })
    fireEvent.focus(customerSearch)
    fireEvent.change(customerSearch, { target: { value: 'demo' } })

    const option = await screen.findByRole('option', { name: 'Demo Customer' })
    expect(option.closest('.maps-filters')).toBeInTheDocument()
    expect(screen.getByRole('listbox')).toBeVisible()
  })

  it('refreshes map results when the viewport changes and can switch to visit dates', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers?')) return jsonResponse({ items: [], nextCursor: null, hasMore: false })
      if (url.includes('/api/v1/maps/visits?')) return jsonResponse({ items: [], nextCursor: null, hasMore: false })
      if (url.includes('/api/v1/commercial-groups?')) return jsonResponse({ items: [] })
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)

    fireEvent.click(screen.getByRole('button', { name: 'Change map viewport' }))
    await waitFor(() => expect(fetchMock.mock.calls.some(([input]) => String(input).includes('west=-10'))).toBe(true))
    fireEvent.click(screen.getByRole('button', { name: 'Visits' }))
    await waitFor(() => expect(fetchMock.mock.calls.some(([input]) => String(input).includes('/api/v1/maps/visits?'))).toBe(true))
    const visitRequest = fetchMock.mock.calls.find(([input]) => String(input).includes('/api/v1/maps/visits?'))
    expect(String(visitRequest?.[0])).toContain('fromUtc=')
    expect(String(visitRequest?.[0])).toContain('toUtc=')
    expect(screen.getByLabelText('From (local date)')).toBeInTheDocument()
  })

  it('keeps current markers visible while a changed viewport is loading', async () => {
    let resolveViewportRequest: ((response: Response) => void) | undefined
    const existingAddress = { addressId: 'address-1', customerId: 'customer-1', legalName: 'Existing Tools', tradeName: null, coordinates: { latitude: 40.4, longitude: -3.7 } }
    const nextAddress = { addressId: 'address-2', customerId: 'customer-2', legalName: 'Next Tools', tradeName: null, coordinates: { latitude: 41.4, longitude: -4.7 } }
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers?')) {
        if (url.includes('west=-10')) return new Promise<Response>(resolve => { resolveViewportRequest = resolve })
        return Promise.resolve(jsonResponse({ items: [existingAddress], nextCursor: null, hasMore: false }))
      }
      if (url.includes('/api/v1/commercial-groups?')) return Promise.resolve(jsonResponse({ items: [] }))
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)

    const existingButton = await screen.findByRole('button', { name: 'Open customer' })
    expect(existingButton.closest('li')).toHaveTextContent('Existing Tools')
    expect(screen.getByTestId('map-markers')).toHaveTextContent('Existing Tools')
    fireEvent.click(screen.getByRole('button', { name: 'Change map viewport' }))
    await waitFor(() => expect(resolveViewportRequest).toBeTypeOf('function'))

    expect(screen.getByText('Updating visible records…')).toBeInTheDocument()
    expect(existingButton.closest('li')).toHaveTextContent('Existing Tools')
    expect(screen.getByTestId('map-markers')).toHaveTextContent('Existing Tools')

    resolveViewportRequest?.(jsonResponse({ items: [nextAddress], nextCursor: null, hasMore: false }))
    await waitFor(() => expect(screen.getByTestId('map-markers')).toHaveTextContent('Next Tools'))
    const nextButton = screen.getByRole('button', { name: 'Open customer' })
    expect(nextButton.closest('li')).toHaveTextContent('Next Tools')
    expect(screen.getByTestId('map-markers')).toHaveTextContent('Next Tools')
  })

  it('does not issue another request when the viewport bounds are unchanged', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers?')) return jsonResponse({ items: [], nextCursor: null, hasMore: false })
      if (url.includes('/api/v1/commercial-groups?')) return jsonResponse({ items: [] })
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)
    const mapRequestCount = () => fetchMock.mock.calls.filter(([input]) => String(input).includes('/api/v1/maps/customers?')).length

    await waitFor(() => expect(mapRequestCount()).toBe(1))
    fireEvent.click(screen.getByRole('button', { name: 'Change map viewport' }))
    await waitFor(() => expect(mapRequestCount()).toBe(2))
    fireEvent.click(screen.getByRole('button', { name: 'Change map viewport' }))

    expect(mapRequestCount()).toBe(2)
  })

  it('loads the filtered primary-address extent once and refits after filters, not zoom changes', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers/extent?')) return jsonResponse({ bounds: {
        southWest: { latitude: 40.3, longitude: -3.9 },
        northEast: { latitude: 40.5, longitude: -3.6 },
      } })
      if (url.includes('/api/v1/maps/customers?')) return jsonResponse({ items: [], nextCursor: null, hasMore: false })
      if (url.includes('/api/v1/commercial-groups?')) return jsonResponse({ items: [] })
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)

    await waitFor(() => expect(screen.getByTestId('map-fit-version')).toHaveTextContent('1'))
    expect(screen.getByTestId('map-extent')).toHaveTextContent('40.3')
    const extentRequestCount = () => fetchMock.mock.calls.filter(([input]) => String(input).includes('/api/v1/maps/customers/extent?')).length
    expect(extentRequestCount()).toBe(1)

    fireEvent.click(screen.getByRole('button', { name: 'Change map viewport' }))
    await waitFor(() => expect(fetchMock.mock.calls.some(([input]) => String(input).includes('west=-10'))).toBe(true))
    expect(extentRequestCount()).toBe(1)

    fireEvent.change(screen.getByLabelText('Customer state'), { target: { value: 'false' } })
    await waitFor(() => expect(screen.getByTestId('map-fit-version')).toHaveTextContent('2'))
    expect(extentRequestCount()).toBe(2)
    const lastExtentRequest = String(fetchMock.mock.calls.filter(([input]) => String(input).includes('/api/v1/maps/customers/extent?')).at(-1)?.[0])
    expect(lastExtentRequest).toContain('isActive=false')
  })

  it('clears old markers while a different filter is loading', async () => {
    let resolveFilteredRequest: ((response: Response) => void) | undefined
    const existingAddress = { addressId: 'address-1', customerId: 'customer-1', legalName: 'Existing Tools', tradeName: null, coordinates: { latitude: 40.4, longitude: -3.7 } }
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input)
      if (url.includes('/api/v1/maps/customers?')) {
        if (url.includes('isActive=false')) return new Promise<Response>(resolve => { resolveFilteredRequest = resolve })
        return Promise.resolve(jsonResponse({ items: [existingAddress], nextCursor: null, hasMore: false }))
      }
      if (url.includes('/api/v1/commercial-groups?')) return Promise.resolve(jsonResponse({ items: [] }))
      throw new Error(`Unexpected request ${url}`)
    })
    vi.stubGlobal('fetch', fetchMock)
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)
    await screen.findByRole('button', { name: 'Open customer' })

    fireEvent.change(screen.getByLabelText('Customer state'), { target: { value: 'false' } })
    await waitFor(() => expect(resolveFilteredRequest).toBeTypeOf('function'))

    expect(screen.queryByRole('button', { name: 'Open customer' })).not.toBeInTheDocument()
    expect(screen.getByTestId('map-markers')).toBeEmptyDOMElement()
    resolveFilteredRequest?.(jsonResponse({ items: [], nextCursor: null, hasMore: false }))
    expect(await screen.findByText(/No located records are visible/)).toBeInTheDocument()
  })

  it('explains that missing coordinates do not remove records from normal lists', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => String(input).includes('/commercial-groups')
      ? jsonResponse({ items: [] })
      : jsonResponse({ items: [], nextCursor: null, hasMore: false })))
    render(<MapWorkspace tileLayerUrl={null} tileAttribution={null} onOpenCustomer={vi.fn()} onOpenActivity={vi.fn()} />)
    expect(await screen.findByText(/Records without coordinates remain available/)).toBeInTheDocument()
  })
})

function jsonResponse(value: unknown) {
  return { ok: true, status: 200, json: async () => value } as Response
}

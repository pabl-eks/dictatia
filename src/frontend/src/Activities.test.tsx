import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ActivityTimelinePage } from './Activities'

const customerId = '00000000-0000-0000-0000-000000000911'
const activityId = '00000000-0000-0000-0000-000000000912'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('Activity deep links and calendar date seeds', () => {
  const selectedActivity = {
    id: activityId,
    customerId,
    title: 'Activity outside the first timeline page',
    type: 'VISIT',
    status: 'COMPLETED',
    startsAtUtc: '2026-10-15T10:00:00Z',
    endsAtUtc: '2026-10-15T11:00:00Z',
    location: null,
    notes: 'Loaded through the nested detail endpoint.',
    summary: null,
    responsibleUserId: null,
    responsibleUserDisplayName: null,
    contactIds: [],
    createdAtUtc: '2026-10-15T11:00:00Z',
    updatedAtUtc: '2026-10-15T11:00:00Z',
    createdByUserId: null,
    createdByIntegrationId: null,
    updatedByUserId: null,
    updatedByIntegrationId: null,
  }

  it('loads and opens the exact Activity by Customer and Activity IDs without relying on a timeline page', async () => {
    const requestedPaths: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      requestedPaths.push(path)
      if (path === '/api/v1/customers/' + customerId + '/activities/' + activityId) {
        return new Response(JSON.stringify(selectedActivity), { status: 200, headers: { ETag: '"activity-v1"' } })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    render(<ActivityTimelinePage scope="global" currentUserId="member" directActivity={{ customerId, activityId }} readProblem={async response => 'Request failed (' + response.status + ').'} onEditingChange={vi.fn()} />)

    expect(await screen.findByRole('heading', { name: 'Selected Activity' })).toBeInTheDocument()
    expect(await screen.findByRole('button', { name: /Activity outside the first timeline page/ })).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByText('Loaded through the nested detail endpoint.')).toBeInTheDocument()
    expect(requestedPaths).toContain('/api/v1/customers/' + customerId + '/activities/' + activityId)
    expect(screen.queryByText(/No upcoming activities/)).toBeInTheDocument()
  })

  it('requires explicit time confirmation for a month-view date-only seed', async () => {
    const csrfRequests = vi.fn()
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/auth/csrf') { csrfRequests(); return new Response(JSON.stringify({ token: 'csrf' }), { status: 200 }) }
      throw new Error('Unexpected request: ' + path)
    })

    render(<ActivityTimelinePage scope="global" currentUserId="member" creationSeed={{ localDate: '2026-11-18' }} readProblem={async response => 'Request failed (' + response.status + ').'} onEditingChange={vi.fn()} />)

    const start = await screen.findByLabelText('Starts *') as HTMLInputElement
    expect(start.value.startsWith('2026-11-18T')).toBe(true)
    expect(screen.getByText(/Confirm or change the displayed time/)).toBeInTheDocument()
    fireEvent.submit(document.querySelector('form.activity-form')!)
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose or confirm the start time')
    expect(csrfRequests).not.toHaveBeenCalled()
  })

  it('copies coordinates only from the selected Customer and blocks an incomplete coordinate pair', async () => {
    const addressId = '00000000-0000-0000-0000-000000000913'
    const customerDetail = {
      id: customerId,
      legalName: 'Fictional Customer',
      addresses: [{ id: addressId, customerId, label: 'Main office', addressLine1: 'Fictional street', locality: 'Madrid', coordinates: { latitude: 40.4168, longitude: -3.7038 } }],
    }
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      requests.push(path)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customerDetail), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`)) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    render(<ActivityTimelinePage scope="customer" customerId={customerId} customerName="Fictional Customer" currentUserId="member" readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)

    await screen.getByRole('button', { name: 'New activity' }).click()
    const copyCoordinates = await screen.findByRole('combobox', { name: "Copy coordinates from this Customer's address" })
    fireEvent.click(copyCoordinates)
    const addressOption = await screen.findByRole('option', { name: /Main office.*Fictional street.*Madrid/ })
    fireEvent.click(addressOption)
    await waitFor(() => expect(screen.getByLabelText('Latitude')).toHaveValue(40.4168))
    expect(screen.getByLabelText('Longitude')).toHaveValue(-3.7038)

    fireEvent.change(screen.getByLabelText('Latitude'), { target: { value: '91' } })
    const form = document.querySelector<HTMLFormElement>('form.activity-form')!
    fireEvent.submit(form)
    expect(within(form).getAllByRole('alert').some(alert => alert.textContent?.includes('Enter both valid latitude and longitude'))).toBe(true)
    expect(requests).not.toContain('/api/v1/auth/csrf')
  })
})

describe('ActivityTimelinePage reference labels', () => {
  it('renders the activity immediately with a customer placeholder until the label resolves', async () => {
    let resolveCustomer!: (response: Response) => void
    const activity = {
      id: activityId,
      customerId,
      title: 'Renewal visit',
      type: 'VISIT',
      status: 'PLANNED',
      startsAtUtc: '2099-01-02T10:00:00Z',
      endsAtUtc: null,
      location: null,
      notes: null,
      summary: null,
      responsibleUserId: null,
      responsibleUserDisplayName: null,
      contactIds: [],
      createdAtUtc: '2026-01-01T00:00:00Z',
      updatedAtUtc: '2026-01-01T00:00:00Z',
      createdByUserId: null,
      createdByIntegrationId: null,
      updatedByUserId: null,
      updatedByIntegrationId: null,
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/customers?')) return new Promise<Response>(resolve => { resolveCustomer = resolve })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(`http://localhost${path}`).searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      }
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<ActivityTimelinePage scope="global" currentUserId="member" readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)

    expect(await screen.findByText('Loading customer…')).toBeInTheDocument()
    expect(screen.getByText('Renewal visit')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(customerId)

    await waitFor(() => expect(resolveCustomer).toBeTypeOf('function'))
    resolveCustomer(new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme', tradeName: null }], total: 1 }), { status: 200 }))
    await waitFor(() => expect(screen.getByText('Acme')).toBeInTheDocument())
    expect(document.body).not.toHaveTextContent(customerId)
  })

  it('uses neutral labels when customer or contact references are unavailable', async () => {
    const contactId = '00000000-0000-0000-0000-000000000913'
    const activity = {
      id: activityId,
      customerId,
      title: 'Unavailable-reference activity',
      type: 'VISIT',
      status: 'PLANNED',
      startsAtUtc: '2099-01-02T10:00:00Z',
      endsAtUtc: null,
      location: null,
      notes: null,
      summary: null,
      responsibleUserId: null,
      responsibleUserDisplayName: null,
      contactIds: [contactId],
      createdAtUtc: '2026-01-01T00:00:00Z',
      updatedAtUtc: '2026-01-01T00:00:00Z',
      createdByUserId: null,
      createdByIntegrationId: null,
      updatedByUserId: null,
      updatedByIntegrationId: null,
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/customers?')) return new Response(null, { status: 403 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(`http://localhost${path}`).searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      }
      if (path === `/api/v1/customers/${customerId}/contacts`) return new Response(null, { status: 404 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<ActivityTimelinePage scope="global" currentUserId="member" readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)

    expect(await screen.findByText('Unavailable customer')).toBeInTheDocument()
    await waitFor(() => expect(document.body).toHaveTextContent('Unknown contact'))
    expect(document.body).not.toHaveTextContent(customerId)
    expect(document.body).not.toHaveTextContent(contactId)
  })
})

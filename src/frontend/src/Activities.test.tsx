import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ActivityTimelinePage } from './Activities'
import { LanguageSelector, LocalizationProvider } from './localization'
import { parseActivityRoute } from './activityNavigation'

const customerId = '00000000-0000-0000-0000-000000000911'
const activityId = '00000000-0000-0000-0000-000000000912'

afterEach(() => {
  cleanup()
  window.localStorage.removeItem('dictatia.preferredLanguage')
  vi.restoreAllMocks()
})

describe('Activity deep links and calendar date seeds', () => {
  it('localizes an invalid Activity link without changing its semantics', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/activities?')) return Response.json({ items: [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false })
      return Response.json({ items: [], total: 0 })
    })
    const route = parseActivityRoute('newActivityTime=10%3A30')
    render(<LocalizationProvider><LanguageSelector /><ActivityTimelinePage scope="global" currentUserId="member" navigationError={route.error} readProblem={async () => 'Request failed.'} onEditingChange={vi.fn()} /></LocalizationProvider>)

    expect(await screen.findByText('A start time requires a selected local date.')).toHaveAttribute('role', 'alert')
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(screen.getByText('Para indicar una hora de inicio, selecciona primero una fecha local.')).toHaveAttribute('role', 'alert')
    expect(route.creation).toBeNull()
  })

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

describe('Activity deletion dependency check', () => {
  const activity = {
    id: activityId,
    customerId,
    title: 'Activity with linked commitment',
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

  function mockActivityRequests(commitmentsResponse: () => Promise<Response>) {
    const requests: Array<{ path: string; method: string }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      requests.push({ path, method: init?.method ?? 'GET' })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}`) return new Response(JSON.stringify(activity), { status: 200, headers: { ETag: '"activity-v1"' } })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(`http://localhost${path}`).searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      }
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/commitments?')) {
        const query = new URL(`http://localhost${path}`).searchParams
        if (query.get('pageSize') === '1') return commitmentsResponse()
        return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })
    return requests
  }

  async function openDeleteDialog() {
    render(<ActivityTimelinePage scope="global" currentUserId="member" directActivity={{ customerId, activityId }} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Delete activity' }))
    return await screen.findByRole('dialog', { name: 'Delete activity?' })
  }

  it('blocks deletion and explains that linked commitments must be removed first', async () => {
    const requests = mockActivityRequests(async () => new Response(JSON.stringify({ items: [{ id: 'commitment-1' }], page: 1, pageSize: 1, total: 1 }), { status: 200 }))
    const dialog = await openDeleteDialog()

    expect(await within(dialog).findByRole('alert')).toHaveTextContent('This activity still has associated commitments. Remove them before deleting the activity.')
    expect(within(dialog).getByText(/remove its associated commitments/i)).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Delete activity' })).toBeDisabled()
    expect(requests.some(request => request.method === 'DELETE')).toBe(false)
    const check = requests.find(request => request.path.startsWith('/api/v1/commitments?') && new URL(`http://localhost${request.path}`).searchParams.get('pageSize') === '1')
    expect(check).toBeDefined()
    expect(new URL(`http://localhost${check!.path}`).searchParams.get('activityId')).toBe(activityId)
  })

  it('keeps confirmation disabled until the dependency check proves there are none', async () => {
    let resolveCheck!: (response: Response) => void
    mockActivityRequests(() => new Promise<Response>(resolve => { resolveCheck = resolve }))
    const dialog = await openDeleteDialog()
    const confirm = within(dialog).getByRole('button', { name: /Checking associated commitments|Delete activity/ })

    expect(confirm).toBeDisabled()
    expect(within(dialog).getByRole('status')).toHaveTextContent('Checking associated commitments')
    resolveCheck(new Response(JSON.stringify({ items: [], page: 1, pageSize: 1, total: 0 }), { status: 200 }))
    await waitFor(() => expect(confirm).toBeEnabled())
  })

  it('keeps deletion blocked when associated commitments cannot be checked', async () => {
    mockActivityRequests(async () => new Response(null, { status: 503 }))
    const dialog = await openDeleteDialog()

    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Request failed (503).')
    expect(within(dialog).getByRole('button', { name: 'Delete activity' })).toBeDisabled()
  })
})

describe('Commitment deletion from an Activity', () => {
  const activity = {
    id: activityId,
    customerId,
    title: 'Activity with cancelled commitment',
    type: 'VISIT',
    status: 'COMPLETED',
    startsAtUtc: '2026-11-07T10:00:00Z',
    endsAtUtc: '2026-11-07T11:00:00Z',
    location: null,
    notes: null,
    summary: null,
    responsibleUserId: null,
    responsibleUserDisplayName: null,
    contactIds: [],
    createdAtUtc: '2026-11-07T11:00:00Z',
    updatedAtUtc: '2026-11-07T11:00:00Z',
    createdByUserId: null,
    createdByIntegrationId: null,
    updatedByUserId: null,
    updatedByIntegrationId: null,
  }
  const commitment = {
    id: '00000000-0000-0000-0000-000000000914',
    description: 'Cancelled follow-up that can be removed',
    category: 'FOLLOW_UP',
    status: 'CANCELLED',
    assignedUserId: 'admin',
    assignedUserDisplayName: 'Administrator',
    dueDate: '2026-11-20',
    activityId,
    customerId,
    createdAtUtc: '2026-11-07T11:00:00Z',
    updatedAtUtc: '2026-11-08T11:00:00Z',
    createdByUserId: 'admin',
    createdByIntegrationId: null,
    updatedByUserId: 'admin',
    updatedByIntegrationId: null,
  }

  function mockRequests(refreshCommitments?: () => Promise<Response>) {
    const requests: Array<{ path: string; method: string; headers?: Headers }> = []
    let commitmentListLoads = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? 'GET'
      requests.push({ path, method, headers: new Headers(init?.headers) })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}`) return new Response(JSON.stringify(activity), { status: 200, headers: { ETag: '"activity-v1"' } })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(`http://localhost${path}`).searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'history' ? [activity] : [], nextCursor: null, timelineReference: 'timeline-1', hasMore: false }), { status: 200 })
      }
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/commitments?')) {
        commitmentListLoads += 1
        if (commitmentListLoads > 1 && refreshCommitments) return refreshCommitments()
        const items = commitmentListLoads === 1 ? [commitment] : []
        return new Response(JSON.stringify({ items, page: 1, pageSize: 10, total: items.length }), { status: 200 })
      }
      if (path === `/api/v1/commitments/${commitment.id}` && method === 'GET') return new Response(JSON.stringify(commitment), { status: 200, headers: { ETag: '"commitment-v1"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/commitments/${commitment.id}` && method === 'DELETE') return new Response(null, { status: 204 })
      throw new Error(`Unexpected request: ${method} ${path}`)
    })
    return requests
  }

  async function expandActivity() {
    expect(await screen.findByText(commitment.description)).toBeInTheDocument()
  }

  it('lets an Admin delete a cancelled commitment in the Activity details', async () => {
    let completeRefresh!: (response: Response) => void
    const requests = mockRequests(() => new Promise<Response>(resolve => { completeRefresh = resolve }))
    render(<ActivityTimelinePage scope="global" currentUserId="admin" role="ADMIN" directActivity={{ customerId, activityId }} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)
    await expandActivity()

    fireEvent.click(screen.getByRole('button', { name: 'Delete commitment' }))
    const dialog = await screen.findByRole('dialog', { name: 'Delete commitment?' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete commitment' }))

    await waitFor(() => expect(requests.some(request => request.method === 'DELETE' && request.path === `/api/v1/commitments/${commitment.id}`)).toBe(true))
    expect(requests.find(request => request.method === 'DELETE')?.headers?.get('If-Match')).toBe('"commitment-v1"')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Delete commitment?' })).not.toBeInTheDocument())
    expect(screen.queryByText(commitment.description)).not.toBeInTheDocument()
    completeRefresh(new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 }))
    await waitFor(() => expect(screen.queryByText(commitment.description)).not.toBeInTheDocument())
  })

  it('does not expose commitment deletion to a Member', async () => {
    mockRequests()
    render(<ActivityTimelinePage scope="global" currentUserId="member" role="MEMBER" directActivity={{ customerId, activityId }} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} />)
    await expandActivity()

    expect(screen.queryByRole('button', { name: 'Delete commitment' })).not.toBeInTheDocument()
  })
})

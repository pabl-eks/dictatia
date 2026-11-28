import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { CommitmentsWorkspace, commitmentIsOverdue } from './CommitmentsWorkspace'

const customerId = '00000000-0000-0000-0000-000000000201'
const activityId = '00000000-0000-0000-0000-000000000202'
const userId = '00000000-0000-0000-0000-000000000203'
const commitmentId = '00000000-0000-0000-0000-000000000204'

function commitment(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    id: commitmentId, description: 'Call customer', category: 'TASK', status: 'OPEN', assignedUserId: userId,
    assignedUserDisplayName: 'Member', dueDate: '2026-10-18', activityId: null, customerId: null,
    createdAtUtc: '2026-10-18T10:00:00Z', updatedAtUtc: '2026-10-18T10:00:00Z',
    createdByUserId: userId, createdByIntegrationId: null, updatedByUserId: userId, updatedByIntegrationId: null,
    ...overrides,
  }
}

function renderWorkspace(role: 'ADMIN' | 'MEMBER' = 'MEMBER') {
  return render(<CommitmentsWorkspace currentUserId={userId} role={role} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} onOperationPendingChange={vi.fn()} navigate={vi.fn(() => true)} />)
}

function baseFetch(list: unknown[] = [], total = list.length) {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = String(input)
    if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: list, page: Number(new URL(`http://localhost${path}`).searchParams.get('page')), pageSize: 10, total }), { status: 200 })
    if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [{ id: activityId, title: 'Renewal visit', customerId }] }), { status: 200 })
    if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [{ id: userId, displayName: 'Member', email: 'member@example.com' }] }), { status: 200 })
    if (path.startsWith('/api/v1/customers/')) return new Response(JSON.stringify({ id: customerId, legalName: 'Acme', tradeName: null }), { status: 200 })
    throw new Error(`Unexpected request: ${path}`)
  })
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('CommitmentsWorkspace', () => {
  it.each([403, 404])('shows the same unavailable message for a direct record with status %s', async status => {
    const fetcher = baseFetch()
    const original = fetcher.getMockImplementation()!
    fetcher.mockImplementation(async (input, init) => String(input) === '/api/v1/commitments/' + commitmentId
      ? new Response('sensitive detail', { status }) : original(input, init))
    render(<CommitmentsWorkspace currentUserId={userId} directCommitmentId={commitmentId}
      readProblem={async () => 'sensitive detail'} onEditingChange={vi.fn()} onOperationPendingChange={vi.fn()} navigate={vi.fn(() => true)} />)
    expect(await screen.findByText('This record is no longer available.')).toBeInTheDocument()
    expect(screen.queryByText('sensitive detail')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'New commitment' })).toBeEnabled()
  })

  it('does not flash customer or activity UUIDs while commitment references resolve', async () => {
    const customerReferenceResolvers: Array<(response: Response) => void> = []
    const activityReferenceResolvers: Array<(response: Response) => void> = []
    const withReferences = commitment({ customerId, activityId, assignedUserDisplayName: null })

    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [withReferences], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Promise<Response>(resolve => customerReferenceResolvers.push(resolve))
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}`) return new Promise<Response>(resolve => activityReferenceResolvers.push(resolve))
      throw new Error(`Unexpected request: ${path}`)
    })

    renderWorkspace()

    expect(await screen.findByText('Loading customer…')).toBeInTheDocument()
    expect(screen.getByText('Loading activity…')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(customerId)
    expect(document.body).not.toHaveTextContent(activityId)
    expect(document.body).toHaveTextContent('Call customer')

    await waitFor(() => expect(customerReferenceResolvers.length).toBeGreaterThan(0))
    customerReferenceResolvers.forEach(resolve => resolve(new Response(JSON.stringify({ id: customerId, legalName: 'Acme', tradeName: null }), { status: 200 })))
    await waitFor(() => expect(screen.getByText('Acme')).toBeInTheDocument())
    await waitFor(() => expect(activityReferenceResolvers.length).toBeGreaterThan(0))
    expect(document.body).not.toHaveTextContent(activityId)

    activityReferenceResolvers.forEach(resolve => resolve(new Response(JSON.stringify({ id: activityId, title: 'Renewal visit', customerId }), { status: 200 })))
    await waitFor(() => expect(screen.getByText('Renewal visit')).toBeInTheDocument())
    expect(document.body).not.toHaveTextContent(customerId)
    expect(document.body).not.toHaveTextContent(activityId)
  })

  it('shows neutral fallbacks when commitment references are unavailable', async () => {
    const withReferences = commitment({ customerId, activityId, assignedUserDisplayName: null })
    const activityReferenceResolvers: Array<(response: Response) => void> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [withReferences], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(null, { status: 403 })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}`) return new Promise<Response>(resolve => activityReferenceResolvers.push(resolve))
      throw new Error(`Unexpected request: ${path}`)
    })

    renderWorkspace()

    expect(await screen.findByText('Unavailable customer')).toBeInTheDocument()
    expect(screen.queryByText('Loading customer…')).not.toBeInTheDocument()
    expect(screen.getByText('Loading activity…')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(customerId)
    expect(document.body).not.toHaveTextContent(activityId)
    await waitFor(() => expect(activityReferenceResolvers.length).toBeGreaterThan(0))
    activityReferenceResolvers.forEach(resolve => resolve(new Response(null, { status: 404 })))
    expect(await screen.findByText('Unavailable activity')).toBeInTheDocument()
    expect(screen.getByText('Unknown user')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(customerId)
    expect(document.body).not.toHaveTextContent(activityId)
  })

  it('uses server pagination and keeps filters in the request', async () => {
    const requests: string[] = []
    const fetchMock = baseFetch([commitment()], 21)
    fetchMock.mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) { requests.push(path); const page = Number(new URL(`http://localhost${path}`).searchParams.get('page')); return new Response(JSON.stringify({ items: [commitment({ id: `${commitmentId}-${page}` })], page, pageSize: 10, total: 21 }), { status: 200 }) }
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })
    renderWorkspace()
    await screen.findByText('Call customer')
    expect(screen.getByRole('button', { name: 'Previous' })).toBeDisabled()
    await screen.getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(requests.some(path => path.includes('page=2'))).toBe(true))
    const status = screen.getByRole('combobox', { name: 'Filter commitments by status' })
    await status.click()
    await within(screen.getByRole('listbox', { name: 'Filter commitments by status options' })).getByRole('option', { name: 'Open' }).click()
    await waitFor(() => expect(requests.some(path => path.includes('status=OPEN') && path.includes('page=1'))).toBe(true))
  })

  it('marks only open commitments with a past local calendar date as overdue', () => {
    expect(commitmentIsOverdue({ status: 'OPEN', dueDate: '2026-10-18' }, '2026-10-19')).toBe(true)
    expect(commitmentIsOverdue({ status: 'COMPLETED', dueDate: '2026-10-18' }, '2026-10-19')).toBe(false)
    expect(commitmentIsOverdue({ status: 'CANCELLED', dueDate: '2026-10-18' }, '2026-10-19')).toBe(false)
    expect(commitmentIsOverdue({ status: 'OPEN', dueDate: null }, '2026-10-19')).toBe(false)
  })

  it('propagates only actual unsaved changes to the navigation guard', async () => {
    const editingChanges: boolean[] = []
    const fetchMock = baseFetch([commitment()], 1)
    fetchMock.mockImplementation(async (input, init) => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [commitment()], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === `/api/v1/commitments/${commitmentId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(commitment()), { status: 200, headers: { ETag: '"commitment-dirty-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<CommitmentsWorkspace currentUserId={userId} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={value => editingChanges.push(value)} onOperationPendingChange={vi.fn()} navigate={vi.fn(() => true)} />)
    await screen.findByText('Call customer')
    await screen.getByRole('button', { name: 'Edit commitment' }).click()
    await screen.findByRole('button', { name: 'Save commitment' })
    await waitFor(() => expect(editingChanges.at(-1)).toBe(false))
    fireEvent.change(screen.getByRole('textbox', { name: 'Description *' }), { target: { value: 'Changed' } })
    await waitFor(() => expect(editingChanges.at(-1)).toBe(true))
    fireEvent.change(screen.getByRole('textbox', { name: 'Description *' }), { target: { value: 'Call customer' } })
    await waitFor(() => expect(editingChanges.at(-1)).toBe(false))
    void fetchMock
  })

  it('keeps Activity unavailable until a Customer is selected and searches within that Customer', async () => {
    const requests: string[] = []
    const fetchMock = baseFetch([], 0)
    fetchMock.mockImplementation(async input => {
      const path = String(input)
      requests.push(path)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [{ id: activityId, title: 'Renewal visit', customerId }], nextCursor: null, hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme', tradeName: null }] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })
    renderWorkspace()
    await screen.findByText('No commitments match the selected filters.')
    await screen.getByRole('button', { name: 'New commitment' }).click()
    expect(screen.getByRole('combobox', { name: 'Activity' })).toBeDisabled()
    expect(screen.getByRole('combobox', { name: 'Activity' })).toHaveAttribute('placeholder', 'Select a customer first')

    const customer = screen.getByRole('combobox', { name: 'Customer' })
    await customer.click()
    fireEvent.change(customer, { target: { value: 'Acme' } })
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: /Acme/ })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: /Acme/ }).click()
    await waitFor(() => expect(requests.some(path => path.includes('/api/v1/activities?') && path.includes(`customerId=${customerId}`))).toBe(true))
    expect(requests.filter(path => path.includes('/api/v1/activities?') && path.includes(`customerId=${customerId}`))).toHaveLength(2)
    expect(screen.getByRole('combobox', { name: 'Activity' })).not.toBeDisabled()

    await screen.getByRole('combobox', { name: 'Activity' }).click()
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: /Renewal visit/ })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: /Renewal visit/ }).click()
    await customer.click()
    await within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: 'No customer' }).click()
    expect(screen.getByRole('combobox', { name: 'Activity' })).toBeDisabled()
    expect(screen.getByRole('combobox', { name: 'Activity' })).toHaveValue('')
    expect(screen.getByRole('combobox', { name: 'Activity' })).toHaveAttribute('placeholder', 'Select a customer first')
  })

  it('ignores a late Activity response for a previous Customer', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000205'
    const secondCustomerId = '00000000-0000-0000-0000-000000000206'
    const firstActivityId = '00000000-0000-0000-0000-000000000207'
    const secondActivityId = '00000000-0000-0000-0000-000000000208'
    const firstResolvers: Array<(response: Response) => void> = []
    const requests: string[] = []
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      requests.push(path)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: firstCustomerId, legalName: 'Alpha', tradeName: null }, { id: secondCustomerId, legalName: 'Beta', tradeName: null }] }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const parameters = new URL(`http://localhost${path}`).searchParams
        const customer = parameters.get('customerId')
        if (customer === firstCustomerId) return new Promise<Response>(resolve => firstResolvers.push(resolve))
        if (customer === secondCustomerId && parameters.has('cursor')) return new Response(JSON.stringify({ items: [{ id: `${secondActivityId}-older`, title: 'Older Beta activity', customerId: secondCustomerId }], nextCursor: null, hasMore: false }), { status: 200 })
        if (customer === secondCustomerId) return new Response(JSON.stringify({ items: [{ id: secondActivityId, title: 'Beta activity', customerId: secondCustomerId }], nextCursor: 'cursor-beta', hasMore: true }), { status: 200 })
        return new Response(JSON.stringify({ items: [], nextCursor: null, hasMore: false }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderWorkspace()
    await screen.findByText('No commitments match the selected filters.')
    await screen.getByRole('button', { name: 'New commitment' }).click()
    const customer = screen.getByRole('combobox', { name: 'Customer' })
    await customer.click()
    fireEvent.change(customer, { target: { value: 'Alpha' } })
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: 'Alpha' })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: 'Alpha' }).click()
    await waitFor(() => expect(firstResolvers.length).toBeGreaterThan(0))

    await customer.click()
    fireEvent.change(customer, { target: { value: 'Beta' } })
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: 'Beta' })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: 'Beta' }).click()
    await screen.getByRole('combobox', { name: 'Activity' }).click()
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: /Beta activity/ })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Load more options' }).click()
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: /Older Beta activity/ })).toBeInTheDocument())

    firstResolvers.forEach(resolve => resolve(new Response(JSON.stringify({ items: [{ id: firstActivityId, title: 'Alpha activity', customerId: firstCustomerId }], nextCursor: null, hasMore: false }), { status: 200 })))
    await act(async () => { await Promise.resolve(); await Promise.resolve() })
    expect(within(screen.getByRole('listbox', { name: 'Activity options' })).queryByRole('option', { name: /Alpha activity/ })).not.toBeInTheDocument()
    expect(requests.some(path => path.includes(`customerId=${secondCustomerId}`))).toBe(true)
    void fetchMock
  })

  it('creates an independent commitment with a retry-safe request and coherent activity customer references', async () => {
    const requests: Array<{ path: string; init?: RequestInit }> = []
    const fetchMock = baseFetch([], 0)
    fetchMock.mockImplementation(async (input, init) => {
      const path = String(input); requests.push({ path, init })
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [{ id: activityId, title: 'Renewal visit', customerId }] }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme', tradeName: null }] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [{ id: userId, displayName: 'Member', email: 'member@example.com' }] }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }), { status: 200 })
      if (path === '/api/v1/commitments' && init?.method === 'POST') return new Response(JSON.stringify(commitment({ customerId, activityId })), { status: 201, headers: { ETag: '"new"' } })
      throw new Error(`Unexpected request: ${path}`)
    })
    renderWorkspace()
    await screen.findByText('No commitments match the selected filters.')
    await screen.getByRole('button', { name: 'New commitment' }).click()
    fireEvent.change(screen.getByRole('textbox', { name: 'Description *' }), { target: { value: 'Prepare renewal' } })
    const customer = screen.getByRole('combobox', { name: 'Customer' })
    await customer.click()
    fireEvent.change(customer, { target: { value: 'Acme' } })
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: /Acme/ })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Customer options' })).getByRole('option', { name: /Acme/ }).click()
    const activity = screen.getByRole('combobox', { name: 'Activity' })
    await activity.click()
    await waitFor(() => expect(within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: new RegExp('Renewal visit') })).toBeInTheDocument())
    await within(screen.getByRole('listbox', { name: 'Activity options' })).getByRole('option', { name: new RegExp('Renewal visit') }).click()
    await screen.getByRole('button', { name: 'Save commitment' }).click()
    await waitFor(() => expect(requests.some(item => item.path === '/api/v1/commitments' && item.init?.method === 'POST')).toBe(true))
    const post = requests.find(item => item.path === '/api/v1/commitments' && item.init?.method === 'POST')
    const body = JSON.parse(String(post?.init?.body)) as { customerId: string; activityId: string }
    expect(body).toMatchObject({ customerId, activityId })
    expect((post?.init?.headers as Record<string, string>)['Idempotency-Key']).toHaveLength(36)
  })

  it('preserves an edit draft when the current ETag is stale', async () => {
    const fetchMock = baseFetch([commitment()], 1)
    fetchMock.mockImplementation(async (input, init) => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [commitment()], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [{ id: userId, displayName: 'Member', email: 'member@example.com' }] }), { status: 200 })
      if (path === `/api/v1/commitments/${commitmentId}` && !init?.method) return new Response(JSON.stringify(commitment()), { status: 200, headers: { ETag: '"old"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }), { status: 200 })
      if (path === `/api/v1/commitments/${commitmentId}` && init?.method === 'PATCH') return new Response(JSON.stringify({ code: 'precondition_failed' }), { status: 412 })
      throw new Error(`Unexpected request: ${path}`)
    })
    renderWorkspace()
    await screen.findByText('Call customer')
    await screen.getByRole('button', { name: 'Edit commitment' }).click()
    await screen.findByRole('button', { name: 'Save commitment' })
    fireEvent.change(screen.getByRole('textbox', { name: 'Description *' }), { target: { value: 'Changed draft' } })
    await screen.getByRole('button', { name: 'Save commitment' }).click()
    expect(await screen.findByRole('alert')).toHaveTextContent('This record changed elsewhere. Reload it before saving your changes.')
    expect(screen.getByRole('textbox', { name: 'Description *' })).toHaveValue('Changed draft')
  })

  it('lets Admin delete a cancelled commitment after confirming, then refreshes the list', async () => {
    let deleted = false
    const requests: Array<{ path: string; method: string }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? 'GET'
      requests.push({ path, method })
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: deleted ? [] : [commitment({ status: 'CANCELLED' })], page: 1, pageSize: 10, total: deleted ? 0 : 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === `/api/v1/commitments/${commitmentId}` && method === 'GET') return new Response(JSON.stringify(commitment({ status: 'CANCELLED' })), { status: 200, headers: { ETag: '"cancelled-v1"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf' }), { status: 200 })
      if (path === `/api/v1/commitments/${commitmentId}` && method === 'DELETE') { deleted = true; return new Response(null, { status: 204 }) }
      throw new Error(`Unexpected request: ${path} ${method}`)
    })

    renderWorkspace('ADMIN')
    await screen.findByText('Call customer')
    await screen.getByRole('button', { name: 'Delete commitment' }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Delete commitment?' })
    expect(within(dialog).getByText(/including CANCELLED/i)).toBeInTheDocument()
    await within(dialog).getByRole('button', { name: 'Delete commitment' }).click()

    await screen.findByText('No commitments match the selected filters.')
    expect(requests).toContainEqual({ path: `/api/v1/commitments/${commitmentId}`, method: 'DELETE' })
    expect(requests.some(request => request.method === 'DELETE' && request.path === `/api/v1/commitments/${commitmentId}`)).toBe(true)
  })

  it('does not expose physical commitment deletion to Members', async () => {
    baseFetch([commitment({ status: 'CANCELLED' })], 1)
    renderWorkspace('MEMBER')

    await screen.findByText('Call customer')
    expect(screen.queryByRole('button', { name: 'Delete commitment' })).not.toBeInTheDocument()
  })
})

import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { serverStateCache } from './serverStateCache'

function mockLoginFlow(loginResponse: Response) {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = String(input)
    if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
    if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
    if (path === '/api/v1/auth/me') return new Response(null, { status: 401 })
    if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-login' }), { status: 200 })
    if (path === '/api/v1/auth/login') return loginResponse
    throw new Error(`Unexpected request: ${path}`)
  })
}

async function expandActivityCard(title: string) {
  const name = new RegExp(title)
  const toggle = screen.getByRole('button', { name })
  if (toggle.getAttribute('aria-expanded') !== 'true') {
    fireEvent.click(toggle)
    await waitFor(() => expect(screen.getByRole('button', { name })).toHaveAttribute('aria-expanded', 'true'))
  }
}

const groupId = '00000000-0000-0000-0000-000000000101'
const secondGroupId = '00000000-0000-0000-0000-000000000102'
type TestCommercialGroup = { id: string; name: string; description: string | null }
const group: TestCommercialGroup = { id: groupId, name: 'Retail', description: 'Retail accounts' }
const secondGroup: TestCommercialGroup = { id: secondGroupId, name: 'Wholesale', description: null }

function commercialGroupListResponse(items = [group, secondGroup], total = items.length) {
  return new Response(JSON.stringify({ items, page: 1, pageSize: 25, total }), { status: 200 })
}

type NavigationCustomer = {
  id: string
  legalName: string
  tradeName: string | null
  taxIdentifier: string | null
  taxCountryCode: string
  commercialGroupId: string | null
  email: string | null
  phone: string | null
  website: string | null
  notes: string | null
  isActive: boolean
  addresses: unknown[]
}

function navigationCustomer(id: string, legalName: string, notes = 'Persisted notes'): NavigationCustomer {
  return { id, legalName, tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes, isActive: true, addresses: [] }
}

function mockNavigationApi(customers: NavigationCustomer[], listItems: NavigationCustomer[] = customers) {
  const patchRequests: Array<{ path: string; etag: string | undefined; body: string | undefined }> = []
  const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = String(input)
    if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
    if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
    if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
    if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
    if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
    if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-navigation-test' }), { status: 200 })
    if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: listItems, page: 1, pageSize: 25, total: listItems.length }), { status: 200 })
    const detailMatch = /^\/api\/v1\/customers\/([^/?]+)$/.exec(path)
    if (detailMatch && (!init || init.method === undefined)) {
      const customer = customers.find(candidate => candidate.id === detailMatch[1])
      return customer ? new Response(JSON.stringify(customer), { status: 200, headers: { ETag: `"etag-${customer.id}"` } }) : new Response(null, { status: 404 })
    }
    if (detailMatch && init?.method === 'PATCH') {
      patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'], body: typeof init.body === 'string' ? init.body : undefined })
      const customer = customers.find(candidate => candidate.id === detailMatch[1]) ?? customers[0]
      return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: `"etag-${customer.id}"` } })
    }
    throw new Error(`Unexpected request: ${path}`)
  })
  return { fetchMock, patchRequests }
}

async function openCustomerEditor() {
  await waitFor(() => expect(screen.getAllByRole('button', { name: 'Edit customer' }).length).toBeGreaterThan(0))
  await screen.getAllByRole('button', { name: 'Edit customer' })[0].click()
  await waitFor(() => expect(screen.getByRole('button', { name: 'Save customer' })).toBeInTheDocument())
}

describe('App', () => {
  afterEach(() => {
    cleanup()
    window.history.replaceState({}, '', '/')
    window.localStorage.removeItem('dictatia.preferredLanguage')
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('shows the first-user bootstrap form when the instance is uninitialized', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: true }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Initialize Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Create administrator' })).toBeInTheDocument()
  })

  it('offers demo data once after first bootstrap and keeps an explicit Admin path when skipped', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: true }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-first-bootstrap' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 201 })
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/commitments?status=OPEN&page=1&pageSize=5' || path === '/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=5') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return new Response(JSON.stringify({ items: [], timelineReference: 'timeline-v1' }), { status: 200 })
      if (path.includes('/api/v1/activities?section=history')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await screen.findByRole('heading', { name: 'Initialize Dictatia' })
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Admin' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'admin@example.com' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create administrator' }))

    const dialog = await screen.findByRole('dialog', { name: 'Load fictional demo data?' })
    expect(within(dialog).getByText(/10 fictional customers/)).toBeInTheDocument()
    expect(within(dialog).getByText(/2 Customer groups with 3 Customers each/)).toBeInTheDocument()
    expect(within(dialog).getByText(/20 fictional Contacts, two for each Customer/)).toBeInTheDocument()
    expect(within(dialog).getByText(/20 fictional Commitments, two for each Customer/)).toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Skip for now' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Demo data' }))
    expect(window.location.pathname).toBe('/admin/demo-data')
    expect(await screen.findByRole('button', { name: 'Load demo data' })).toBeInTheDocument()
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/admin/demo-data/seed')).toBe(false)
  })

  it('sends the explicitly confirmed demo seed with CSRF and an idempotency key', async () => {
    let seedRequest: RequestInit | undefined
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: true }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-first-bootstrap' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 201 })
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/commitments?status=OPEN&page=1&pageSize=5' || path === '/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=5') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return new Response(JSON.stringify({ items: [], timelineReference: 'timeline-v1' }), { status: 200 })
      if (path.includes('/api/v1/activities?section=history')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/admin/demo-data/seed') {
        seedRequest = init
        return new Response(JSON.stringify({ version: 'demo-v2', groupCount: 2, customerCount: 10, contactCount: 20, activityCount: 100, commitmentCount: 20, activitiesByType: {}, seededAtUtc: '2026-11-22T12:00:00Z', replayed: false }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await screen.findByRole('heading', { name: 'Initialize Dictatia' })
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Admin' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'admin@example.com' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } })
    fireEvent.click(screen.getByRole('button', { name: 'Create administrator' }))
    const dialog = await screen.findByRole('dialog', { name: 'Load fictional demo data?' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Load demo data' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(screen.getByText('Loaded 2 groups, 10 fictional customers, 20 contacts, 100 activities and 20 commitments.')).toBeInTheDocument()
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/admin/demo-data/seed')).toBe(true)
    expect(seedRequest?.method).toBe('POST')
    expect(seedRequest?.body).toBeUndefined()
    expect(seedRequest?.credentials).toBe('include')
    const headers = seedRequest?.headers as Record<string, string>
    expect(headers['X-CSRF-TOKEN']).toBe('csrf-first-bootstrap')
    expect(headers['Idempotency-Key']).toHaveLength(36)
  })

  it('allows changing the language from the unauthenticated bootstrap screen', async () => {
    window.localStorage.removeItem('dictatia.preferredLanguage')
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: true }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Initialize Dictatia' })).toBeInTheDocument())
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })

    expect(screen.getByRole('heading', { name: 'Inicializar Dictatia' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Crear administrador' })).toBeInTheDocument()
    expect(window.localStorage.getItem('dictatia.preferredLanguage')).toBe('es-ES')
  })

  it('reports an unavailable API response', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Unhealthy' }), { status: 503 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('The API is not ready yet.'))
    expect(screen.getByText('HTTP 503')).toBeInTheDocument()
  })

  it('opens the authenticated Home dashboard at the root route for a workspace Member', async () => {
    serverStateCache.clear()
    const calls: string[] = []
    window.history.replaceState({}, '', '/')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      calls.push(path)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/commitments?status=OPEN&page=1&pageSize=5') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 5, total: 0 }), { status: 200 })
      if (path === '/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=5') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 5, total: 0 }), { status: 200 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return new Response(JSON.stringify({ items: [], timelineReference: 'home-app-reference' }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], timelineReference: 'home-app-reference' }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Home' })).toBeInTheDocument())
    expect(screen.getByRole('textbox', { name: 'Your question' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Home' })).toHaveClass('active')
    expect(screen.getByRole('button', { name: 'Home' })).toHaveAttribute('aria-current', 'page')
    expect(screen.getByRole('navigation', { name: 'CRM shortcuts' })).toBeInTheDocument()
    await waitFor(() => expect(calls.filter(path => path.startsWith('/api/v1/ai-proposals')).length).toBe(1))
    expect(calls.some(path => path.includes('/api/v1/private-notes') || path.startsWith('/api/v1/ai-jobs'))).toBe(false)
  })
  it('opens an assistant commitment beyond the active list and returns without losing the conversation', async () => {
    serverStateCache.clear()
    window.history.replaceState({}, '', '/')
    const id = '00000000-0000-0000-0000-000000000711'
    const record = { id, description: 'Current commitment details', category: 'TASK', status: 'COMPLETED',
      assignedUserId: 'member', assignedUserDisplayName: 'Member', dueDate: null, customerId: null, activityId: null,
      createdAtUtc: '2026-11-20T10:00:00Z', updatedAtUtc: '2026-11-25T10:00:00Z' }
    const calls: string[] = []
    const json = (data: unknown) => new Response(JSON.stringify(data), { status: 200 })
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      calls.push(path)
      if (path === '/health/ready') return json({ status: 'Healthy' })
      if (path === '/api/v1/auth/bootstrap/status') return json({ available: false })
      if (path === '/api/v1/auth/me') return json({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' })
      if (path === '/api/v1/auth/csrf') return json({ token: 'test-csrf' })
      if (path === '/api/v1/assistant/queries') return json({
        status: 'ANSWER', intent: 'PENDING_COMMITMENTS', scope: 'PERSONAL', total: 1, hasMore: false,
        items: [{ recordType: 'COMMITMENT', recordId: id, title: 'Historical answer title', status: 'OPEN', href: '/commitments' }],
        conversationContext: null,
      })
      if (path === '/api/v1/commitments/' + id) return json(record)
      return json({ items: [], page: 1, pageSize: 10, total: 0, timelineReference: 'timeline-test' })
    })
    render(<App />)
    const field = await screen.findByRole('textbox', { name: 'Your question' })
    fireEvent.change(field, { target: { value: 'What is still open?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    const link = await screen.findByRole('link', { name: 'Historical answer title' })
    expect(link).toHaveAttribute('href', '/commitments?commitmentId=' + id + '&from=assistant')
    fireEvent.change(field, { target: { value: 'What about the team?' } })
    fireEvent.click(link)
    expect(window.location.pathname).toBe('/commitments')
    expect(await screen.findByText('Current commitment details')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Selected record' })).toHaveFocus())
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    act(() => window.history.back())
    const previousLink = await screen.findByRole('link', { name: 'Historical answer title' })
    fireEvent.click(previousLink)
    expect(await screen.findByText('Current commitment details')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Selected record' })).toHaveFocus())
    fireEvent.click(screen.getByRole('link', { name: 'Back to conversation' }))
    expect(screen.getByRole('textbox', { name: 'Your question' })).toHaveValue('What about the team?')
    expect(screen.getByRole('link', { name: 'Historical answer title' })).toBeInTheDocument()
    expect(calls.filter(path => path === '/api/v1/assistant/queries')).toHaveLength(1)
  })

  it('renders the login fields in a vertical form', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    const form = screen.getByRole('heading', { name: 'Sign in to Dictatia' }).closest('section')?.querySelector('form')
    expect(form).toHaveClass('auth-form')
    expect(screen.getByLabelText('Email')).toBeInTheDocument()
    expect(screen.getByLabelText('Password')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Complete registration by invitation' })).toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Account actions' })).toHaveClass('login-experience-links')
    expect(screen.getByRole('heading', { name: 'Every conversation matters.' })).toBeInTheDocument()
  })

  it('opens the invitation OTP request form from the login screen', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    expect(screen.getByRole('heading', { name: 'Request invitation code' })).toBeInTheDocument()
    expect(screen.getByLabelText('Email')).toBeInTheDocument()
  })

  it('opens the invitation form from an invitation email link with the email pre-filled', async () => {
    window.history.replaceState({}, '', '/?flow=invitation-registration#email=member%40example.com')
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Request invitation code' })).toBeInTheDocument())
    expect(screen.getByLabelText('Email')).toHaveValue('member@example.com')
  })

  it('shows an email spinner while requesting an invitation code', async () => {
    let resolveOtpRequest!: (response: Response) => void
    const otpRequest = new Promise<Response>(resolve => { resolveOtpRequest = resolve })
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-otp' }), { status: 200 }))
      .mockReturnValueOnce(otpRequest)

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send verification code' }).closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending invitation verification email...' })).toBeInTheDocument()
    resolveOtpRequest(new Response(JSON.stringify({ message: 'If the address has a valid invitation, a verification code has been sent.' }), { status: 202 }))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Complete your registration' })).toBeInTheDocument())
    expect(screen.getByLabelText('Retype password')).toBeInTheDocument()
  })

  it('rejects mismatched invitation passwords before submitting registration', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-otp' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ message: 'If the address has a valid invitation, a verification code has been sent.' }), { status: 202 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send verification code' }).closest('form')!)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Complete your registration' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Verification code'), { target: { value: '123456' } })
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Member User' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('Retype password'), { target: { value: 'DifferentPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Create member account' }).closest('form')!)

    expect(await screen.findByRole('alert')).toHaveTextContent('New passwords do not match.')
    expect(vi.mocked(fetch).mock.calls.some(([input]) => input === '/api/v1/auth/invitations/accept')).toBe(false)
  })

  it('completes password recovery from the login screen and returns to login', async () => {
    let resolveRecoveryRequest!: (response: Response) => void
    const recoveryRequest = new Promise<Response>(resolve => { resolveRecoveryRequest = resolve })
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-request' }), { status: 200 }))
      .mockReturnValueOnce(recoveryRequest)
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-confirm' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Forgot password' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send recovery code' }).closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending password recovery email...' })).toBeInTheDocument()
    resolveRecoveryRequest(new Response(JSON.stringify({ message: 'If the address is eligible, recovery instructions have been sent.' }), { status: 202 }))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Reset your password' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Recovery code'), { target: { value: '123456' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Reset password' }).closest('form')!)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('status')).toHaveTextContent('Your password was changed')
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password-recovery/request')).toBe(true)
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password-recovery/confirm')).toBe(true)
  })

  it('opens the authenticated password change form and returns to login after success', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [], timelineReference: 'password-change-home-reference' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-change' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    expect(screen.getByRole('button', { name: 'Change password' }).parentElement).toHaveClass('session-actions')
    await screen.getByRole('button', { name: 'Change password' }).click()
    fireEvent.change(screen.getByLabelText('Current password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.change(screen.getByLabelText('Retype new password'), { target: { value: 'NewPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Change password' }).closest('form')!)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('status')).toHaveTextContent('Your password was changed')
  })

  it('rejects mismatched new passwords before submitting the change request', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    await screen.getByRole('button', { name: 'Change password' }).click()
    fireEvent.change(screen.getByLabelText('Current password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.change(screen.getByLabelText('Retype new password'), { target: { value: 'DifferentPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Change password' }).closest('form')!)

    expect(await screen.findByRole('alert')).toHaveTextContent('New passwords do not match.')
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password/change')).toBe(false)
  })

  it('submits login when Enter is pressed in the password field', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    const password = screen.getByLabelText('Password')
    fireEvent.change(password, { target: { value: 'Password123!' } })
    fireEvent.keyDown(password, { key: 'Enter', code: 'Enter' })

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/login')).toBe(true)
  })

  it('sends short login passwords to the server for validation', async () => {
    const fetchMock = mockLoginFlow(new Response(JSON.stringify({ title: 'Authentication Failed', code: 'authentication_failed' }), {
      status: 401,
      headers: { 'Content-Type': 'application/problem+json' },
    }))
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'short' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Sign in' }).closest('form')!)

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Authentication Failed'))
    expect(fetchMock.mock.calls.filter(([input]) => input === '/api/v1/auth/login')).toHaveLength(1)
  })

  it('shows a Retry-After countdown, blocks duplicate login attempts and re-enables the form', async () => {
    const fetchMock = mockLoginFlow(new Response(JSON.stringify({ title: 'Too Many Requests' }), {
      status: 429,
      headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '125' },
    }))
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'WrongPassword123!' } })
    const form = screen.getByRole('button', { name: 'Sign in' }).closest('form')!
    vi.useFakeTimers()
    const clearIntervalSpy = vi.spyOn(window, 'clearInterval')
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    expect(screen.getByRole('alert')).toHaveTextContent('Too many login attempts. Please try again in 3 minutes.')
    expect(screen.getByText(/02:05/).parentElement).toHaveTextContent('Try again in 02:05.')
    expect(screen.getByText(/02:05/)).toHaveAttribute('aria-live', 'off')
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled()
    expect(form).toHaveAttribute('aria-describedby', 'login-rate-limit-error login-rate-limit-countdown')

    fireEvent.submit(form)
    expect(fetchMock.mock.calls.filter(([input]) => input === '/api/v1/auth/login')).toHaveLength(1)

    await act(async () => { vi.advanceTimersByTime(1_000) })
    expect(screen.getByText(/02:04/).parentElement).toHaveTextContent('Try again in 02:04.')
    await act(async () => { vi.advanceTimersByTime(124_000) })
    expect(screen.getByRole('button', { name: 'Sign in' })).not.toBeDisabled()
    expect(screen.queryByText(/Try again in/)).not.toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(clearIntervalSpy).toHaveBeenCalled()
  })

  it.each([
    ['without Retry-After', undefined],
    ['with an invalid Retry-After', 'not-a-number'],
  ])('falls back to a generic login rate-limit message %s', async (_caseName, retryAfter) => {
    const headers = retryAfter === undefined ? undefined : { 'Retry-After': retryAfter }
    mockLoginFlow(new Response(JSON.stringify({ title: 'Too Many Requests' }), { status: 429, headers }))
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())

    const form = screen.getByRole('button', { name: 'Sign in' }).closest('form')!
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    expect(screen.getByRole('alert')).toHaveTextContent('Too many login attempts. Please try again later.')
    expect(screen.getByRole('button', { name: 'Sign in' })).not.toBeDisabled()
    expect(screen.queryByText(/Try again in/)).not.toBeInTheDocument()
  })

  it('clears a localized login rate-limit message when its retry window expires', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    mockLoginFlow(new Response(JSON.stringify({ title: 'Too Many Requests' }), {
      status: 429,
      headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '1' },
    }))
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Iniciar sesión en Dictatia' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Correo electrónico'), { target: { value: 'member@example.com' } })
    fireEvent.change(screen.getByLabelText('Contraseña'), { target: { value: 'WrongPassword123!' } })
    const form = screen.getByRole('button', { name: 'Iniciar sesión' }).closest('form')!
    vi.useFakeTimers()
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    expect(screen.getByRole('alert')).toHaveTextContent('Demasiados intentos de inicio de sesión. Inténtalo de nuevo en 1 minuto.')
    await act(async () => { vi.advanceTimersByTime(1_000) })
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('keeps the normal authentication error for a 401 response', async () => {
    mockLoginFlow(new Response(JSON.stringify({ title: 'Authentication Failed', code: 'authentication_failed' }), {
      status: 401,
      headers: { 'Content-Type': 'application/problem+json' },
    }))
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())

    const form = screen.getByRole('button', { name: 'Sign in' }).closest('form')!
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    expect(screen.getByRole('alert')).toHaveTextContent('Authentication Failed')
    expect(screen.getByRole('button', { name: 'Sign in' })).not.toBeDisabled()
    expect(screen.queryByText(/Too many login attempts/)).not.toBeInTheDocument()
  })

  it('lists and opens customer detail for an authenticated member', async () => {
    const customerId = '00000000-0000-0000-0000-000000000010'
    const customer = {
      id: customerId, legalName: 'Acme Services', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES',
      email: null, phone: null, website: 'https://example.com/customer', notes: null, isActive: true, addresses: [],
    }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ ...customer, updatedAtUtc: '2026-01-01T00:00:00Z' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    await screen.getByRole('button', { name: 'Customers' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: /Acme Services/ })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/customers?'))).toBe(true)
    await screen.getByRole('button', { name: /Acme Services/ }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    expect(screen.queryByRole('button', { name: 'Save customer' })).not.toBeInTheDocument()
    const website = screen.getByRole('link', { name: 'https://example.com/customer' })
    expect(website).toHaveAttribute('href', 'https://example.com/customer')
    expect(website).toHaveAttribute('target', '_blank')
    expect(website).toHaveAttribute('rel', 'noreferrer')
    await openCustomerEditor()
    expect(screen.getByRole('button', { name: 'Save customer' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Delete customer' })).not.toBeInTheDocument()
  })

  it('localizes customer saving and hides ETag implementation notes', async () => {
    const customerId = '00000000-0000-0000-0000-000000000020'
    const customer = {
      id: customerId, legalName: 'Acme Services', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES',
      email: null, phone: null, website: null, notes: null, isActive: true, addresses: [],
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER', preferredLanguage: 'es-ES' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ ...customer, updatedAtUtc: '2026-01-01T00:00:00Z' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await screen.findByRole('button', { name: 'Clientes' })
    fireEvent.click(screen.getByRole('button', { name: 'Clientes' }))
    await screen.findByRole('button', { name: /Acme Services/ })
    fireEvent.click(screen.getByRole('button', { name: /Acme Services/ }))
    const customerDetails = await screen.findByRole('region', { name: 'Información del cliente' })
    fireEvent.click(within(customerDetails).getByRole('button', { name: 'Editar cliente' }))

    const editor = await screen.findByRole('dialog', { name: 'Editar cliente' })
    expect(within(editor).getByRole('button', { name: 'Guardar cliente' })).toBeInTheDocument()
    expect(screen.queryByText(/ETag/i)).not.toBeInTheDocument()
    expect(screen.queryByText(/Te damos la bienvenida|Has iniciado sesión/i)).not.toBeInTheDocument()
    fireEvent.click(within(editor).getByRole('button', { name: 'Cancelar' }))
    fireEvent.click(screen.getByRole('tab', { name: /Direcciones/ }))
    expect(await screen.findByRole('heading', { name: 'Direcciones' })).toBeInTheDocument()
    expect(screen.queryByText(/ETag/i)).not.toBeInTheDocument()
  })

  it('opens the customer Commitments tab with a server-side customer filter', async () => {
    const customerId = '00000000-0000-0000-0000-000000000011'
    const customer = {
      id: customerId, legalName: 'Commitments Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES',
      commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [],
    }
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      requests.push(path)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-etag"' } })
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [], nextCursor: null, hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=commitments`)
    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Commitments' })).toBeInTheDocument())
    expect(screen.getByRole('tab', { name: 'Commitments' })).toHaveAttribute('aria-selected', 'true')
    await waitFor(() => {
      const commitmentRequest = requests.find(path => path.startsWith('/api/v1/commitments?'))
      expect(commitmentRequest).toBeDefined()
      expect(new URL(commitmentRequest!, 'http://localhost').searchParams.get('customerId')).toBe(customerId)
    })
    expect(await screen.findByText('No commitments match the selected filters.')).toBeInTheDocument()
  })

  it.each(['MEMBER', 'ADMIN'] as const)('opens the customer list after logging in as %s from a persisted customer detail route', async role => {
    const customerId = '00000000-0000-0000-0000-000000000031'
    const customer = { id: customerId, legalName: 'Persisted Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let meCalls = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') {
        meCalls++
        return meCalls === 1
          ? new Response(JSON.stringify({ title: 'Unauthorized' }), { status: 401 })
          : new Response(JSON.stringify({ id: role.toLowerCase(), email: `${role.toLowerCase()}@example.com`, displayName: role === 'ADMIN' ? 'Admin' : 'Member', role }), { status: 200 })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-login-route' }), { status: 200 })
      if (path === '/api/v1/auth/login' && init?.method === 'POST') return new Response(null, { status: 204 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ ...customer, updatedAtUtc: '2026-01-01T00:00:00Z' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    const form = screen.getByRole('button', { name: 'Sign in' }).closest('form')!
    fireEvent.change(within(form).getByLabelText('Email'), { target: { value: `${role.toLowerCase()}@example.com` } })
    fireEvent.change(within(form).getByLabelText('Password'), { target: { value: 'Valid password' } })
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    expect(window.location.pathname).toBe('/customers')
    expect(screen.queryByRole('heading', { name: 'Customer detail' })).not.toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('button', { name: /Persisted Customer/ })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/customers?'))).toBe(true)
  })

  it('submits customer changes from the header action group', async () => {
    const customerId = '00000000-0000-0000-0000-000000000032'
    const customer = { id: customerId, legalName: 'Editable Customer', tradeName: 'Editable', taxIdentifier: '12345678Z', taxCountryCode: 'ES', email: 'editable@example.com', phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let currentCustomer = customer
    let currentEtag = '"customer-save-etag-1"'
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ ...currentCustomer, updatedAtUtc: '2026-01-01T00:00:00Z' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: currentEtag } })
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-save-customer' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && init?.method === 'PATCH') {
        const body = JSON.parse(init.body as string) as Partial<typeof customer>
        currentCustomer = { ...currentCustomer, ...body }
        currentEtag = '"customer-save-etag-2"'
        return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: currentEtag } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/customers')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: /Editable Customer/ })).toBeInTheDocument())
    await screen.getByRole('button', { name: /Editable Customer/ }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await openCustomerEditor()
    expect(screen.getByLabelText('Tax ID (CIF/NIF)')).toHaveValue('12345678Z')

    const saveButton = screen.getByRole('button', { name: 'Save customer' })
    expect(saveButton.closest('[role="dialog"]')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Delete customer' }).closest('.customer-detail-actions')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Back to customers' }).closest('.customer-detail-actions')).toBeTruthy()
    expect(saveButton.closest('form')).toHaveAttribute('id', 'customer-detail-form')

    fireEvent.change(screen.getByLabelText('Legal name'), { target: { value: 'Updated Customer' } })
    fireEvent.change(screen.getByLabelText('Tax ID (CIF/NIF)'), { target: { value: 'B12345678' } })
    await saveButton.click()
    await waitFor(() => expect(screen.getByDisplayValue('Updated Customer')).toBeInTheDocument())
    const patchCall = fetchMock.mock.calls.find(([input, request]) => String(input) === `/api/v1/customers/${customerId}` && request?.method === 'PATCH')
    expect(patchCall).toBeDefined()
    expect((patchCall?.[1] as RequestInit).headers).toEqual({ 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': 'csrf-save-customer', 'If-Match': '"customer-save-etag-1"' })
    expect(JSON.parse((patchCall?.[1] as RequestInit).body as string)).toEqual({ legalName: 'Updated Customer', tradeName: 'Editable', taxIdentifier: 'B12345678', email: 'editable@example.com', phone: null, website: null, notes: null })
  })

  it('preserves the edited tax ID when fiscal validation fails', async () => {
    const customerId = '00000000-0000-0000-0000-000000000033'
    const customer = { id: customerId, legalName: 'Fiscal Customer', tradeName: null, taxIdentifier: '12345678Z', taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let patchAttempts = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"fiscal-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-fiscal' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && init?.method === 'PATCH') {
        patchAttempts++
        return patchAttempts === 1
          ? new Response(JSON.stringify({ code: 'validation_error', detail: 'The tax identifier has an invalid structural format.' }), { status: 422, headers: { 'Content-Type': 'application/problem+json' } })
          : new Response(JSON.stringify({ code: 'precondition_failed', detail: 'The customer was changed by another user.' }), { status: 412, headers: { 'Content-Type': 'application/problem+json' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await openCustomerEditor()

    const taxId = screen.getByLabelText('Tax ID (CIF/NIF)')
    fireEvent.change(taxId, { target: { value: 'INVALID' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()

    expect(await screen.findByRole('alert')).toHaveTextContent('Review the highlighted fields and try again.')
    expect(taxId).toHaveValue('INVALID')
    const patchCall = fetchMock.mock.calls.find(([input, request]) => String(input) === `/api/v1/customers/${customerId}` && request?.method === 'PATCH')
    expect(JSON.parse((patchCall?.[1] as RequestInit).body as string)).toMatchObject({ taxIdentifier: 'INVALID' })

    fireEvent.change(taxId, { target: { value: 'B12345678' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    expect(await screen.findByRole('alert')).toHaveTextContent('This record changed elsewhere.')
    expect(taxId).toHaveValue('B12345678')
  })

  it('creates a customer with its initial address and opens the created detail', async () => {
    const customerId = '00000000-0000-0000-0000-000000000013'
    const createdCustomer = {
      id: customerId, legalName: 'Created Customer', tradeName: 'Created', taxIdentifier: null, taxCountryCode: 'ES',
      email: 'created@example.com', phone: null, website: null, notes: null, isActive: true,
      addresses: [{ id: '00000000-0000-0000-0000-000000000014', customerId, label: 'Head office', addressLine1: 'Main street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: true }],
    }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers/duplicate-check?')) return new Response(JSON.stringify([]), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-create' }), { status: 200 })
      if (path === '/api/v1/customers' && init?.method === 'POST') return new Response(JSON.stringify(createdCustomer), { status: 201, headers: { ETag: '"created-etag"' } })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(createdCustomer), { status: 200, headers: { ETag: '"created-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/customers')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    expect(screen.getByLabelText('Filter by city')).toBeInTheDocument()
    await screen.getByRole('button', { name: 'New customer' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'New customer' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Legal name'), { target: { value: 'Created Customer' } })
    fireEvent.change(screen.getByLabelText('Trade name'), { target: { value: 'Created' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'created@example.com' } })
    fireEvent.change(screen.getByLabelText('Label *'), { target: { value: 'Head office' } })
    fireEvent.change(screen.getByLabelText('Address line 1 *'), { target: { value: 'Main street' } })
    fireEvent.change(screen.getByLabelText('City'), { target: { value: 'Madrid' } })
    const form = screen.getByRole('button', { name: 'Create customer' }).closest('form')!
    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })

    await waitFor(() => expect(window.location.pathname).toBe(`/customers/${customerId}`))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    expect(screen.queryByRole('button', { name: 'Save customer' })).not.toBeInTheDocument()
    expect(screen.getByRole('tab', { name: /Addresses 1/ })).toBeInTheDocument()

    const creation = fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/customers' && request?.method === 'POST')
    expect(creation).toBeDefined()
    const request = creation?.[1] as RequestInit
    expect(request.credentials).toBe('include')
    expect(request.headers).toEqual(expect.objectContaining({ 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-create' }))
    expect((request.headers as Record<string, string>)['Idempotency-Key']).toMatch(/^[0-9a-f-]{36}$/i)
    expect(JSON.parse(request.body as string)).toEqual(expect.objectContaining({
      legalName: 'Created Customer', tradeName: 'Created', email: 'created@example.com',
      addresses: [{ label: 'Head office', addressLine1: 'Main street', addressLine2: null, addressLine3: null, locality: 'Madrid', province: null, postalCode: null, countryCode: null, isPrimary: true, coordinates: null }],
    }))
  })

  it('localizes the customer creation button before, during and after a failed submission', async () => {
    const { fetchMock } = mockNavigationApi([])
    const navigationFetch = fetchMock.getMockImplementation()!
    let resolveCreate!: (response: Response) => void
    const pendingCreate = new Promise<Response>(resolve => { resolveCreate = resolve })
    fetchMock.mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/api/v1/auth/me') {
        return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER', preferredLanguage: 'es-ES' }))
      }
      if (path.startsWith('/api/v1/customers/duplicate-check?')) return new Response(JSON.stringify([]))
      if (path === '/api/v1/customers' && init?.method === 'POST') return pendingCreate
      return navigationFetch(input, init)
    })

    window.history.replaceState({}, '', '/customers/new')
    render(<App />)

    const dialog = await screen.findByRole('dialog', { name: 'Nuevo cliente' })
    fireEvent.change(within(dialog).getByLabelText('Razón social'), { target: { value: 'Fictional Customer' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Crear cliente' }))
    expect(await within(dialog).findByRole('button', { name: 'Creando cliente…' })).toBeDisabled()

    resolveCreate(new Response(JSON.stringify({ code: 'validation_error' }), { status: 422 }))
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Revisa los campos resaltados e inténtalo de nuevo.')
    expect(within(dialog).getByRole('button', { name: 'Crear cliente' })).toBeEnabled()
  })

  it('closes the new customer form on the first click', async () => {
    mockNavigationApi([])
    window.history.replaceState({}, '', '/customers/new')
    render(<App />)

    const dialog = await screen.findByRole('dialog', { name: 'New customer' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }))

    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    expect(screen.queryByRole('dialog', { name: 'New customer' })).not.toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'New customer' }))
    await waitFor(() => expect(window.location.pathname).toBe('/customers/new'))
    const reopenedDialog = await screen.findByRole('dialog', { name: 'New customer' })
    fireEvent.click(within(reopenedDialog).getByRole('button', { name: 'Close form' }))
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    expect(screen.queryByRole('dialog', { name: 'New customer' })).not.toBeInTheDocument()
  })

  it('uses an in-app confirmation when duplicate checking finds a customer', async () => {
    const customerId = '00000000-0000-0000-0000-000000000019'
    const createdCustomer = { id: customerId, legalName: 'Potential Duplicate', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let duplicateChecks = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers/duplicate-check?')) { duplicateChecks++; return new Response(JSON.stringify([{ legalName: 'Existing Customer' }]), { status: 200 }) }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-duplicate' }), { status: 200 })
      if (path === '/api/v1/customers' && init?.method === 'POST') return new Response(JSON.stringify(createdCustomer), { status: 201, headers: { ETag: '"created-etag"' } })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(createdCustomer), { status: 200, headers: { ETag: '"created-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/customers/new')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'New customer' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Legal name'), { target: { value: 'Potential Duplicate' } })
    const form = screen.getByRole('button', { name: 'Create customer' }).closest('form')!

    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })
    const dialog = await screen.findByRole('dialog', { name: 'Possible duplicate customer: Existing Customer. Continue?' })
    expect(dialog).toHaveTextContent('A matching customer was found.')
    expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus()
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/customers' && request?.method === 'POST')).toBe(false)
    await within(dialog).getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Possible duplicate customer: Existing Customer. Continue?' })).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create customer' })).toHaveFocus())
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/customers' && request?.method === 'POST')).toBe(false)

    await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })
    const secondDialog = await screen.findByRole('dialog', { name: 'Possible duplicate customer: Existing Customer. Continue?' })
    await within(secondDialog).getByRole('button', { name: 'Continue' }).click()
    await waitFor(() => expect(window.location.pathname).toBe(`/customers/${customerId}`))
    expect(duplicateChecks).toBe(2)
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === '/api/v1/customers' && request?.method === 'POST')).toHaveLength(1)
  })

  it('creates a new address from the customer Addresses tab and refreshes the detail', async () => {
    const customerId = '00000000-0000-0000-0000-000000000015'
    const address = { id: '00000000-0000-0000-0000-000000000016', customerId, label: 'Office', addressLine1: 'Second street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Barcelona', province: null, countryCode: 'ES', isPrimary: false }
    const customer = { id: customerId, legalName: 'Existing Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let addressCreated = false
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) {
        const currentCustomer = addressCreated ? { ...customer, addresses: [address] } : customer
        return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: addressCreated ? '"address-etag-2"' : '"address-etag-1"' } })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-address' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses` && init?.method === 'POST') {
        addressCreated = true
        return new Response(JSON.stringify(address), { status: 201 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await screen.getByRole('tab', { name: /Addresses 0/ }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    expect(screen.queryByRole('navigation', { name: 'Address pagination' })).not.toBeInTheDocument()

    expect(screen.queryByLabelText('Label *')).not.toBeInTheDocument()
    const addAddressButton = screen.getByRole('button', { name: 'Add address' })
    await addAddressButton.click()
    const addressForm = screen.getByRole('button', { name: 'Add address' }).closest('form')!
    await waitFor(() => expect(screen.getByLabelText('Label *')).toHaveFocus())
    await waitFor(() => {
      expect(screen.getByRole('dialog', { name: 'Create address' })).toBeInTheDocument()
      expect(screen.queryByRole('button', { name: 'Delete customer' })).not.toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Back to customers' })).toBeDisabled()
      expect(screen.getByRole('tab', { name: 'General' })).toBeDisabled()
      expect(screen.getByRole('tab', { name: /Addresses 0/ })).toBeDisabled()
      expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
      expect(screen.getByRole('button', { name: 'Change password' })).toBeDisabled()
      expect(screen.getByRole('button', { name: 'Sign out' })).toBeDisabled()
    })
    const attemptedPath = `${window.location.pathname}${window.location.search}`
    window.history.pushState({}, '', '/customers')
    window.dispatchEvent(new PopStateEvent('popstate'))
    expect(`${window.location.pathname}${window.location.search}`).toBe(attemptedPath)
    const primaryCheckbox = within(addressForm).getByLabelText('Primary')
    expect(within(addressForm).getByText('Primary').closest('label')).toHaveAttribute('for', primaryCheckbox.getAttribute('id'))
    fireEvent.click(within(addressForm).getByText('Primary'))
    expect(primaryCheckbox).toBeChecked()
    fireEvent.click(within(addressForm).getByText('Primary'))
    expect(primaryCheckbox).not.toBeChecked()
    fireEvent.change(within(addressForm).getByLabelText('Label *'), { target: { value: 'Office' } })
    fireEvent.change(within(addressForm).getByLabelText('Address line 1 *'), { target: { value: 'Second street' } })
    fireEvent.change(within(addressForm).getByLabelText('City'), { target: { value: 'Barcelona' } })
    await waitFor(() => expect(within(addressForm).getByLabelText('Latitude')).toBeInTheDocument())
    fireEvent.change(within(addressForm).getByLabelText('Latitude'), { target: { value: '41.3879' } })
    await act(async () => { fireEvent.submit(addressForm); await Promise.resolve(); await Promise.resolve() })
    expect(screen.getAllByRole('alert').some(alert => alert.textContent?.includes('Enter both valid latitude and longitude'))).toBe(true)
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses` && request?.method === 'POST')).toHaveLength(0)
    fireEvent.change(within(addressForm).getByLabelText('Longitude'), { target: { value: '2.1699' } })
    await act(async () => { fireEvent.submit(addressForm); await Promise.resolve(); await Promise.resolve() })

    await waitFor(() => expect(screen.getByText('Second street')).toBeInTheDocument())
    expect(screen.getByRole('tab', { name: /Addresses 1/ })).toBeInTheDocument()
    expect(screen.queryByLabelText('Label *')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Add address' })).toHaveFocus()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    expect(screen.getByRole('button', { name: 'Back to customers' })).not.toBeDisabled()
    expect(screen.getByRole('tab', { name: 'General' })).not.toBeDisabled()
    const creation = fetchMock.mock.calls.find(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses` && request?.method === 'POST')
    expect(creation).toBeDefined()
    const request = creation?.[1] as RequestInit
    expect(request.credentials).toBe('include')
    expect(request.headers).toEqual(expect.objectContaining({ 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-address', 'If-Match': '"address-etag-1"' }))
    expect((request.headers as Record<string, string>)['Idempotency-Key']).toMatch(/^[0-9a-f-]{36}$/i)
    expect(JSON.parse(request.body as string)).toEqual({ label: 'Office', addressLine1: 'Second street', addressLine2: null, addressLine3: null, locality: 'Barcelona', province: null, postalCode: null, countryCode: null, isPrimary: false, coordinates: { latitude: 41.3879, longitude: 2.1699 } })
  })

  it('cancels address creation without writing and keeps rejected drafts open', async () => {
    const customerId = '00000000-0000-0000-0000-000000000030'
    const customer = { id: customerId, legalName: 'Address Draft Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let postCount = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"draft-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-draft' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses` && init?.method === 'POST') {
        postCount++
        return new Response(JSON.stringify({ title: 'Validation failed', detail: 'The address could not be created.' }), { status: 422, headers: { 'Content-Type': 'application/problem+json' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    const addAddressButton = screen.getByRole('button', { name: 'Add address' })
    await addAddressButton.click()
    const form = screen.getByRole('button', { name: 'Add address' }).closest('form')!
    fireEvent.change(within(form).getByLabelText('Label *'), { target: { value: 'Discarded office' } })
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled())
    await within(form).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.queryByLabelText('Label *')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Add address' })).toHaveFocus()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    expect(postCount).toBe(0)

    await screen.getByRole('button', { name: 'Add address' }).click()
    const retryForm = screen.getByRole('button', { name: 'Add address' }).closest('form')!
    fireEvent.change(within(retryForm).getByLabelText('Label *'), { target: { value: 'Retained office' } })
    fireEvent.change(within(retryForm).getByLabelText('Address line 1 *'), { target: { value: 'Retained street' } })
    fireEvent.submit(retryForm)
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Review the highlighted fields and try again.'))
    expect(screen.getByLabelText('Label *')).toHaveValue('Retained office')
    expect(screen.getByLabelText('Address line 1 *')).toHaveValue('Retained street')
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Back to customers' })).toBeDisabled()
    expect(screen.getByRole('tab', { name: 'General' })).toBeDisabled()
    expect(postCount).toBe(1)
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses` && request?.method === 'POST')).toHaveLength(1)
    await within(screen.getByRole('button', { name: 'Add address' }).closest('form')!).getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
  })

  it('creates multiple addresses sequentially and preserves the complete collection', async () => {
    const customerId = '00000000-0000-0000-0000-000000000017'
    type AddressFixture = { id: string; customerId: string; label: string | null; addressLine1: string | null; addressLine2: string | null; addressLine3: string | null; postalCode: string | null; locality: string | null; province: string | null; countryCode: string; isPrimary: boolean }
    const initialAddress: AddressFixture = { id: '00000000-0000-0000-0000-000000000018', customerId, label: 'Head office', addressLine1: 'Initial street', addressLine2: null, addressLine3: null, postalCode: '28001', locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: true }
    const customer = { id: customerId, legalName: 'Multi Address Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [initialAddress] }
    let currentAddresses = [initialAddress]
    let currentEtag = '"multi-etag-1"'
    const addressPayloads: Array<{ path: string; request: RequestInit; body: Record<string, unknown> }> = []
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify({ ...customer, addresses: currentAddresses }), { status: 200, headers: { ETag: currentEtag } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-multi' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses` && init?.method === 'POST') {
        const body = JSON.parse(init.body as string) as Record<string, unknown>
      const nextAddress: AddressFixture = { id: `00000000-0000-0000-0000-0000000000${19 + currentAddresses.length}`, customerId, label: body.label as string | null, addressLine1: body.addressLine1 as string | null, addressLine2: body.addressLine2 as string | null, addressLine3: body.addressLine3 as string | null, postalCode: body.postalCode as string | null, locality: body.locality as string | null, province: body.province as string | null, countryCode: body.countryCode as string, isPrimary: body.isPrimary as boolean }
        addressPayloads.push({ path, request: init, body })
        currentAddresses = [...currentAddresses, nextAddress]
        currentEtag = `"multi-etag-${currentAddresses.length}"`
        return new Response(JSON.stringify(nextAddress), { status: 201, headers: { ETag: currentEtag } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await screen.getByRole('tab', { name: /Addresses 1/ }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())

    const createAddress = async (label: string, addressLine: string, locality: string, count: number) => {
      await screen.getByRole('button', { name: 'Add address' }).click()
      const form = screen.getByRole('button', { name: 'Add address' }).closest('form')!
      fireEvent.change(within(form).getByLabelText('Label *'), { target: { value: label } })
      fireEvent.change(within(form).getByLabelText('Address line 1 *'), { target: { value: addressLine } })
      fireEvent.change(within(form).getByLabelText('City'), { target: { value: locality } })
      await act(async () => { fireEvent.submit(form); await Promise.resolve(); await Promise.resolve() })
      await waitFor(() => expect(screen.getByRole('tab', { name: new RegExp(`Addresses ${count}`) })).toBeInTheDocument())
      expect(screen.queryByLabelText('Label *')).not.toBeInTheDocument()
    }

    await createAddress('Warehouse', 'Second street', 'Barcelona', 2)
    await createAddress('Branch', 'Third street', 'Valencia', 3)
    await screen.getByRole('tab', { name: 'General' }).click()
    await screen.getByRole('tab', { name: /Addresses 3/ }).click()
    await waitFor(() => expect(screen.getByText('Initial street')).toBeInTheDocument())
    expect(screen.getAllByText('Initial street')).toHaveLength(1)
    expect(screen.getAllByText('Second street')).toHaveLength(1)
    expect(screen.getAllByText('Third street')).toHaveLength(1)

    expect(addressPayloads).toHaveLength(2)
    expect(addressPayloads.map(item => item.path)).toEqual([`/api/v1/customers/${customerId}/addresses`, `/api/v1/customers/${customerId}/addresses`])
    expect(addressPayloads.map(item => item.request.headers && (item.request.headers as Record<string, string>)['If-Match'])).toEqual(['"multi-etag-1"', '"multi-etag-2"'])
    expect(addressPayloads.map(item => item.body)).toEqual([
      { label: 'Warehouse', addressLine1: 'Second street', addressLine2: null, addressLine3: null, locality: 'Barcelona', province: null, postalCode: null, countryCode: null, isPrimary: false, coordinates: null },
      { label: 'Branch', addressLine1: 'Third street', addressLine2: null, addressLine3: null, locality: 'Valencia', province: null, postalCode: null, countryCode: null, isPrimary: false, coordinates: null },
    ])
    expect(new Set(addressPayloads.map(item => (item.request.headers as Record<string, string>)['Idempotency-Key']).filter(Boolean)).size).toBe(2)
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === `/api/v1/customers/${customerId}` && (!request || request.method === undefined))).toHaveLength(3)
  })

  it('keeps the collection intact after a failed address deletion and removes only the selected address after retry', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    const customerId = '00000000-0000-0000-0000-000000000020'
    const addresses = [
      { id: '00000000-0000-0000-0000-000000000021', customerId, label: 'Head office', addressLine1: 'Initial street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: true },
      { id: '00000000-0000-0000-0000-000000000022', customerId, label: 'Warehouse', addressLine1: 'Second street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Barcelona', province: null, countryCode: 'ES', isPrimary: false },
      { id: '00000000-0000-0000-0000-000000000023', customerId, label: 'Branch', addressLine1: 'Third street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Valencia', province: null, countryCode: 'ES', isPrimary: false },
    ]
    const customer = { id: customerId, legalName: 'Deletion Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses }
    let currentAddresses = addresses
    let currentEtag = '"delete-etag-1"'
    let deleteAttempts = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify({ ...customer, addresses: currentAddresses }), { status: 200, headers: { ETag: currentEtag } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-delete' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses/${addresses[1].id}` && init?.method === 'DELETE') {
        deleteAttempts++
        if (deleteAttempts === 1) return new Response(JSON.stringify({ title: 'Precondition Failed', detail: 'The customer has changed. Reload and retry.' }), { status: 412, headers: { 'Content-Type': 'application/problem+json' } })
        currentAddresses = currentAddresses.filter(address => address.id !== addresses[1].id)
        currentEtag = '"delete-etag-2"'
        return new Response(null, { status: 204, headers: { ETag: currentEtag } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Direcciones' })).toBeInTheDocument())
    const secondAddressCard = screen.getByText('Second street').closest('li')!
    await within(secondAddressCard).getByRole('button', { name: 'Eliminar dirección' }).click()
    const firstDialog = screen.getByRole('dialog', { name: '¿Eliminar esta dirección?' })
    expect(firstDialog).toHaveTextContent('Esta acción no se puede deshacer.')
    expect(document.activeElement).toBe(within(firstDialog).getByRole('button', { name: 'Cancelar' }))
    expect(deleteAttempts).toBe(0)
    await within(firstDialog).getByRole('button', { name: 'Cancelar' }).click()
    expect(screen.queryByRole('dialog', { name: '¿Eliminar esta dirección?' })).not.toBeInTheDocument()
    await waitFor(() => expect(within(secondAddressCard).getByRole('button', { name: 'Eliminar dirección' })).toHaveFocus())
    expect(deleteAttempts).toBe(0)

    await within(secondAddressCard).getByRole('button', { name: 'Eliminar dirección' }).click()
    await within(screen.getByRole('dialog', { name: '¿Eliminar esta dirección?' })).getByRole('button', { name: 'Eliminar' }).click()
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Otra persona ha cambiado este registro.'))
    expect(screen.getByText('Initial street')).toBeInTheDocument()
    expect(screen.getByText('Second street')).toBeInTheDocument()
    expect(screen.getByText('Third street')).toBeInTheDocument()

    const retryCard = screen.getByText('Second street').closest('li')!
    await within(retryCard).getByRole('button', { name: 'Eliminar dirección' }).click()
    await within(screen.getByRole('dialog', { name: '¿Eliminar esta dirección?' })).getByRole('button', { name: 'Eliminar' }).click()
    await waitFor(() => expect(screen.queryByText('Second street')).not.toBeInTheDocument())
    expect(screen.getByText('Initial street')).toBeInTheDocument()
    expect(screen.getByText('Third street')).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: /Direcciones 2/ })).toBeInTheDocument()
    const deleteCalls = fetchMock.mock.calls.filter(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses/${addresses[1].id}` && request?.method === 'DELETE')
    expect(deleteCalls).toHaveLength(2)
    expect((deleteCalls[0][1] as RequestInit).headers).toEqual({ 'X-CSRF-TOKEN': 'csrf-delete', 'If-Match': '"delete-etag-1"' })
  })

  it('edits one address without changing the other addresses', async () => {
    const customerId = '00000000-0000-0000-0000-000000000024'
    const addEventListenerSpy = vi.spyOn(window, 'addEventListener')
    const addresses = [
      { id: '00000000-0000-0000-0000-000000000025', customerId, label: 'Head office', addressLine1: 'Initial street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: true },
      { id: '00000000-0000-0000-0000-000000000026', customerId, label: 'Warehouse', addressLine1: 'Second street', addressLine2: 'Suite 4', addressLine3: 'Building B', postalCode: '08001', locality: 'Barcelona', province: 'Barcelona', countryCode: 'ES', isPrimary: false },
      { id: '00000000-0000-0000-0000-000000000027', customerId, label: 'Branch', addressLine1: 'Third street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Valencia', province: null, countryCode: 'ES', isPrimary: false },
    ]
    const customer = { id: customerId, legalName: 'Edit Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses }
    let currentAddresses = addresses
    let currentEtag = '"edit-etag-1"'
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }, { code: 'FR', name: 'France' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify({ ...customer, addresses: currentAddresses }), { status: 200, headers: { ETag: currentEtag } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-edit' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses/${addresses[1].id}` && init?.method === 'PATCH') {
        const body = JSON.parse(init.body as string) as Record<string, string | boolean | null>
        currentAddresses = currentAddresses.map(address => address.id === addresses[1].id ? { ...address, ...body } : address)
        currentEtag = '"edit-etag-2"'
        return new Response(JSON.stringify(currentAddresses[1]), { status: 200, headers: { ETag: currentEtag } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    const secondAddressCard = screen.getByText('Second street').closest('li')!
    const addressColumns = secondAddressCard.querySelectorAll('.address-lines-column')
    expect(addressColumns).toHaveLength(2)
    expect(addressColumns[0]).toHaveTextContent('Second street')
    expect(addressColumns[0]).toHaveTextContent('Suite 4')
    expect(addressColumns[0]).toHaveTextContent('Building B')
    expect(addressColumns[1]).toHaveTextContent('City: Barcelona')
    expect(addressColumns[1]).toHaveTextContent('Province: Barcelona')
    expect(addressColumns[1]).toHaveTextContent('Postal code: 08001')
    expect(addressColumns[1]).toHaveTextContent('Country: Spain')
    await within(secondAddressCard).getByRole('button', { name: 'Edit address' }).click()
    const secondAddressForm = screen.getByDisplayValue('Second street').closest('form')!
    await waitFor(() => expect(screen.getByRole('dialog', { name: 'Edit address' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Back to customers' })).toBeDisabled()
    expect(screen.getByRole('tab', { name: 'General' })).toBeDisabled()
    expect(screen.getByRole('tab', { name: /Addresses/ })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Add address' })).toBeDisabled()
    expect(within(screen.getByText('Head office').closest('li')!).getByRole('button', { name: 'Edit address' })).toBeDisabled()
    expect(within(screen.getByText('Head office').closest('li')!).getByRole('button', { name: 'Delete address' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Change password' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Sign out' })).not.toBeDisabled()
    expect(within(secondAddressForm).getByRole('button', { name: 'Delete address' })).toBeDisabled()
    fireEvent.change(within(secondAddressForm).getByLabelText('Label *'), { target: { value: 'Warehouse pending' } })
    expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled()
    const attemptedPath = `${window.location.pathname}${window.location.search}`
    window.history.pushState({}, '', '/customers')
    window.dispatchEvent(new PopStateEvent('popstate'))
    expect(`${window.location.pathname}${window.location.search}`).toBe(attemptedPath)
    const historyDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(historyDialog).getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(addEventListenerSpy.mock.calls.some(([type]) => type === 'beforeunload')).toBe(true))
    const beforeUnloadRegistration = addEventListenerSpy.mock.calls.filter(([type]) => type === 'beforeunload').at(-1)
    expect(beforeUnloadRegistration).toBeDefined()
    const beforeUnloadEvent = { preventDefault: vi.fn(), returnValue: '' } as unknown as BeforeUnloadEvent
    ;(beforeUnloadRegistration?.[1] as EventListener)(beforeUnloadEvent)
    expect(beforeUnloadEvent.preventDefault).toHaveBeenCalled()
    expect(within(secondAddressForm).getByLabelText('Label *')).toHaveValue('Warehouse pending')
    expect(within(secondAddressForm).getByLabelText('Address line 2')).toHaveValue('Suite 4')
    expect(within(secondAddressForm).getByLabelText('Address line 3')).toHaveValue('Building B')
    expect(within(secondAddressForm).getByLabelText('Province')).toHaveValue('Barcelona')
    expect(within(secondAddressForm).getByLabelText('Postal code')).toHaveValue('08001')
    const primaryCheckbox = within(secondAddressForm).getByLabelText('Primary')
    expect(primaryCheckbox).toHaveAttribute('id')
    expect(within(secondAddressForm).getByText('Primary').closest('label')).toHaveAttribute('for', primaryCheckbox.getAttribute('id'))
    fireEvent.click(within(secondAddressForm).getByText('Primary'))
    expect(primaryCheckbox).toBeChecked()
    fireEvent.click(within(secondAddressForm).getByText('Primary'))
    expect(primaryCheckbox).not.toBeChecked()
    expect(within(secondAddressForm).getByLabelText('Country')).toHaveProperty('tagName', 'SELECT')
    expect(within(secondAddressForm).getByLabelText('Country').closest('form')).toHaveClass('address-edit-form')
    fireEvent.change(within(secondAddressForm).getByLabelText('Label *'), { target: { value: 'Warehouse updated' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Address line 1 *'), { target: { value: 'Updated street' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Address line 2'), { target: { value: 'Suite 5' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Address line 3'), { target: { value: 'Building C' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('City'), { target: { value: 'Girona' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Province'), { target: { value: 'Girona' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Postal code'), { target: { value: '17001' } })
    fireEvent.change(within(secondAddressForm).getByLabelText('Country'), { target: { value: 'FR' } })
    await within(secondAddressForm).getByRole('button', { name: 'Save address' }).click()
    await waitFor(() => expect(screen.getByText('Updated street')).toBeInTheDocument())
    expect(screen.getByText('Initial street')).toBeInTheDocument()
    expect(screen.getByText('Third street')).toBeInTheDocument()
    expect(screen.getByRole('tab', { name: 'General' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Add address' })).not.toBeDisabled()
    const patchCall = fetchMock.mock.calls.find(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses/${addresses[1].id}` && request?.method === 'PATCH')
    expect(patchCall).toBeDefined()
    const request = patchCall?.[1] as RequestInit
    expect(request.headers).toEqual({ 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': 'csrf-edit', 'If-Match': '"edit-etag-1"' })
    expect(JSON.parse(request.body as string)).toEqual({ label: 'Warehouse updated', addressLine1: 'Updated street', addressLine2: 'Suite 5', addressLine3: 'Building C', locality: 'Girona', province: 'Girona', postalCode: '17001', countryCode: 'FR', isPrimary: false, coordinates: null })

    const thirdAddressCard = screen.getByText('Third street').closest('li')!
    await within(thirdAddressCard).getByRole('button', { name: 'Edit address' }).click()
    const thirdAddressForm = screen.getByDisplayValue('Third street').closest('form')!
    fireEvent.change(within(thirdAddressForm).getByLabelText('Label *'), { target: { value: '' } })
    fireEvent.submit(thirdAddressForm)
    expect(screen.getByRole('alert')).toHaveTextContent('Label and address line 1 are required.')
    expect(fetchMock.mock.calls.filter(([input, call]) => String(input).includes('/addresses/') && call?.method === 'PATCH')).toHaveLength(1)
    await within(thirdAddressForm).getByRole('button', { name: 'Cancel' }).click()
    const discardAddressDialog = screen.getByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(discardAddressDialog).getByRole('button', { name: 'Discard changes' }).click()
    expect(screen.getByText('Third street')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('tab', { name: 'General' })).not.toBeDisabled())
    expect(screen.getByRole('button', { name: 'Add address' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled()
  })

  it('keeps address editing active after a failed save and blocks duplicate admin writes', async () => {
    const customerId = '00000000-0000-0000-0000-000000000030'
    const address = { id: '00000000-0000-0000-0000-000000000031', customerId, label: 'Office', addressLine1: 'Initial street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: true }
    const customer = { id: customerId, legalName: 'Admin Edit Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [address] }
    let patchCount = 0
    let resolveFirstPatch!: (response: Response) => void
    const firstPatch = new Promise<Response>(resolve => { resolveFirstPatch = resolve })
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"admin-edit-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-admin-edit' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses/${address.id}` && init?.method === 'PATCH') {
        patchCount++
        return patchCount === 1 ? firstPatch : new Response(JSON.stringify(address), { status: 200, headers: { ETag: '"admin-edit-etag-2"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    const card = screen.getByText('Initial street').closest('li')!
    await within(card).getByRole('button', { name: 'Edit address' }).click()
    const form = screen.getByDisplayValue('Initial street').closest('form')!
    fireEvent.change(within(form).getByLabelText('Address line 1 *'), { target: { value: 'Draft street' } })
    expect(screen.getByRole('button', { name: 'Delete customer' })).toBeDisabled()

    const saveAddress = within(form).getByRole('button', { name: 'Save address' })
    fireEvent.click(saveAddress)
    fireEvent.click(saveAddress)
    await waitFor(() => expect(patchCount).toBe(1))
    expect(saveAddress).toBeDisabled()
    resolveFirstPatch(new Response(JSON.stringify({ title: 'Conflict' }), { status: 409 }))
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('This record changed elsewhere.'))
    expect(screen.getByDisplayValue('Draft street')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Save address' })).not.toBeDisabled()

    await screen.getByRole('button', { name: 'Save address' }).click()
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save address' })).not.toBeInTheDocument())
    expect(patchCount).toBe(2)
    expect(screen.getByRole('button', { name: 'Delete customer' })).not.toBeDisabled()
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input).includes('/addresses/') && request?.method === 'PATCH')).toHaveLength(2)
  })

  it('does not submit a second address while the first creation is pending', async () => {
    const customerId = '00000000-0000-0000-0000-000000000028'
    const customer = { id: customerId, legalName: 'Pending Address Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const createdAddress = { id: '00000000-0000-0000-0000-000000000029', customerId, label: 'Office', addressLine1: 'Pending street', addressLine2: null, addressLine3: null, postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: false }
    let addressCreated = false
    let postCount = 0
    let resolvePost!: (response: Response) => void
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify({ ...customer, addresses: addressCreated ? [createdAddress] : [] }), { status: 200, headers: { ETag: addressCreated ? '"pending-etag-2"' : '"pending-etag-1"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-pending' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/addresses` && init?.method === 'POST') {
        postCount++
        return new Promise<Response>(resolve => { resolvePost = response => { addressCreated = true; resolve(response) } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Add address' }).click()
    const form = screen.getByRole('button', { name: 'Add address' }).closest('form')!
    fireEvent.change(within(form).getByLabelText('Label *'), { target: { value: 'Office' } })
    fireEvent.change(within(form).getByLabelText('Address line 1 *'), { target: { value: 'Pending street' } })
    fireEvent.change(within(form).getByLabelText('City'), { target: { value: 'Madrid' } })
    fireEvent.click(within(form).getByRole('button', { name: 'Add address' }))
    fireEvent.submit(form)
    await waitFor(() => expect(postCount).toBe(1))
    expect(within(form).getByRole('button', { name: 'Adding address…' })).toBeDisabled()
    expect(within(form).getByRole('button', { name: 'Cancel' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(postCount).toBe(1)

    resolvePost(new Response(JSON.stringify(createdAddress), { status: 201 }))
    await waitFor(() => expect(screen.getByText('Pending street')).toBeInTheDocument())
    expect(screen.queryByLabelText('Label *')).not.toBeInTheDocument()
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === `/api/v1/customers/${customerId}/addresses` && request?.method === 'POST')).toHaveLength(1)
  })

  it('shows the admin deletion confirmation and deletes only after confirmation', async () => {
    const customerId = '00000000-0000-0000-0000-000000000012'
    const customer = { id: customerId, legalName: 'Permanent Customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && init?.method === 'DELETE') return new Response(null, { status: 204 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Delete customer' }).click()
    expect(screen.getByRole('dialog', { name: 'Delete customer?' })).toHaveTextContent('Permanent Customer')

    await within(screen.getByRole('dialog', { name: 'Delete customer?' })).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.queryByRole('dialog', { name: 'Delete customer?' })).not.toBeInTheDocument()
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === `/api/v1/customers/${customerId}` && request?.method === 'DELETE')).toBe(false)

    await screen.getByRole('button', { name: 'Delete customer' }).click()
    await within(screen.getByRole('dialog', { name: 'Delete customer?' })).getByRole('button', { name: 'Delete' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    const deletion = fetchMock.mock.calls.find(([input, request]) => String(input) === `/api/v1/customers/${customerId}` && request?.method === 'DELETE')
    expect(deletion).toBeDefined()
    expect((deletion?.[1] as RequestInit).headers).toEqual({ 'X-CSRF-TOKEN': 'csrf-token', 'If-Match': '"customer-etag"' })
  })

  it('allows an administrator to revoke a pending invitation', async () => {
    window.history.replaceState({}, '', '/admin/invitations')
    const invitationId = '00000000-0000-0000-0000-000000000001'
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0));
    (await screen.findByRole('button', { name: 'Revoke invitation' })).click()

    await waitFor(() => expect(screen.queryByRole('button', { name: 'Revoke invitation' })).not.toBeInTheDocument())
    const revokeCall = fetchMock.mock.calls.find(([input]) => input === `/api/v1/admin/invitations/${invitationId}/revoke`)
    expect(revokeCall).toBeDefined()
  })

  it('shows the failed invitation notification and allows an administrator to resend it', async () => {
    window.history.replaceState({}, '', '/admin/invitations')
    const invitationId = '00000000-0000-0000-0000-000000000003'
    let resolveResend!: (response: Response) => void
    const resend = new Promise<Response>(resolve => { resolveResend = resolve })
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z', lastInvitationEmailAttemptAtUtc: '2026-01-01T00:00:00Z', lastInvitationEmailDeliveryStatus: 'FAILED' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockReturnValueOnce(resend)
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    const resendButton = await screen.findByRole('button', { name: 'Resend invitation email' })
    expect(resendButton).toBeInTheDocument()
    await resendButton.click()

    expect(await screen.findByRole('status', { name: 'Resending invitation email...' })).toBeInTheDocument()
    resolveResend(new Response(JSON.stringify({ invitationId, status: 'SENT', lastAttemptAtUtc: '2026-01-01T00:01:00Z' }), { status: 200 }))
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('accepted by the configured SMTP server'))
    expect(fetchMock.mock.calls.some(([input]) => input === `/api/v1/admin/invitations/${invitationId}/resend`)).toBe(true)
  })

  it('warns when a pending invitation notification is stale and may be duplicated', async () => {
    window.history.replaceState({}, '', '/admin/invitations')
    const invitationId = '00000000-0000-0000-0000-000000000004'
    const staleAttempt = new Date(Date.now() - 61_000).toISOString()
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z', lastInvitationEmailAttemptAtUtc: staleAttempt, lastInvitationEmailDeliveryStatus: 'PENDING' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    await waitFor(() => expect(screen.getByRole('note')).toHaveTextContent('resending may produce a duplicate email'))
    expect(screen.getByRole('button', { name: 'Resend invitation email' })).toBeInTheDocument()
  })

  it('clears the invitation form after a successful creation without showing an error', async () => {
    window.history.replaceState({}, '', '/admin/invitations')
    const invitationId = '00000000-0000-0000-0000-000000000002'
    let resolveInvitationCreation!: (response: Response) => void
    const invitationCreation = new Promise<Response>(resolve => { resolveInvitationCreation = resolve })
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockReturnValueOnce(invitationCreation)
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Invitations' })).toBeInTheDocument())
    const emailInput = screen.getByLabelText('Invite email')
    fireEvent.change(emailInput, { target: { value: 'member@example.com' } })
    fireEvent.submit(emailInput.closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending invitation email...' })).toBeInTheDocument()
    resolveInvitationCreation(new Response(JSON.stringify({ id: invitationId }), { status: 201 }))
    await waitFor(() => expect(screen.getByText('The invitation was created. An email delivery attempt was made; the recipient can open the email link and request an OTP.')).toBeInTheDocument())
    expect(emailInput).toHaveValue('')
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()

    await screen.getByRole('button', { name: 'Customers' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    expect(screen.queryByText('The invitation was created. An email delivery attempt was made; the recipient can open the email link and request an OTP.')).not.toBeInTheDocument()
  })

  it.each(['logout', 'expiry', 'late'] as const)('isolates authenticated invitation notices on %s', async ending => {
    serverStateCache.clear()
    window.history.replaceState({}, '', '/admin/invitations')
    const spanish = ending === 'logout'
    const id = '00000000-0000-0000-0000-000000000752'
    const invitation = { id, email: 'member@example.test', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z',
      expiresAtUtc: '2026-01-31T00:00:00Z', lastInvitationEmailDeliveryStatus: 'SENT' }
    const json = (data: unknown, status = 200) => new Response(JSON.stringify(data), { status })
    let releaseInvitation!: (response: Response) => void
    let newIdentity = false
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return json({ status: 'Healthy' })
      if (path === '/api/v1/auth/bootstrap/status') return json({ available: false })
      if (path === '/api/v1/auth/me') return json(newIdentity
        ? { id: 'other-user', email: 'other@example.test', displayName: 'New user', role: 'MEMBER' }
        : { id: 'admin', email: 'admin@example.test', displayName: 'Admin', role: 'ADMIN', preferredLanguage: spanish ? 'es-ES' : 'en' })
      if (path === '/api/v1/auth/csrf') return json({ token: 'csrf' })
      if (path === '/api/v1/auth/logout') return new Response(null, { status: 204 })
      if (path === '/api/v1/auth/login') return ending === 'late'
        ? new Response(null, { status: 204 }) : json({ code: 'authentication_failed' }, 401)
      if (path === '/api/v1/admin/invitations' && init?.method === 'POST')
        return ending === 'late' ? new Promise<Response>(resolve => { releaseInvitation = resolve }) : json(invitation, 201)
      if (path === '/api/v1/admin/invitations/' + id + '/revoke') return new Response(null, { status: 401 })
      if (path.startsWith('/api/v1/admin/invitations?')) return json({ items: [invitation] })
      return json({ items: [], page: 1, pageSize: 5, total: 0, timelineReference: 'test-timeline' })
    })
    render(<App />)
    const field = await screen.findByLabelText(spanish ? 'Correo de invitación' : 'Invite email')
    fireEvent.change(field, { target: { value: 'member@example.test' } })
    fireEvent.submit(field.closest('form')!)
    const notice = spanish ? /Se ha creado la invitación/ : /The invitation was created/
    if (ending === 'late') await waitFor(() => expect(releaseInvitation).toBeDefined())
    else expect(await screen.findByText(notice)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: ending === 'expiry' ? 'Revoke invitation' : spanish ? 'Cerrar sesión' : 'Sign out' }))
    await screen.findByRole('heading', { name: spanish ? 'Iniciar sesión en Dictatia' : 'Sign in to Dictatia' })
    expect(screen.queryByText(notice)).not.toBeInTheDocument()
    expect(document.querySelector('.login-experience-message, .login-experience-error')).toBeNull()

    if (ending === 'late') {
      newIdentity = true
      fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'other@example.test' } })
      fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'TestPassword123!' } })
      fireEvent.submit(screen.getByLabelText('Email').closest('form')!)
      await waitFor(() => expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument())
      await act(async () => releaseInvitation(json(invitation, 201)))
      expect(screen.queryByText(notice)).not.toBeInTheDocument()
      expect(screen.queryByRole('status', { name: 'Sending invitation email...' })).not.toBeInTheDocument()
    } else if (spanish) {
      const form = document.querySelector('form.login-experience-form')!
      fireEvent.submit(form)
      expect(await screen.findByRole('alert')).toHaveTextContent('El correo electrónico o la contraseña no son correctos.')
    }
  })

  it('keeps administrator user actions in a wrapping row', async () => {
    window.history.replaceState({}, '', '/admin/users')
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: 'member', email: 'long-member@example.com', displayName: 'Member', role: 'MEMBER', isActive: true }] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    const action = await screen.findByRole('button', { name: 'Deactivate' })
    expect(action).toHaveClass('admin-list-action')
    expect(action.closest('li')).toHaveClass('admin-list-item')
  })

  it('keeps administration links out of the member shell and supports direct customer routes', async () => {
    const customerId = '00000000-0000-0000-0000-000000000011'
    const customer = { id: customerId, legalName: 'Direct Customer', tradeName: 'Direct', taxIdentifier: null, taxCountryCode: 'ES', email: 'contact@example.com', phone: null, website: null, notes: null, isActive: true, addresses: [] }
    window.history.replaceState({}, '', `/customers/${customerId}`)
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"direct-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    expect(screen.queryByRole('button', { name: 'Users' })).not.toBeInTheDocument()
    expect(window.location.pathname).toBe(`/customers/${customerId}`)
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    expect(window.location.search).toBe('?tab=addresses')
    expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'General information' })).not.toBeInTheDocument()
  })

  it('separates administrator pages while preserving browser navigation', async () => {
    window.history.replaceState({}, '', '/admin/invitations')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 })
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25') return new Response(JSON.stringify({ items: [{ id: 'inv', email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 })
      if (path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [{ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER', isActive: true }] }), { status: 200 })
      if (path.startsWith('/api/v1/admin/integrations?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, totalCount: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Invitations' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Users' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Users' })).toBeInTheDocument())
    expect(screen.queryByRole('heading', { name: 'Invitations' })).not.toBeInTheDocument()
    expect(window.location.pathname).toBe('/admin/users')
    await screen.getByRole('button', { name: 'Integrations' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Integrations' })).toBeInTheDocument())
    expect(screen.queryByRole('heading', { name: 'Users' })).not.toBeInTheDocument()
    const navigationIcons = [['Home', 'home'], ['Customers', 'users'], ['Commercial Groups', 'network'], ['Activities', 'calendar-clock'], ['Commitments', 'clipboard-check'], ['Users', 'user-cog'], ['Invitations', 'mail'], ['Integrations', 'plug']] as const
    for (const [label, icon] of navigationIcons) {
      const button = screen.getByRole('button', { name: label })
      expect(button).toHaveAttribute('title', label)
      const svg = button.querySelector(`[data-nav-icon="${icon}"]`)
      expect(svg).not.toBeNull()
      expect(svg).toHaveAttribute('width', '20')
      expect(svg).toHaveAttribute('height', '20')
      expect(svg).toHaveAttribute('stroke-width', '1.75')
    }
    expect(screen.getByRole('button', { name: 'Integrations' })).toHaveClass('active')
    await screen.getByRole('button', { name: 'Collapse navigation' }).click()
    expect(document.querySelector('.app-shell')).toHaveClass('sidebar-collapsed')
    expect(screen.getByRole('button', { name: 'Integrations' })).toHaveClass('active')
    for (const [label, icon] of navigationIcons) {
      const button = screen.getByRole('button', { name: label })
      expect(button).toHaveAttribute('title', label)
      const svg = button.querySelector(`[data-nav-icon="${icon}"]`)
      expect(svg).not.toBeNull()
      expect(svg).toHaveAttribute('width', '20')
      expect(svg).toHaveAttribute('height', '20')
      expect(svg).toHaveAttribute('stroke-width', '1.75')
    }
    window.history.back()
    window.dispatchEvent(new PopStateEvent('popstate'))
    await waitFor(() => expect(window.location.pathname).toBe('/admin/users'))
    expect(screen.getByRole('button', { name: 'Users' })).toHaveClass('active')
  })

  it('opens the independent Commitments workspace from the main navigation', async () => {
    window.history.replaceState({}, '', '/commitments')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Commitments' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Commitments' })).toHaveAttribute('aria-current', 'page')
    expect(screen.getByRole('button', { name: 'Commitments' }).querySelector('[data-nav-icon="clipboard-check"]')).not.toBeNull()
    expect(screen.getByText('No commitments match the selected filters.')).toBeInTheDocument()
  })

  it('uses the central navigation guard for a dirty commitment workspace form', async () => {
    window.history.replaceState({}, '', '/commitments')
    const commitment = {
      id: '00000000-0000-0000-0000-000000008301',
      description: 'Call customer',
      category: 'TASK',
      status: 'OPEN',
      assignedUserId: 'member',
      assignedUserDisplayName: 'Member',
      dueDate: null,
      activityId: null,
      customerId: null,
      createdAtUtc: '2026-10-20T10:00:00Z',
      updatedAtUtc: '2026-10-20T10:00:00Z',
      createdByUserId: 'member',
      createdByIntegrationId: null,
      updatedByUserId: 'member',
      updatedByIntegrationId: null,
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commitments?')) return new Response(JSON.stringify({ items: [commitment], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?section=')) return new Response(JSON.stringify({ items: [], nextCursor: null, hasMore: false }), { status: 200 })
      if (path.startsWith('/api/v1/users/active?')) return new Response(JSON.stringify({ items: [{ id: 'member', displayName: 'Member', email: 'member@example.com' }] }), { status: 200 })
      if (path === `/api/v1/commitments/${commitment.id}` && (!init || init.method === undefined)) return new Response(JSON.stringify(commitment), { status: 200, headers: { ETag: '"commitment-app-etag"' } })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getByText('Call customer')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Edit commitment' }).click()
    await screen.findByRole('button', { name: 'Save commitment' })
    fireEvent.change(screen.getByRole('textbox', { name: 'Description *' }), { target: { value: 'Changed draft' } })

    await screen.getByRole('button', { name: 'Customers' }).click()
    const discardDialog = await screen.findByRole('dialog', { name: 'Discard unsaved commitment changes?' })
    expect(window.location.pathname).toBe('/commitments')
    expect(screen.getByRole('textbox', { name: 'Description *' })).toHaveValue('Changed draft')

    await within(discardDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(window.location.pathname).toBe('/commitments')
    expect(screen.getByRole('textbox', { name: 'Description *' })).toHaveValue('Changed draft')

    await screen.getByRole('button', { name: 'Customers' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved commitment changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    expect(window.location.pathname).toBe('/customers')
    expect(screen.queryByRole('textbox', { name: 'Description *' })).not.toBeInTheDocument()
  })

  it('keeps password and sign-out actions accessible when the sidebar is collapsed', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-session-action' }), { status: 200 })
      if (path === '/api/v1/auth/logout' && init?.method === 'POST') return new Response(null, { status: 204 })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    const sessionIcons = [['Change password', 'key-round'], ['Sign out', 'log-out']] as const
    for (const [label, icon] of sessionIcons) {
      const button = screen.getByRole('button', { name: label })
      expect(button).toHaveAttribute('aria-label', label)
      expect(button).toHaveAttribute('title', label)
      expect(button.querySelector(`[data-nav-icon="${icon}"]`)).not.toBeNull()
      expect(button.querySelector('.nav-item-label')).toHaveTextContent(label)
    }

    await screen.getByRole('button', { name: 'Collapse navigation' }).click()
    expect(document.querySelector('.app-shell')).toHaveClass('sidebar-collapsed')
    for (const [label, icon] of sessionIcons) {
      const button = screen.getByRole('button', { name: label })
      expect(button).toHaveAttribute('title', label)
      const svg = button.querySelector(`[data-nav-icon="${icon}"]`)
      expect(svg).not.toBeNull()
      expect(svg).toHaveAttribute('width', '20')
      expect(svg).toHaveAttribute('height', '20')
      expect(svg).toHaveAttribute('stroke-width', '1.75')
    }

    await screen.getByRole('button', { name: 'Change password' }).click()
    expect(screen.getByRole('heading', { name: 'Change your password' })).toBeInTheDocument()
    await screen.getByRole('button', { name: 'Back' }).click()
    await waitFor(() => expect(screen.getAllByRole('navigation').length).toBeGreaterThan(0))
    await screen.getByRole('button', { name: 'Sign out' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input, init]) => String(input) === '/api/v1/auth/logout' && init?.method === 'POST')).toBe(true)
  })

  it.each(['MEMBER', 'ADMIN'] as const)('opens Commercial Groups for %s users', async role => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: role.toLowerCase(), email: role.toLowerCase() + '@example.com', displayName: role, role }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse()
      if (path === '/api/v1/admin/invitations?page=1&pageSize=25' || path === '/api/v1/admin/users?page=1&pageSize=25') return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Commercial Groups' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    expect(screen.getByLabelText('Search commercial groups').parentElement?.parentElement).toHaveClass('customer-filters', 'commercial-group-search')
    expect(screen.getByRole('button', { name: 'Commercial Groups' })).toHaveAttribute('aria-current', 'page')
  })

  it('creates and edits a commercial group with CSRF, idempotency and ETag headers', async () => {
    let groups = [group]
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse(groups, groups.length)
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-group' }), { status: 200 })
      if (path === '/api/v1/commercial-groups' && init?.method === 'POST') {
        const body = JSON.parse(init.body as string) as { name: string; description: string | null }
        const created = { id: secondGroupId, ...body }
        groups = [...groups, created]
        return new Response(JSON.stringify(created), { status: 201, headers: { ETag: '"group-etag-1"' } })
      }
      if (path === '/api/v1/commercial-groups/' + groupId && (!init || init.method === undefined)) return new Response(JSON.stringify(group), { status: 200, headers: { ETag: '"group-etag-1"' } })
      if (path === '/api/v1/commercial-groups/' + groupId && init?.method === 'PATCH') {
        const body = JSON.parse(init.body as string) as { name: string; description: string | null }
        groups = groups.map(item => item.id === groupId ? { ...item, ...body } : item)
        return new Response(JSON.stringify(groups[0]), { status: 200, headers: { ETag: '"group-etag-2"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    expect(screen.queryByRole('navigation', { name: 'Commercial groups pagination' })).not.toBeInTheDocument()

    await screen.getByRole('button', { name: 'New commercial group' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Wholesale' } })
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'Wholesale accounts' } })
    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(screen.getByText('Wholesale accounts')).toBeInTheDocument())

    const createCall = fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/commercial-groups' && request?.method === 'POST')
    expect(createCall).toBeDefined()
    expect((createCall?.[1] as RequestInit).headers).toEqual(expect.objectContaining({ 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-group', 'Idempotency-Key': expect.any(String) }))
    expect(JSON.parse((createCall?.[1] as RequestInit).body as string)).toEqual({ name: 'Wholesale', description: 'Wholesale accounts' })

    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Edit' }).click()
    await waitFor(() => expect(screen.getByDisplayValue('Retail')).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Retail updated' } })
    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(screen.getByText('Retail updated')).toBeInTheDocument())

    const patchCall = fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'PATCH')
    expect((patchCall?.[1] as RequestInit).headers).toEqual({ 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': 'csrf-group', 'If-Match': '"group-etag-1"' })
  })

  it('blocks all Commercial Groups navigation immediately and protects dirty cancellation', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([group, secondGroup], 26)
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())

    await screen.getByRole('button', { name: 'New commercial group' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'New commercial group' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Commercial Groups' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).toHaveAttribute('title', 'Finish editing the commercial group to continue.')
    expect(screen.getByRole('textbox', { name: 'Search commercial groups' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Previous' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    expect(screen.getAllByRole('button', { name: 'Edit' })[0]).toBeDisabled()
    expect(screen.getAllByRole('button', { name: 'Delete' })[0]).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Save group' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Cancel' })).not.toBeDisabled()

    window.history.pushState({}, '', '/customers')
    window.dispatchEvent(new PopStateEvent('popstate'))
    expect(window.location.pathname).toBe('/commercial-groups')
    await waitFor(() => expect(screen.getByText('Finish editing the commercial group to continue.')).toBeInTheDocument())

    await screen.getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(screen.queryByRole('heading', { name: 'New commercial group' })).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())

    await screen.getByRole('button', { name: 'New commercial group' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Draft group' } })
    await screen.getByRole('button', { name: 'Cancel' }).click()
    const discardDialog = screen.getByRole('dialog', { name: 'Discard unsaved commercial group changes?' })
    expect(screen.getByLabelText('Name')).toHaveValue('Draft group')
    await within(discardDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Name')).toHaveValue('Draft group')
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    await screen.getByRole('button', { name: 'Cancel' }).click()
    await screen.getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.queryByRole('heading', { name: 'New commercial group' })).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
  })

  it('keeps Commercial Groups blocked during edit and pending or failed saves', async () => {
    let resolveDetail: (response: Response) => void = (_response: Response) => { throw new Error('The group detail request was not captured.') }
    let resolvePatch: (response: Response) => void = (_response: Response) => { throw new Error('The pending PATCH was not captured.') }
    let patchAttempts = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse()
      if (path === '/api/v1/commercial-groups/' + groupId && (!init || init.method === undefined)) return new Promise<Response>(resolve => { resolveDetail = resolve })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-group-edit' }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + groupId && init?.method === 'PATCH') {
        patchAttempts += 1
        if (patchAttempts === 1) return new Promise<Response>(resolve => { resolvePatch = resolve })
        return new Response(JSON.stringify({ ...group, name: 'Retail updated' }), { status: 200, headers: { ETag: '"group-edit-etag-2"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Edit' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Edit commercial group' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(screen.getByRole('textbox', { name: 'Search commercial groups' })).toBeDisabled()
    resolveDetail(new Response(JSON.stringify(group), { status: 200, headers: { ETag: '"group-edit-etag"' } }))
    await waitFor(() => expect(screen.getByDisplayValue('Retail')).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    expect(screen.getByRole('textbox', { name: 'Search commercial groups' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Cancel' })).not.toBeDisabled()

    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Retail pending' } })
    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Saving…' })).toBeDisabled())
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled()
    resolvePatch(new Response(JSON.stringify({ code: 'commercial_group_name_conflict', title: 'Conflict' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } }))
    await waitFor(() => expect(screen.getByRole('alert')).toBeInTheDocument())
    expect(screen.getByDisplayValue('Retail pending')).toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    await screen.getByRole('button', { name: 'Customers' }).click()
    const navigationDialog = await screen.findByRole('dialog', { name: 'Discard unsaved commercial group changes?' })
    await within(navigationDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByDisplayValue('Retail pending')).toBeInTheDocument()

    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(patchAttempts).toBe(2))
    await waitFor(() => expect(screen.queryByDisplayValue('Retail pending')).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'PATCH')).toBe(true)
  })

  it('uses the custom delete dialog and preserves the list when deletion is blocked by assigned customers', async () => {
    const confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(false)
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/commercial-groups' || path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([group], 1)
      if (path === '/api/v1/commercial-groups/' + groupId && (!init || init.method === undefined)) return new Response(JSON.stringify(group), { status: 200, headers: { ETag: '"delete-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-delete-group' }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + groupId && init?.method === 'DELETE') return new Response(JSON.stringify({ code: 'commercial_group_in_use', title: 'Conflict' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' }).click()
    const dialog = screen.getByRole('dialog', { name: 'Delete commercial group?' })
    expect(dialog).toBeInTheDocument()
    const dialogButtons = within(dialog).getAllByRole('button')
    dialogButtons[1].focus()
    fireEvent.keyDown(dialogButtons[1], { key: 'Tab' })
    expect(dialogButtons[0]).toHaveFocus()
    fireEvent.keyDown(dialogButtons[0], { key: 'Tab', shiftKey: true })
    expect(dialogButtons[1]).toHaveFocus()
    await screen.getByRole('button', { name: 'Cancel' }).click()
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'DELETE')).toBe(false)
    expect(confirmSpy).not.toHaveBeenCalled()
    await waitFor(() => expect(within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' })).toHaveFocus())

    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' }).click()
    fireEvent.keyDown(screen.getByRole('dialog', { name: 'Delete commercial group?' }), { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Delete commercial group?' })).not.toBeInTheDocument())
    await waitFor(() => expect(within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' })).toHaveFocus())
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'DELETE')).toBe(false)

    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' }).click()
    await screen.getByRole('button', { name: 'Delete group' }).click()
    expect(await screen.findByRole('alert')).toHaveTextContent('cannot be deleted because customers are still assigned')
    expect(screen.getByText('Retail')).toBeInTheDocument()
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'DELETE')).toBe(true)
  })

  it('moves focus to the main landmark when a successful confirmation removes its trigger', async () => {
    let groupDeleted = false
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse(groupDeleted ? [] : [group], groupDeleted ? 0 : 1)
      if (path === '/api/v1/commercial-groups/' + groupId && (!init || init.method === undefined)) return new Response(JSON.stringify(group), { status: 200, headers: { ETag: '"delete-success-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-delete-success' }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + groupId && init?.method === 'DELETE') { groupDeleted = true; return new Response(null, { status: 204 }) }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Delete' }).click()
    await screen.getByRole('button', { name: 'Delete group' }).click()

    await waitFor(() => expect(screen.queryByText('Retail')).not.toBeInTheDocument())
    expect(screen.queryByRole('navigation', { name: 'Commercial groups pagination' })).not.toBeInTheDocument()
    await waitFor(() => expect(document.querySelector('main.app-content')).toHaveFocus())
  })

  it('shows Commercial Group pagination only for multiple pages and clamps after deletion', async () => {
    let groups = Array.from({ length: 26 }, (_, index) => ({ id: `commercial-group-page-${index + 1}`, name: `Group ${index + 1}`, description: null }))
    const deletedGroup = groups[25]
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) {
        const url = new URL(path, 'http://localhost')
        const requestedPage = Number(url.searchParams.get('page') ?? '1')
        const items = requestedPage === 1 ? groups.slice(0, 25) : groups.slice(25)
        return new Response(JSON.stringify({ items, page: requestedPage, pageSize: 25, total: groups.length }), { status: 200 })
      }
      if (path === '/api/v1/commercial-groups/' + deletedGroup.id && (!init || init.method === undefined)) return new Response(JSON.stringify(deletedGroup), { status: 200, headers: { ETag: '"commercial-group-page-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-commercial-group-page' }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + deletedGroup.id && init?.method === 'DELETE') { groups = groups.slice(0, 25); return new Response(null, { status: 204 }) }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Group 1')).toBeInTheDocument())
    const pagination = () => screen.queryByRole('navigation', { name: 'Commercial groups pagination' })
    expect(pagination()).toBeInTheDocument()
    expect(within(pagination()!).getByRole('button', { name: 'Previous' })).toBeDisabled()
    expect(within(pagination()!).getByRole('button', { name: 'Next' })).not.toBeDisabled()

    await within(pagination()!).getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(screen.getByText('Group 26')).toBeInTheDocument())
    expect(within(pagination()!).getByRole('button', { name: 'Previous' })).not.toBeDisabled()
    expect(within(pagination()!).getByRole('button', { name: 'Next' })).toBeDisabled()
    expect(fetchMock.mock.calls.some(([input]) => String(input) === '/api/v1/commercial-groups?page=2&pageSize=25')).toBe(true)

    await within(screen.getByText('Group 26').closest('li')!).getByRole('button', { name: 'Delete' }).click()
    await screen.getByRole('button', { name: 'Delete group' }).click()
    await waitFor(() => expect(screen.queryByText('Group 26')).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByText('Group 25')).toBeInTheDocument())
    expect(pagination()).not.toBeInTheDocument()
    expect(screen.getByText('25 groups')).toBeInTheDocument()
  })

  it('preserves the group draft and idempotency key after a duplicate-name conflict', async () => {
    let createAttempts = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([group], 1)
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-duplicate-group' }), { status: 200 })
      if (path === '/api/v1/commercial-groups' && init?.method === 'POST') {
        createAttempts++
        return createAttempts === 1
          ? new Response(JSON.stringify({ code: 'commercial_group_name_conflict', title: 'Conflict' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } })
          : new Response(JSON.stringify(secondGroup), { status: 201, headers: { ETag: '"group-created-etag"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New commercial group' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Retail' } })
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'Updated description' } })
    await screen.getByRole('button', { name: 'Save group' }).click()

    expect(await screen.findByRole('alert')).toHaveTextContent('already exists')
    expect(screen.getByLabelText('Name')).toHaveValue('Retail')
    expect(screen.getByLabelText('Description')).toHaveValue('Updated description')
    const firstCreate = fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/commercial-groups' && request?.method === 'POST')
    expect(firstCreate).toBeDefined()
    const firstKey = (firstCreate?.[1] as RequestInit).headers as Record<string, string>

    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(createAttempts).toBe(2))
    const createCalls = fetchMock.mock.calls.filter(([input, request]) => String(input) === '/api/v1/commercial-groups' && request?.method === 'POST')
    expect((createCalls[1]?.[1] as RequestInit).headers).toEqual(expect.objectContaining({ 'Idempotency-Key': firstKey['Idempotency-Key'] }))
  })

  it('assigns a group when creating a customer and sends only the opaque group ID', async () => {
    const customerId = '00000000-0000-0000-0000-000000000150'
    const createdCustomer = { id: customerId, legalName: 'Grouped customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: groupId, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group, secondGroup], page: 1, pageSize: 100, total: 2 }), { status: 200 })
      if (path.startsWith('/api/v1/customers/duplicate-check?')) return new Response(JSON.stringify([]), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-customer-group' }), { status: 200 })
      if (path === '/api/v1/customers' && init?.method === 'POST') return new Response(JSON.stringify(createdCustomer), { status: 201, headers: { ETag: '"customer-group-etag"' } })
      if (path === '/api/v1/customers/' + customerId) return new Response(JSON.stringify(createdCustomer), { status: 200, headers: { ETag: '"customer-group-etag"' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/new')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'New customer' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('option', { name: 'Retail' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Legal name'), { target: { value: 'Grouped customer' } })
    fireEvent.change(screen.getByLabelText('Commercial Group'), { target: { value: groupId } })
    await screen.getByRole('button', { name: 'Create customer' }).click()

    await waitFor(() => expect(window.location.pathname).toBe('/customers/' + customerId))
    const postCall = fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/customers' && request?.method === 'POST')
    expect(JSON.parse((postCall?.[1] as RequestInit).body as string)).toMatchObject({ legalName: 'Grouped customer', commercialGroupId: groupId })
  })

  it('loads every catalog page before exposing commercial-group choices', async () => {
    const secondPageGroup = { id: '00000000-0000-0000-0000-000000000103', name: 'Enterprise', description: null }
    const lastPageGroup = { id: '00000000-0000-0000-0000-000000000104', name: 'Wholesale', description: null }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group], page: 1, pageSize: 100, total: 201 }), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=2&pageSize=100') return new Response(JSON.stringify({ items: [secondPageGroup], page: 2, pageSize: 100, total: 201 }), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=3&pageSize=100') return new Response(JSON.stringify({ items: [lastPageGroup], page: 3, pageSize: 100, total: 201 }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/new')
    render(<App />)

    await waitFor(() => expect(screen.getByRole('option', { name: 'Wholesale' })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input]) => String(input) === '/api/v1/commercial-groups?page=2&pageSize=100')).toBe(true)
    expect(fetchMock.mock.calls.some(([input]) => String(input) === '/api/v1/commercial-groups?page=3&pageSize=100')).toBe(true)
  })

  it('does not expose a partial commercial-group catalog when an intermediate page fails', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group], page: 1, pageSize: 100, total: 201 }), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=2&pageSize=100') return new Response(JSON.stringify({ code: 'server_error', title: 'Unavailable' }), { status: 503, headers: { 'Content-Type': 'application/problem+json' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/new')
    render(<App />)

    expect(await screen.findByRole('alert')).toHaveTextContent('The service is temporarily unavailable. Please try again.')
    expect(screen.queryByRole('option', { name: 'Retail' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument()
  })

  it('combines the commercial-group customer filter with existing search and resets pagination', async () => {
    const customerUrls: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group, secondGroup], page: 1, pageSize: 100, total: 2 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) { customerUrls.push(path); return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 }) }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers')
    render(<App />)
    await waitFor(() => expect(screen.getByLabelText('Filter by commercial group')).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Search customers'), { target: { value: 'Acme' } })
    fireEvent.change(screen.getByLabelText('Filter by commercial group'), { target: { value: '__without_group__' } })
    await waitFor(() => expect(customerUrls.some(url => url.includes('q=Acme') && url.includes('withoutGroup=true') && !url.includes('page=2'))).toBe(true))
    expect(window.location.search).toContain('withoutGroup=true')
  })

  it('shows Customer pagination only for multiple pages and hides it after a narrowing search', async () => {
    const customers = Array.from({ length: 26 }, (_, index) => ({
      id: `customer-page-${index + 1}`,
      legalName: `Customer ${index + 1}`,
      tradeName: null,
      taxIdentifier: null,
      taxCountryCode: 'ES',
      commercialGroupId: null,
      email: null,
      phone: null,
      website: null,
      notes: null,
      isActive: true,
      updatedAtUtc: '2026-01-01T00:00:00Z'
    }))
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers?')) {
        const url = new URL(path, 'http://localhost')
        const requestedPage = Number(url.searchParams.get('page') ?? '1')
        if (url.searchParams.get('q') === 'Narrow') return new Response(JSON.stringify({ items: [customers[0]], page: 1, pageSize: 25, total: 1 }), { status: 200 })
        if (url.searchParams.get('q') === 'Empty') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
        const items = requestedPage === 1 ? customers.slice(0, 25) : customers.slice(25)
        return new Response(JSON.stringify({ items, page: requestedPage, pageSize: 25, total: customers.length }), { status: 200 })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers')
    render(<App />)
    await waitFor(() => expect(screen.getAllByText('Customer 1').length).toBeGreaterThan(0))
    const pagination = () => screen.queryByRole('navigation', { name: 'Customer pagination' })
    expect(pagination()).toBeInTheDocument()
    expect(within(pagination()!).getByRole('button', { name: 'Previous' })).toBeDisabled()
    expect(within(pagination()!).getByRole('button', { name: 'Next' })).not.toBeDisabled()

    await within(pagination()!).getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(screen.getAllByText('Customer 26').length).toBeGreaterThan(0))
    expect(within(pagination()!).getByRole('button', { name: 'Previous' })).not.toBeDisabled()
    expect(within(pagination()!).getByRole('button', { name: 'Next' })).toBeDisabled()
    expect(fetchMock.mock.calls.some(([input]) => String(input).includes('/api/v1/customers?page=2'))).toBe(true)

    fireEvent.change(screen.getByLabelText('Search customers'), { target: { value: 'Narrow' } })
    await waitFor(() => expect(screen.getByText('1 customer')).toBeInTheDocument())
    expect(pagination()).not.toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Search customers'), { target: { value: 'Empty' } })
    await waitFor(() => expect(screen.getByText('No customers found.')).toBeInTheDocument())
    expect(pagination()).not.toBeInTheDocument()
  })

  it('changes and clears a customer assignment in General while preserving ETag headers', async () => {
    const customerId = '00000000-0000-0000-0000-000000000151'
    let currentCustomer = { id: customerId, legalName: 'Editable grouped customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: groupId as string | null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let currentEtag = '"customer-group-edit-1"'
    const patchBodies: Array<Record<string, unknown>> = []
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group, secondGroup], page: 1, pageSize: 100, total: 2 }), { status: 200 })
      if (path === '/api/v1/customers/' + customerId && (!init || init.method === undefined)) return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: currentEtag } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-customer-edit-group' }), { status: 200 })
      if (path === '/api/v1/customers/' + customerId && init?.method === 'PATCH') {
        const body = JSON.parse(init.body as string) as Record<string, unknown>
        patchBodies.push(body)
        currentCustomer = { ...currentCustomer, commercialGroupId: body.commercialGroupId as string | null }
        currentEtag = patchBodies.length === 1 ? '"customer-group-edit-2"' : '"customer-group-edit-3"'
        return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: currentEtag } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + customerId)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Commercial Group')).toHaveValue(groupId))
    fireEvent.change(screen.getByLabelText('Commercial Group'), { target: { value: secondGroupId } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchBodies[0]?.commercialGroupId).toBe(secondGroupId))
    expect((fetchMock.mock.calls.find(([input, request]) => String(input) === '/api/v1/customers/' + customerId && request?.method === 'PATCH')?.[1] as RequestInit).headers).toEqual({ 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': 'csrf-customer-edit-group', 'If-Match': '"customer-group-edit-1"' })

    await within(document.querySelector('.customer-detail-actions')!).getByRole('button', { name: 'Edit customer' }).click()
    await waitFor(() => expect(screen.getByLabelText('Commercial Group')).toHaveValue(secondGroupId))
    fireEvent.change(screen.getByLabelText('Commercial Group'), { target: { value: '' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchBodies[1]?.commercialGroupId).toBeNull())
    expect((fetchMock.mock.calls.filter(([input, request]) => String(input) === '/api/v1/customers/' + customerId && request?.method === 'PATCH')[1]?.[1] as RequestInit).headers).toEqual(expect.objectContaining({ 'If-Match': '"customer-group-edit-2"' }))
  })

  it('keeps the current detail and save target when an earlier customer load finishes late', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000171'
    const secondCustomerId = '00000000-0000-0000-0000-000000000172'
    const firstCustomer = { id: firstCustomerId, legalName: 'First delayed customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Second current customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let resolveFirstCustomer!: (response: Response) => void
    let resolveSecondCustomer!: (response: Response) => void
    const firstCustomerResponse = new Promise<Response>(resolve => { resolveFirstCustomer = resolve })
    const secondCustomerResponse = new Promise<Response>(resolve => { resolveSecondCustomer = resolve })
    const customerRequests: string[] = []
    const patchRequests: Array<{ path: string; etag: string | undefined }> = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group, secondGroup], page: 1, pageSize: 100, total: 2 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) { customerRequests.push(path); return firstCustomerResponse }
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) { customerRequests.push(path); return secondCustomerResponse }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-delayed-customer' }), { status: 200 })
      if ((path === '/api/v1/customers/' + firstCustomerId || path === '/api/v1/customers/' + secondCustomerId) && init?.method === 'PATCH') {
        patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'] })
        const customer = path.endsWith(secondCustomerId) ? secondCustomer : firstCustomer
        return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-after-save"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await waitFor(() => expect(customerRequests).toEqual(['/api/v1/customers/' + firstCustomerId]))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(customerRequests).toEqual([
      '/api/v1/customers/' + firstCustomerId,
      '/api/v1/customers/' + secondCustomerId,
    ]))

    await act(async () => {
      resolveSecondCustomer(new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-second-etag"' } }))
      await Promise.resolve()
      await Promise.resolve()
    })
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Legal name')).toHaveValue('Second current customer'))

    await act(async () => {
      resolveFirstCustomer(new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-first-etag"' } }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect.soft(window.location.pathname).toBe('/customers/' + secondCustomerId)
    expect.soft(screen.getByLabelText('Legal name')).toHaveValue('Second current customer')
    expect.soft(screen.queryByText('Second current customer')).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Edited from the current route' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchRequests).toHaveLength(1))
    expect.soft(patchRequests).toEqual([{ path: '/api/v1/customers/' + secondCustomerId, etag: '"customer-second-etag"' }])
  })

  it('reuses a cached customer detail when returning from another customer', async () => {
    const firstCustomer = navigationCustomer('00000000-0000-0000-0000-000000000191', 'Cached customer A')
    const secondCustomer = navigationCustomer('00000000-0000-0000-0000-000000000192', 'Cached customer B')
    const { fetchMock } = mockNavigationApi([firstCustomer, secondCustomer])
    const firstRoute = `/customers/${firstCustomer.id}`
    const firstApiPath = `/api/v1/customers/${firstCustomer.id}`
    const countDetailLoads = () => fetchMock.mock.calls.filter(([input, init]) => String(input) === firstApiPath && (!init || init.method === undefined)).length

    window.history.replaceState({}, '', firstRoute)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    await waitFor(() => expect(countDetailLoads()).toBe(1))

    window.history.pushState({}, '', `/customers/${secondCustomer.id}`)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(screen.getAllByText('Cached customer B').length).toBeGreaterThan(0))

    window.history.pushState({}, '', firstRoute)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(screen.getAllByText('Cached customer A').length).toBeGreaterThan(0))
    expect(countDetailLoads()).toBe(1)
  })

  it('reuses the cached customer list immediately when returning to Customers', async () => {
    const customer = navigationCustomer('00000000-0000-0000-0000-000000000193', 'Cached customer list')
    const { fetchMock } = mockNavigationApi([customer])
    const listLoads = () => fetchMock.mock.calls.filter(([input]) => String(input).startsWith('/api/v1/customers?')).length

    window.history.replaceState({}, '', '/customers')
    render(<App />)
    await waitFor(() => expect(screen.getAllByText('Cached customer list').length).toBeGreaterThan(0))
    expect(listLoads()).toBe(1)

    window.history.pushState({}, '', '/commercial-groups')
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Commercial Groups' })).toBeInTheDocument())

    window.history.pushState({}, '', '/customers')
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    expect(screen.getAllByText('Cached customer list').length).toBeGreaterThan(0)
    expect(screen.queryByText('Loading customers…')).not.toBeInTheDocument()
    expect(listLoads()).toBe(1)
  })

  it('caches Commercial Group details and invalidates them after an edit', async () => {
    let currentGroup = group
    let detailLoads = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) {
        const url = new URL(path, 'http://localhost')
        const pageSize = Number(url.searchParams.get('pageSize') ?? '25')
        return pageSize === 100
          ? new Response(JSON.stringify({ items: [currentGroup], page: 1, pageSize: 100, total: 1 }), { status: 200 })
          : new Response(JSON.stringify({ items: [currentGroup], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + groupId && (!init || init.method === undefined)) {
        detailLoads += 1
        return new Response(JSON.stringify(currentGroup), { status: 200, headers: { ETag: `"group-cache-${detailLoads}"` } })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-group-cache' }), { status: 200 })
      if (path === '/api/v1/commercial-groups/' + groupId && init?.method === 'PATCH') {
        const body = JSON.parse(init.body as string) as { name: string; description: string | null }
        currentGroup = { ...currentGroup, ...body }
        return new Response(JSON.stringify(currentGroup), { status: 200, headers: { ETag: '"group-cache-updated"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Edit' }).click()
    await waitFor(() => expect(screen.getByDisplayValue('Retail')).toBeInTheDocument())
    expect(detailLoads).toBe(1)
    await screen.getByRole('button', { name: 'Cancel' }).click()

    window.history.pushState({}, '', '/customers')
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument())
    window.history.pushState({}, '', '/commercial-groups')
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(screen.getByText('Retail')).toBeInTheDocument())
    await within(screen.getByText('Retail').closest('li')!).getByRole('button', { name: 'Edit' }).click()
    await waitFor(() => expect(screen.getByDisplayValue('Retail')).toBeInTheDocument())
    expect(detailLoads).toBe(1)

    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Retail updated' } })
    await screen.getByRole('button', { name: 'Save group' }).click()
    await waitFor(() => expect(screen.getByText('Retail updated')).toBeInTheDocument())
    await within(screen.getByText('Retail updated').closest('li')!).getByRole('button', { name: 'Edit' }).click()
    await waitFor(() => expect(screen.getByDisplayValue('Retail updated')).toBeInTheDocument())
    expect(detailLoads).toBe(2)
    expect(fetchMock.mock.calls.some(([input, request]) => String(input) === '/api/v1/commercial-groups/' + groupId && request?.method === 'PATCH')).toBe(true)
  })

  it('protects a dirty General form during lateral navigation and preserves the draft when cancelled', async () => {
    const customerId = '00000000-0000-0000-0000-000000000179'
    const customer = { id: customerId, legalName: 'Dirty general customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'Original notes', isActive: true, addresses: [] }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + customerId) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"dirty-general-etag"' } })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + customerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Unsaved notes' } })
    const beforeUnloadEvent = new Event('beforeunload', { cancelable: true })
    expect(window.dispatchEvent(beforeUnloadEvent)).toBe(false)

    await screen.getByRole('button', { name: 'Customers' }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect(window.location.pathname).toBe('/customers/' + customerId)
    expect(screen.getByLabelText('Notes')).toHaveValue('Unsaved notes')

    await within(dialog).getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument())
    expect(window.location.pathname).toBe('/customers/' + customerId)
    expect(screen.getByLabelText('Notes')).toHaveValue('Unsaved notes')

    await screen.getByRole('button', { name: 'Customers' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
  })

  it('protects direct customer and browser-history navigation from a dirty General form', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000180'
    const secondCustomerId = '00000000-0000-0000-0000-000000000181'
    const firstCustomer = { id: firstCustomerId, legalName: 'Dirty customer A', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'A notes', isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer B', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'B notes', isActive: true, addresses: [] }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"dirty-a-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"dirty-b-etag"' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('A notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'A draft' } })

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    const historyDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
    expect(screen.getByLabelText('Notes')).toHaveValue('A draft')
    await within(historyDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(window.location.pathname).toBe('/customers/' + firstCustomerId)

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('B notes'))
    expect(window.location.pathname).toBe('/customers/' + secondCustomerId)
  })

  it('clears General dirty state after a successful save and when a field is reverted', async () => {
    const customerId = '00000000-0000-0000-0000-000000000182'
    let currentCustomer = { id: customerId, legalName: 'Saveable customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'Original', isActive: true, addresses: [] }
    let patchCount = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + customerId && (!init || init.method === undefined)) return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: `"save-etag-${patchCount + 1}"` } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-general' }), { status: 200 })
      if (path === '/api/v1/customers/' + customerId && init?.method === 'PATCH') {
        patchCount++
        currentCustomer = { ...currentCustomer, notes: JSON.parse(init.body as string).notes as string }
        return new Response(JSON.stringify(currentCustomer), { status: 200, headers: { ETag: `"save-etag-${patchCount + 1}"` } })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + customerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Persisted' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchCount).toBe(1))
    await screen.getByRole('button', { name: 'Customers' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()

    window.history.pushState({}, '', '/customers/' + customerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Persisted'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Temporary' } })
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Persisted' } })
    await screen.getByRole('button', { name: 'Customers' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    expect(fetchMock.mock.calls.filter(([input, request]) => String(input) === '/api/v1/customers/' + customerId && request?.method === 'PATCH')).toHaveLength(1)
  })

  it('ignores a failed earlier customer load after navigating to a different detail', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000173'
    const secondCustomerId = '00000000-0000-0000-0000-000000000174'
    const secondCustomer = { id: secondCustomerId, legalName: 'Current customer after late error', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let resolveFirstCustomer!: (response: Response) => void
    const firstCustomerResponse = new Promise<Response>(resolve => { resolveFirstCustomer = resolve })

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return firstCustomerResponse
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-second-etag"' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Loading customer'))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Legal name')).toHaveValue('Current customer after late error'))

    await act(async () => {
      resolveFirstCustomer(new Response(JSON.stringify({ title: 'Late customer error' }), { status: 503, headers: { 'Content-Type': 'application/problem+json' } }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(window.location.pathname).toBe('/customers/' + secondCustomerId)
    expect(screen.getByLabelText('Legal name')).toHaveValue('Current customer after late error')
    expect(screen.queryByText('Late customer error')).not.toBeInTheDocument()
  })

  it('keeps the newest A detail and ETag through a fast A-to-B-to-A navigation', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000175'
    const secondCustomerId = '00000000-0000-0000-0000-000000000176'
    const staleFirstCustomer = { id: firstCustomerId, legalName: 'Stale A', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const currentFirstCustomer = { ...staleFirstCustomer, legalName: 'Current A' }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer B', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let resolveStaleFirst!: (response: Response) => void
    let resolveCurrentFirst!: (response: Response) => void
    const staleFirstResponse = new Promise<Response>(resolve => { resolveStaleFirst = resolve })
    const currentFirstResponse = new Promise<Response>(resolve => { resolveCurrentFirst = resolve })
    let firstCustomerLoads = 0
    const patchRequests: Array<{ path: string; etag: string | undefined }> = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return ++firstCustomerLoads === 1 ? staleFirstResponse : currentFirstResponse
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-b-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-a-to-b-to-a' }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && init?.method === 'PATCH') {
        patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'] })
        return new Response(JSON.stringify(currentFirstCustomer), { status: 200, headers: { ETag: '"customer-a-after-save"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await waitFor(() => expect(firstCustomerLoads).toBe(1))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Legal name')).toHaveValue('Customer B'))

    window.history.pushState({}, '', '/customers/' + firstCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    await waitFor(() => expect(firstCustomerLoads).toBe(2))
    await act(async () => {
      resolveCurrentFirst(new Response(JSON.stringify(currentFirstCustomer), { status: 200, headers: { ETag: '"customer-current-a-etag"' } }))
      await Promise.resolve()
      await Promise.resolve()
    })
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Legal name')).toHaveValue('Current A'))

    await act(async () => {
      resolveStaleFirst(new Response(JSON.stringify(staleFirstCustomer), { status: 200, headers: { ETag: '"customer-stale-a-etag"' } }))
      await Promise.resolve()
      await Promise.resolve()
    })
    expect(screen.getByLabelText('Legal name')).toHaveValue('Current A')

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Saved against current A' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchRequests).toEqual([{ path: '/api/v1/customers/' + firstCustomerId, etag: '"customer-current-a-etag"' }]))
  })

  it('does not write a detail after navigation changes while its CSRF request is pending', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000177'
    const secondCustomerId = '00000000-0000-0000-0000-000000000178'
    const firstCustomer = { id: firstCustomerId, legalName: 'Customer before navigation', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer after navigation', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    let resolveCsrf!: (response: Response) => void
    const csrfResponse = new Promise<Response>(resolve => { resolveCsrf = resolve })
    const patchPaths: string[] = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-before-navigation-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-after-navigation-etag"' } })
      if (path === '/api/v1/auth/csrf') return csrfResponse
      if (init?.method === 'PATCH') { patchPaths.push(path); return new Response(null, { status: 204 }) }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Legal name')).toHaveValue('Customer before navigation'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Do not save after navigation' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    const navigationDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
    expect(screen.getByLabelText('Notes')).toHaveValue('Do not save after navigation')
    await within(navigationDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
    expect(screen.getByLabelText('Notes')).toHaveValue('Do not save after navigation')
    await act(async () => {
      resolveCsrf(new Response(JSON.stringify({ token: 'csrf-after-navigation' }), { status: 200 }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
    expect(patchPaths).toEqual(['/api/v1/customers/' + firstCustomerId])
  })

  it('reinitializes the customer form when browser navigation changes the detail record', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000161'
    const secondCustomerId = '00000000-0000-0000-0000-000000000162'
    const firstCustomer = { id: firstCustomerId, legalName: 'First customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: groupId, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Second customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: secondGroupId, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [group, secondGroup], page: 1, pageSize: 100, total: 2 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-first-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-second-etag"' } })
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Commercial Group')).toHaveValue(groupId))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))

    await openCustomerEditor()
    await waitFor(() => expect(screen.getByText('Second customer')).toBeInTheDocument())
    expect(screen.getByLabelText('Commercial Group')).toHaveValue(secondGroupId)
  })

  it('keeps navigation protected while a General save is waiting for CSRF', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000183'
    const secondCustomerId = '00000000-0000-0000-0000-000000000184'
    const firstCustomer = { id: firstCustomerId, legalName: 'Customer A', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'A original notes', isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer B', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'B notes', isActive: true, addresses: [] }
    let resolveCsrf!: (response: Response) => void
    const csrfResponse = new Promise<Response>(resolve => { resolveCsrf = resolve })
    let csrfRequests = 0
    const patchRequests: Array<{ path: string; etag: string | undefined }> = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-a-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-b-etag"' } })
      if (path === '/api/v1/auth/csrf') { csrfRequests += 1; return csrfResponse }
      if (init?.method === 'PATCH') {
        patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'] })
        return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-a-saved-etag"' } })
      }
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('A original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'A draft while CSRF is pending' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(csrfRequests).toBe(1))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))

    const dialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect.soft(dialog).toBeInTheDocument()
    if (dialog) {
      expect.soft(window.location.pathname).toBe('/customers/' + firstCustomerId)
      expect.soft(screen.getByLabelText('Notes')).toHaveValue('A draft while CSRF is pending')
      await within(dialog).getByRole('button', { name: 'Cancel' }).click()
      expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
      expect(screen.getByLabelText('Notes')).toHaveValue('A draft while CSRF is pending')
    } else {
      await waitFor(() => expect(window.location.pathname).toBe('/customers/' + secondCustomerId))
      await waitFor(() => expect(screen.getByText('B notes')).toBeInTheDocument())
    }

    await act(async () => {
      resolveCsrf(new Response(JSON.stringify({ token: 'csrf-pending-save' }), { status: 200 }))
      await Promise.resolve()
      await Promise.resolve()
    })
    await waitFor(() => expect(patchRequests.every(request => request.path !== '/api/v1/customers/' + secondCustomerId)).toBe(true))
    expect(patchRequests.every(request => request.path === '/api/v1/customers/' + firstCustomerId)).toBe(true)
  })

  it('keeps a General draft protected while its PATCH is pending and avoids a cross-customer write', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000185'
    const secondCustomerId = '00000000-0000-0000-0000-000000000186'
    const firstCustomer = { id: firstCustomerId, legalName: 'Customer A', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'A original notes', isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer B', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'B notes', isActive: true, addresses: [] }
    let resolvePatch!: (response: Response) => void
    const patchResponse = new Promise<Response>(resolve => { resolvePatch = resolve })
    const patchRequests: Array<{ path: string; etag: string | undefined; body: string }> = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-a-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-b-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-pending-patch' }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && init?.method === 'PATCH') {
        patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'], body: String(init.body) })
        return patchResponse
      }
      if (init?.method === 'PATCH') throw new Error('Unexpected cross-customer PATCH: ' + path)
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('A original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'A draft while PATCH is pending' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchRequests).toHaveLength(1))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))

    const dialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect.soft(dialog).toBeInTheDocument()
    if (dialog) {
      expect.soft(window.location.pathname).toBe('/customers/' + firstCustomerId)
      expect.soft(screen.getByLabelText('Notes')).toHaveValue('A draft while PATCH is pending')
      await within(dialog).getByRole('button', { name: 'Cancel' }).click()
      expect(window.location.pathname).toBe('/customers/' + firstCustomerId)
      expect(screen.getByLabelText('Notes')).toHaveValue('A draft while PATCH is pending')

      window.history.pushState({}, '', '/customers/' + secondCustomerId)
      await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
      await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    }

    await waitFor(() => expect(window.location.pathname).toBe('/customers/' + secondCustomerId))
    await waitFor(() => expect(screen.getByText('B notes')).toBeInTheDocument())
    await act(async () => {
      resolvePatch(new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-a-saved-etag"' } }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(patchRequests).toEqual([{ path: '/api/v1/customers/' + firstCustomerId, etag: '"customer-a-etag"', body: expect.stringContaining('A draft while PATCH is pending') }])
    expect(window.location.pathname).toBe('/customers/' + secondCustomerId)
    expect(screen.getAllByText('Customer B').length).toBeGreaterThan(0)
    expect(screen.getByText('B notes')).toBeInTheDocument()
  })

  it('ignores a failed PATCH from the previous customer after navigation', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000187'
    const secondCustomerId = '00000000-0000-0000-0000-000000000188'
    const firstCustomer = { id: firstCustomerId, legalName: 'Customer A', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'A original notes', isActive: true, addresses: [] }
    const secondCustomer = { id: secondCustomerId, legalName: 'Customer B', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: 'B notes', isActive: true, addresses: [] }
    let resolvePatch!: (response: Response) => void
    const patchResponse = new Promise<Response>(resolve => { resolvePatch = resolve })
    const patchRequests: Array<{ path: string; etag: string | undefined; body: string }> = []

    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === '/api/v1/commercial-groups?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0 }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"customer-a-etag"' } })
      if (path === '/api/v1/customers/' + secondCustomerId && (!init || init.method === undefined)) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"customer-b-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-failed-patch' }), { status: 200 })
      if (path === '/api/v1/customers/' + firstCustomerId && init?.method === 'PATCH') {
        patchRequests.push({ path, etag: (init.headers as Record<string, string>)['If-Match'], body: String(init.body) })
        return patchResponse
      }
      if (init?.method === 'PATCH') throw new Error('Unexpected cross-customer PATCH: ' + path)
      throw new Error('Unexpected request: ' + path)
    })

    window.history.replaceState({}, '', '/customers/' + firstCustomerId)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('A original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'A draft that fails to save' } })
    await screen.getByRole('button', { name: 'Save customer' }).click()
    await waitFor(() => expect(patchRequests).toHaveLength(1))

    window.history.pushState({}, '', '/customers/' + secondCustomerId)
    await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
    const dialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    if (dialog) await within(dialog).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers/' + secondCustomerId))
    await waitFor(() => expect(screen.getByText('B notes')).toBeInTheDocument())

    await act(async () => {
      resolvePatch(new Response(JSON.stringify({ title: 'Customer update failed', detail: 'A-specific save failure' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(patchRequests).toEqual([{ path: '/api/v1/customers/' + firstCustomerId, etag: '"customer-a-etag"', body: expect.stringContaining('A draft that fails to save') }])
    expect(window.location.pathname).toBe('/customers/' + secondCustomerId)
    expect(screen.getAllByText('Customer B').length).toBeGreaterThan(0)
    expect(screen.getByText('B notes')).toBeInTheDocument()
    expect(screen.queryByText('A-specific save failure')).not.toBeInTheDocument()
  })

  it('TEST-09 - Cancel tab navigation preserves General draft', async () => {
    const customerId = '00000000-0000-0000-0000-000000000189'
    const customer = navigationCustomer(customerId, 'Customer A', 'Original notes')
    const { patchRequests } = mockNavigationApi([customer])

    window.history.replaceState({}, '', `/customers/${customerId}?tab=general`)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Draft note must survive' } })

    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(dialog).getByRole('button', { name: 'Cancel' }).click()

    expect(window.location.pathname + window.location.search).toBe(`/customers/${customerId}?tab=general`)
    const generalTab = screen.getByRole('tab', { name: 'General' })
    expect.soft(generalTab).toHaveAttribute('aria-selected', 'true')
    const notes = screen.queryByLabelText('Notes')
    expect.soft(notes).toBeInTheDocument()
    if (notes) expect.soft(notes).toHaveValue('Draft note must survive')
    expect(screen.getByText('Customer A')).toBeInTheDocument()
    expect(patchRequests).toHaveLength(0)
  })

  it('TEST-10 - Confirm tab navigation discards General draft', async () => {
    const customerId = '00000000-0000-0000-0000-000000000190'
    const customer = navigationCustomer(customerId, 'Customer A', 'Original notes')
    const { patchRequests } = mockNavigationApi([customer])

    window.history.replaceState({}, '', `/customers/${customerId}?tab=general`)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Draft to discard' } })

    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(dialog).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(window.location.search).toBe('?tab=addresses'))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())

    await screen.getByRole('tab', { name: 'General' }).click()
    await waitFor(() => expect(window.location.search).toBe('?tab=general'))
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByText('General information')).toBeInTheDocument())
    expect(screen.getByLabelText('Notes')).toHaveValue('Original notes')
    expect(patchRequests).toHaveLength(0)
  })

  it('TEST-11 - Dirty tracking reactivates after discard', async () => {
    const customerId = '00000000-0000-0000-0000-000000000191'
    const customer = navigationCustomer(customerId, 'Customer A', 'Original notes')
    const { patchRequests } = mockNavigationApi([customer])

    window.history.replaceState({}, '', `/customers/${customerId}?tab=general`)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'First unsaved draft' } })

    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const firstDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(firstDialog).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    await screen.getByRole('tab', { name: 'General' }).click()
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Second unsaved draft' } })
    expect(screen.getByLabelText('Notes')).toHaveValue('Second unsaved draft')
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const secondDialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect.soft(secondDialog).toBeInTheDocument()
    if (secondDialog) {
      await within(secondDialog).getByRole('button', { name: 'Cancel' }).click()
      expect(window.location.search).toBe('?tab=general')
      expect(screen.getByLabelText('Notes')).toHaveValue('Second unsaved draft')
    }
    expect(patchRequests).toHaveLength(0)
  })

  it('TEST-12 - Dirty tracking survives repeated navigation cycles', async () => {
    const customerId = '00000000-0000-0000-0000-000000000192'
    const customer = navigationCustomer(customerId, 'Customer A', 'Original notes')
    const { patchRequests } = mockNavigationApi([customer])

    window.history.replaceState({}, '', `/customers/${customerId}?tab=general`)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'First cycle draft' } })
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const firstDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(firstDialog).getByRole('button', { name: 'Cancel' }).click()
    expect.soft(window.location.search).toBe('?tab=general')
    const firstNotes = screen.queryByLabelText('Notes')
    expect.soft(firstNotes).toBeInTheDocument()
    if (!firstNotes) return
    expect.soft(firstNotes).toHaveValue('First cycle draft')

    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const discardDialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect.soft(discardDialog).toBeInTheDocument()
    if (!discardDialog) return
    await within(discardDialog).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    await screen.getByRole('tab', { name: 'General' }).click()
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Second cycle draft' } })
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const secondDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(secondDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(window.location.search).toBe('?tab=general')
    expect(screen.getByLabelText('Notes')).toHaveValue('Second cycle draft')

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Original notes' } })
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument())
    await screen.getByRole('tab', { name: 'General' }).click()
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))

    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Third cycle draft' } })
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const thirdDialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect.soft(thirdDialog).toBeInTheDocument()
    if (thirdDialog) {
      await within(thirdDialog).getByRole('button', { name: 'Cancel' }).click()
      expect(window.location.search).toBe('?tab=general')
      expect(screen.getByLabelText('Notes')).toHaveValue('Third cycle draft')
    }
    expect(patchRequests).toHaveLength(0)
  })

  it('TEST-13 - Unsaved changes guard covers all navigation paths', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000193'
    const secondCustomerId = '00000000-0000-0000-0000-000000000194'
    const firstCustomer = navigationCustomer(firstCustomerId, 'Customer A', 'Original notes')
    const secondCustomer = navigationCustomer(secondCustomerId, 'Customer B', 'B notes')
    const { patchRequests } = mockNavigationApi([firstCustomer, secondCustomer], [firstCustomer, secondCustomer])
    const originalPath = `/customers/${firstCustomerId}?tab=general`
    const cases = [
      {
        name: 'Addresses tab',
        begin: async () => { await screen.getByRole('tab', { name: /Addresses/ }).click() },
        target: async () => { await waitFor(() => expect(screen.getByRole('heading', { name: 'Addresses' })).toBeInTheDocument()) },
      },
      {
        name: 'Commercial Groups',
        begin: async () => { await screen.getByRole('button', { name: 'Commercial Groups' }).click() },
        target: async () => { await waitFor(() => expect(screen.getByRole('heading', { name: 'Commercial Groups' })).toBeInTheDocument()) },
      },
      {
        name: 'Customer list',
        begin: async () => { await screen.getByRole('button', { name: 'Customers' }).click() },
        target: async () => { await waitFor(() => expect(screen.getByRole('heading', { name: 'Customers' })).toBeInTheDocument()) },
      },
      {
        name: 'another customer through browser history',
        begin: async () => {
          window.history.pushState({}, '', `/customers/${secondCustomerId}`)
          await act(async () => window.dispatchEvent(new PopStateEvent('popstate')))
        },
        target: async () => { await waitFor(() => expect(screen.getAllByText('Customer B').length).toBeGreaterThan(0)) },
      },
    ]

    for (const navigationCase of cases) {
      cleanup()
      window.history.replaceState({}, '', originalPath)
      render(<App />)
      await openCustomerEditor()
      await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
      const draft = `Draft for ${navigationCase.name}`
      fireEvent.change(screen.getByLabelText('Notes'), { target: { value: draft } })

      await navigationCase.begin()
      const dialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
      expect.soft(dialog, `${navigationCase.name} should show the discard dialog`).toBeInTheDocument()
      if (!dialog) continue
      await within(dialog).getByRole('button', { name: 'Cancel' }).click()
      expect.soft(window.location.pathname + window.location.search).toBe(originalPath)
      const notes = screen.queryByLabelText('Notes')
      expect.soft(notes).toBeInTheDocument()
      if (notes) expect.soft(notes).toHaveValue(draft)

      await navigationCase.begin()
      const confirmDialog = screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })
      expect.soft(confirmDialog, `${navigationCase.name} should allow explicit discard`).toBeInTheDocument()
      if (confirmDialog) {
        await within(confirmDialog).getByRole('button', { name: 'Discard changes' }).click()
        await navigationCase.target()
      }
    }

    expect(patchRequests).toHaveLength(0)
  })

  it('TEST-14 - Tab and focus remain consistent after cancellation', async () => {
    const customerId = '00000000-0000-0000-0000-000000000195'
    const customer = navigationCustomer(customerId, 'Customer A', 'Original notes')
    const { patchRequests } = mockNavigationApi([customer])

    window.history.replaceState({}, '', `/customers/${customerId}?tab=general`)
    render(<App />)
    await openCustomerEditor()
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('Original notes'))
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Draft focus note' } })
    await screen.getByRole('tab', { name: /Addresses/ }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(dialog).getByRole('button', { name: 'Cancel' }).click()

    const generalTab = screen.getByRole('tab', { name: 'General' })
    const addressesTab = screen.getByRole('tab', { name: /Addresses/ })
    expect.soft(generalTab).toHaveAttribute('aria-selected', 'true')
    expect.soft(addressesTab).toHaveAttribute('aria-selected', 'false')
    expect.soft(screen.queryByText('General information')).toBeInTheDocument()
    const notes = screen.queryByLabelText('Notes')
    expect.soft(notes).toBeInTheDocument()
    if (notes) expect.soft(notes).toHaveValue('Draft focus note')
    expect.soft(document.activeElement).not.toBe(addressesTab)
    expect(patchRequests).toHaveLength(0)
  })

  it('MVP-006 - loads, creates and edits shared contacts without leaving the customer route', async () => {
    const customerId = '00000000-0000-0000-0000-000000000201'
    const contactId = '00000000-0000-0000-0000-000000000202'
    const customer = navigationCustomer(customerId, 'Contact customer')
    const contact = { id: contactId, customerId, name: 'Alex Garcia', role: 'Manager', email: 'alex@example.com', phone: '+34 600 111 222', createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    const contactRequests: Array<{ path: string; method?: string; body?: string }> = []
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-contact-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts`) && (!init || init.method === undefined)) {
        if (path.includes(`/${contactId}`)) return new Response(JSON.stringify(contact), { status: 200, headers: { ETag: '"contact-etag"' } })
        return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-contact' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts` && init?.method === 'POST') {
        contactRequests.push({ path, method: init.method, body: String(init.body) })
        return new Response(JSON.stringify({ ...contact, name: 'Created Contact' }), { status: 201, headers: { ETag: '"new-contact-etag"' } })
      }
      if (path === `/api/v1/customers/${customerId}/contacts/${contactId}` && init?.method === 'PATCH') {
        contactRequests.push({ path, method: init.method, body: String(init.body) })
        return new Response(JSON.stringify({ ...contact, role: 'Director' }), { status: 200, headers: { ETag: '"updated-contact-etag"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Contacts' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByText('Alex Garcia')).toBeInTheDocument())
    expect(screen.getByRole('link', { name: 'alex@example.com' })).toHaveAttribute('href', 'mailto:alex@example.com')
    const readonlyGrid = screen.getByText('Alex Garcia').closest('li')?.querySelector('.form-grid')
    expect(readonlyGrid).toHaveClass('form-grid')
    expect(readonlyGrid?.children).toHaveLength(4)
    expect(readonlyGrid?.children[0]).toHaveTextContent('Alex Garcia')
    expect(readonlyGrid?.children[1]).toHaveTextContent('Manager')
    expect(readonlyGrid?.children[2]).toHaveTextContent('alex@example.com')
    expect(readonlyGrid?.children[3]).toHaveTextContent('+34 600 111 222')
    expect(screen.queryByText('Name:')).not.toBeInTheDocument()
    expect(screen.queryByText('Role / Job title:')).not.toBeInTheDocument()
    expect(screen.queryByText('Email:')).not.toBeInTheDocument()
    expect(screen.queryByText('Phone:')).not.toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Contact pagination' })).not.toBeInTheDocument()
    await screen.getByRole('tab', { name: 'General' }).click()
    await waitFor(() => expect(window.location.search).toBe('?tab=general'))
    await screen.getByRole('tab', { name: /Contacts/ }).click()
    await waitFor(() => expect(window.location.search).toBe('?tab=contacts'))
    await screen.getByRole('button', { name: 'Add contact' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled())
    await screen.getByRole('button', { name: 'Collapse navigation' }).click()
    expect(document.querySelector('.app-shell')).toHaveClass('sidebar-collapsed')
    expect(screen.getByRole('button', { name: 'Commercial Groups' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Change password' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).toHaveAttribute('title', 'Finish editing the address to continue.')
    expect(screen.getByRole('tab', { name: 'General' })).toBeDisabled()
    expect(screen.getByRole('tab', { name: /Addresses/ })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Back to customers' })).toBeDisabled()
    expect(screen.getByLabelText('Role / Job title')).toBeInTheDocument()
    expect(screen.getByLabelText('Role / Job title').closest('.form-grid')).toHaveClass('contact-form-grid')
    await screen.getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByRole('button', { name: 'Add contact' })).toHaveFocus()
    await screen.getByRole('button', { name: 'Add contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Created Contact' } })
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'created@example.com' } })
    await screen.getByRole('button', { name: 'Save contact' }).click()
    await waitFor(() => expect(contactRequests.some(request => request.method === 'POST')).toBe(true))
    expect(window.location.pathname).toBe(`/customers/${customerId}`)
    expect(JSON.parse(contactRequests.find(request => request.method === 'POST')!.body!)).toEqual({ name: 'Created Contact', role: null, email: 'created@example.com', phone: null })

    await screen.getByRole('button', { name: 'Edit contact' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    expect(screen.getByRole('tab', { name: 'General' })).not.toBeDisabled()
    expect(screen.getByRole('tab', { name: /Addresses/ })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Back to customers' })).not.toBeDisabled()
    fireEvent.change(screen.getByLabelText('Role / Job title'), { target: { value: 'Director' } })
    await screen.getByRole('button', { name: 'Save contact' }).click()
    await waitFor(() => expect(contactRequests.some(request => request.method === 'PATCH')).toBe(true))
    expect(JSON.parse(contactRequests.find(request => request.method === 'PATCH')!.body!)).toEqual({ name: 'Alex Garcia', role: 'Director', email: 'alex@example.com', phone: '+34 600 111 222' })
    expect(fetchMock.mock.calls.some(([input, request]) => String(input).includes('/contacts/') && request?.method === 'PATCH')).toBe(true)
  })

  it('MVP-006 - protects a dirty contact draft when navigation is requested', async () => {
    const customerId = '00000000-0000-0000-0000-000000000211'
    const customer = navigationCustomer(customerId, 'Draft contact customer')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"draft-contact-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts`)) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-contact-draft' }), { status: 200 })
      throw new Error(`Unexpected request: ${path} ${init?.method ?? ''}`)
    })
    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Contacts' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Add contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Unsaved person' } })
    const backButton = screen.getByRole('button', { name: 'Back to customers' })
    expect(backButton).toBeDisabled()
    await backButton.click()
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    expect(window.location.pathname).toBe(`/customers/${customerId}`)
    expect(screen.getByLabelText('Name')).toHaveValue('Unsaved person')
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled())
    await screen.getByRole('button', { name: 'Cancel' }).click()
    const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(dialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Name')).toHaveValue('Unsaved person')
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    await screen.getByRole('button', { name: 'Cancel' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.queryByLabelText('Name')).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
  })

  it('MVP-006 - confirms before cancelling a dirty contact edit', async () => {
    const customerId = '00000000-0000-0000-0000-000000000212'
    const contactId = 'contact-cancel-draft'
    const customer = navigationCustomer(customerId, 'Cancel contact customer')
    const contact = { id: contactId, customerId, name: 'Persisted person', role: 'Manager', email: null, phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"cancel-contact-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts`) && (!init || init.method === undefined)) return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      throw new Error(`Unexpected request: ${path} ${init?.method ?? ''}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Persisted person')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Edit contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Unsaved person' } })

    await screen.getByRole('button', { name: 'Customers' }).click()
    const navigationDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(navigationDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Name')).toHaveValue('Unsaved person')

    await screen.getByRole('button', { name: 'Cancel' }).click()
    const firstDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    expect(screen.getByLabelText('Name')).toHaveValue('Unsaved person')
    await within(firstDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Name')).toHaveValue('Unsaved person')

    await screen.getByRole('button', { name: 'Cancel' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    expect(screen.getByRole('button', { name: 'Edit contact' })).toBeInTheDocument()
    await waitFor(() => expect(screen.queryByLabelText('Name')).not.toBeInTheDocument())

    await screen.getByRole('button', { name: 'Edit contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Temporarily changed' } })
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Persisted person' } })
    await screen.getByRole('button', { name: 'Cancel' }).click()
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Edit contact' })).toBeInTheDocument()
  })

  it('MVP-006 - protects dirty contact drafts during browser/customer navigation', async () => {
    const firstCustomerId = '00000000-0000-0000-0000-000000000213'
    const secondCustomerId = '00000000-0000-0000-0000-000000000214'
    const firstCustomer = navigationCustomer(firstCustomerId, 'Contact customer A')
    const secondCustomer = navigationCustomer(secondCustomerId, 'Contact customer B')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [firstCustomer, secondCustomer], page: 1, pageSize: 25, total: 2 }), { status: 200 })
      if (path === `/api/v1/customers/${firstCustomerId}`) return new Response(JSON.stringify(firstCustomer), { status: 200, headers: { ETag: '"contact-nav-a-etag"' } })
      if (path === `/api/v1/customers/${secondCustomerId}`) return new Response(JSON.stringify(secondCustomer), { status: 200, headers: { ETag: '"contact-nav-b-etag"' } })
      if (path.startsWith(`/api/v1/customers/${firstCustomerId}/contacts`) || path.startsWith(`/api/v1/customers/${secondCustomerId}/contacts`)) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path} ${init?.method ?? ''}`)
    })

    window.history.replaceState({}, '', `/customers/${firstCustomerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Contacts' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Add contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Draft before customer navigation' } })

    window.history.pushState({}, '', `/customers/${secondCustomerId}?tab=contacts`)
    window.dispatchEvent(new PopStateEvent('popstate'))
    expect(window.location.pathname).toBe(`/customers/${firstCustomerId}`)
    expect(screen.getByLabelText('Name')).toHaveValue('Draft before customer navigation')
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    expect(window.location.pathname).toBe(`/customers/${firstCustomerId}`)
    expect(screen.getByLabelText('Name')).toHaveValue('Draft before customer navigation')
    await screen.getByRole('button', { name: 'Cancel' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
    window.history.pushState({}, '', `/customers/${secondCustomerId}?tab=contacts`)
    window.dispatchEvent(new PopStateEvent('popstate'))
    await waitFor(() => expect(screen.getByText('Contact customer B')).toBeInTheDocument())
    expect(window.location.pathname).toBe(`/customers/${secondCustomerId}`)
    await waitFor(() => expect(screen.queryByLabelText('Name')).not.toBeInTheDocument())
  })

  it('MVP-006 - paginates Contacts at ten records and uses the shared control', async () => {
    const customerId = '00000000-0000-0000-0000-000000000221'
    const customer = navigationCustomer(customerId, 'Paged contacts customer')
    let contacts = Array.from({ length: 11 }, (_, index) => ({
      id: `contact-${index + 1}`, customerId, name: `Contact ${index + 1}`, role: null, email: index === 0 ? 'first@example.com' : null, phone: null,
      createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null
    }))
    const contactUrls: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"paged-customer-etag"' } })
      if (path === `/api/v1/customers/${customerId}/contacts/contact-11` && (!init || init.method === undefined)) return new Response(JSON.stringify(contacts[10]), { status: 200, headers: { ETag: '"contact-11-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts`) && (!init || init.method === undefined)) {
        contactUrls.push(path)
        const page = Number(new URL(path, 'http://localhost').searchParams.get('page') ?? '1')
        const items = page === 1 ? contacts.slice(0, 10) : contacts.slice(10)
        return new Response(JSON.stringify({ items, page, pageSize: 10, total: contacts.length }), { status: 200 })
      }
      if (path === `/api/v1/auth/csrf`) return new Response(JSON.stringify({ token: 'csrf-contact-delete' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts/contact-11` && init?.method === 'DELETE') {
        contacts = contacts.filter(contact => contact.id !== 'contact-11')
        return new Response(null, { status: 204 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Contact 1')).toBeInTheDocument())
    await act(async () => { await new Promise(resolve => setTimeout(resolve, 350)) })
    expect(contactUrls[0]).toContain('pageSize=10')
    expect(screen.queryByText('Contact 11')).not.toBeInTheDocument()
    expect(screen.getByText('Contact 1').closest('li')?.querySelector('.form-grid')?.children).toHaveLength(2)
    expect(screen.getByRole('navigation', { name: 'Contact pagination' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Previous' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Next' })).not.toBeDisabled()

    await screen.getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(screen.getByText('Contact 11')).toBeInTheDocument())
    expect(contactUrls.at(-1)).toContain('page=2')
    expect(screen.queryByText('Contact 1')).not.toBeInTheDocument()
    await waitFor(() => expect(screen.getByRole('button', { name: 'Previous' })).not.toBeDisabled())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled())

    await screen.getByRole('button', { name: 'Delete contact' }).click()
    await within(screen.getByRole('dialog', { name: 'Delete this contact?' })).getByRole('button', { name: 'Delete' }).click()
    await waitFor(() => expect(screen.getByText('Contact 1')).toBeInTheDocument())
    expect(screen.queryByText('Contact 11')).not.toBeInTheDocument()
    expect(screen.queryByRole('navigation', { name: 'Contact pagination' })).not.toBeInTheDocument()
  })

  it('MVP-006 - protects a contact save in flight before allowing navigation', async () => {
    const customerId = '00000000-0000-0000-0000-000000000224'
    const contactId = 'contact-pending-save'
    const customer = navigationCustomer(customerId, 'Pending save customer')
    const contact = { id: contactId, customerId, name: 'Original contact', role: null, email: null, phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    let resolvePatch!: (response: Response) => void
    const patchResponse = new Promise<Response>(resolve => { resolvePatch = resolve })
    const patchPaths: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"pending-customer-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`) && (!init || init.method === undefined)) return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts/${contactId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(contact), { status: 200, headers: { ETag: '"pending-contact-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-pending-contact' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts/${contactId}` && init?.method === 'PATCH') {
        patchPaths.push(path)
        return patchResponse
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Original contact')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Edit contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Pending draft' } })
    await screen.getByRole('button', { name: 'Save contact' }).click()
    await waitFor(() => expect(patchPaths).toHaveLength(1))

    const backButton = screen.getByRole('button', { name: 'Back to customers' })
    expect(backButton).toBeDisabled()
    await backButton.click()
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument()
    expect(window.location.pathname).toBe(`/customers/${customerId}`)
    expect(screen.getByLabelText('Name')).toHaveValue('Pending draft')

    resolvePatch(new Response(JSON.stringify({ ...contact, name: 'Pending draft' }), { status: 200, headers: { ETag: '"updated-pending-contact-etag"' } }))
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save contact' })).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Back to customers' })).not.toBeDisabled())
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Discard unsaved customer changes?' })).not.toBeInTheDocument())
    await screen.getByRole('button', { name: 'Back to customers' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/customers'))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(screen.queryByText('Pending draft')).not.toBeInTheDocument()
  })

  it('MVP-006 - keeps navigation blocked during a pending contact create and releases it after success', async () => {
    const customerId = '00000000-0000-0000-0000-000000000225'
    const customer = navigationCustomer(customerId, 'Pending create customer')
    const created = { id: 'contact-created-pending', customerId, name: 'Created pending', role: null, email: null, phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    let resolvePost!: (response: Response) => void
    const postResponse = new Promise<Response>(resolve => { resolvePost = resolve })
    let postCount = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"pending-create-customer-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`) && (!init || init.method === undefined)) return new Response(JSON.stringify({ items: postCount ? [created] : [], page: 1, pageSize: 10, total: postCount ? 1 : 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-pending-create' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts` && init?.method === 'POST') { postCount += 1; return postResponse }
      throw new Error(`Unexpected request: ${path} ${init?.method ?? ''}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Contacts' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Add contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Created pending' } })
    await screen.getByRole('button', { name: 'Save contact' }).click()
    await waitFor(() => expect(postCount).toBe(1))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled())
    expect(screen.getByRole('button', { name: 'Back to customers' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).toHaveAttribute('title', 'Finish editing the address to continue.')

    resolvePost(new Response(JSON.stringify(created), { status: 201, headers: { ETag: '"created-pending-etag"' } }))
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save contact' })).not.toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled())
  })

  it('MVP-006 - retains the contact form and hard navigation lock after a save error', async () => {
    const customerId = '00000000-0000-0000-0000-000000000226'
    const contactId = 'contact-error-lock'
    const customer = navigationCustomer(customerId, 'Contact error customer')
    const contact = { id: contactId, customerId, name: 'Original contact', role: null, email: null, phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"error-lock-customer-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`) && (!init || init.method === undefined)) return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts/${contactId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(contact), { status: 200, headers: { ETag: '"error-lock-contact-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-error-lock' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/contacts/${contactId}` && init?.method === 'PATCH') return new Response(JSON.stringify({ title: 'Validation failed', detail: 'The contact could not be saved.' }), { status: 422, headers: { 'Content-Type': 'application/problem+json' } })
      throw new Error(`Unexpected request: ${path} ${init?.method ?? ''}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Original contact')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Edit contact' }).click()
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Failed draft' } })
    await screen.getByRole('button', { name: 'Save contact' }).click()
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Review the highlighted fields and try again.'))
    expect(screen.getByLabelText('Name')).toHaveValue('Failed draft')
    expect(screen.getByRole('button', { name: 'Save contact' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Customers' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Back to customers' })).not.toBeDisabled()
    await screen.getByRole('button', { name: 'Customers' }).click()
    const navigationDialog = await screen.findByRole('dialog', { name: 'Discard unsaved customer changes?' })
    await within(navigationDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Name')).toHaveValue('Failed draft')
  })

  it('MVP-006 - debounces contact search and ignores a stale page response', async () => {
    const customerId = '00000000-0000-0000-0000-000000000222'
    const customer = navigationCustomer(customerId, 'Search contacts customer')
    const contactUrls: string[] = []
    let resolveInitial!: (response: Response) => void
    const initialResponse = new Promise<Response>(resolve => { resolveInitial = resolve })
    const staleContact = { id: 'stale-contact', customerId, name: 'Stale result', role: null, email: null, phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const matchingContact = { ...staleContact, id: 'matching-contact', name: 'Alex Search' }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"search-customer-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts`) && (!init || init.method === undefined)) {
        contactUrls.push(path)
        if (contactUrls.length === 1) return initialResponse
        return new Response(JSON.stringify({ items: [matchingContact], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=contacts`)
    render(<App />)
    await waitFor(() => expect(screen.getByLabelText('Search contacts')).toBeInTheDocument())
    const searchInput = screen.getByLabelText('Search contacts')
    expect(searchInput.parentElement?.parentElement).toHaveClass('customer-filters')
    fireEvent.change(searchInput, { target: { value: 'alex' } })
    await act(async () => { await Promise.resolve() })
    expect(contactUrls).toHaveLength(1)

    resolveInitial(new Response(JSON.stringify({ items: [staleContact], page: 1, pageSize: 10, total: 1 }), { status: 200 }))
    await act(async () => { await Promise.resolve() })
    await new Promise(resolve => window.setTimeout(resolve, 350))
    await waitFor(() => expect(screen.getByText('Alex Search')).toBeInTheDocument())
    expect(screen.queryByText('Stale result')).not.toBeInTheDocument()
    expect(contactUrls.at(-1)).toContain('q=alex')
  })

  it('MVP-006 - paginates Addresses locally at ten records', async () => {
    const customerId = '00000000-0000-0000-0000-000000000223'
    const customer = {
      ...navigationCustomer(customerId, 'Paged addresses customer'),
      addresses: Array.from({ length: 11 }, (_, index) => ({
        id: `address-${index + 1}`, customerId, label: `Address ${index + 1}`, addressLine1: `${index + 1} Main street`, addressLine2: null, addressLine3: null,
        postalCode: null, locality: 'Madrid', province: null, countryCode: 'ES', isPrimary: index === 0
      }))
    }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"paged-address-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=addresses`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Address 1')).toBeInTheDocument())
    expect(screen.queryByText('Address 11')).not.toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Address pagination' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Previous' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Next' })).not.toBeDisabled()
    await screen.getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(screen.getByText('Address 11')).toBeInTheDocument())
    expect(screen.queryByText('Address 1')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Previous' })).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
  })

  it('MVP-007 - loads Upcoming and History with one timeline reference and independent cursors', async () => {
    const upcoming = { id: 'activity-upcoming', customerId: 'customer-1', title: 'Customer visit', type: 'VISIT', status: 'PLANNED', startsAtUtc: '2099-01-02T10:00:00Z', endsAtUtc: null, notes: null, summary: 'Visit', location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const history = { ...upcoming, id: 'activity-history', status: 'COMPLETED', startsAtUtc: '2025-01-02T10:00:00Z' }
    const nextUpcoming = { ...upcoming, id: 'activity-upcoming-2', summary: 'Next visit', startsAtUtc: '2099-01-03T10:00:00Z' }
    const activityRequests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: 'customer-1', legalName: 'Acme', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/activities?')) {
        activityRequests.push(path)
        const params = new URL(path, 'http://localhost').searchParams
        if (params.get('section') === 'upcoming' && params.get('cursor') === 'upcoming-cursor') return new Response(JSON.stringify({ items: [nextUpcoming], nextCursor: null, timelineReference: 'ref-1', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
        if (params.get('section') === 'upcoming') return new Response(JSON.stringify({ items: [upcoming], nextCursor: 'upcoming-cursor', timelineReference: 'ref-1', hasMore: true, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
        return new Response(JSON.stringify({ items: [history], nextCursor: null, timelineReference: 'ref-1', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'history' }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getAllByText('Visit').length).toBeGreaterThan(0))
    await waitFor(() => expect(screen.getByText('COMPLETED')).toBeInTheDocument())
    const historyRequest = activityRequests.find(request => new URL(request, 'http://localhost').searchParams.get('section') === 'history')
    expect(historyRequest).toContain('timelineReference=ref-1')
    expect(historyRequest).not.toContain('cursor=')
    await screen.getByRole('button', { name: 'Load more upcoming activities' }).click()
    await waitFor(() => expect(screen.getByText('Next visit')).toBeInTheDocument())
    const continuation = activityRequests.find(request => request.includes('cursor=upcoming-cursor'))
    expect(continuation).toBeDefined()
    expect(continuation).not.toContain('timelineReference=')
  })

  it('MVP-007 - renders the activity title and responsible display name without exposing the UUID', async () => {
    const responsibleId = '00000000-0000-0000-0000-000000000777'
    const activity = { id: 'activity-labelled', customerId: 'customer-1', title: 'Renewal call', type: 'CALL', status: 'PLANNED', startsAtUtc: '2099-01-02T10:00:00Z', endsAtUtc: null, notes: null, summary: null, location: null, responsibleUserId: responsibleId, responsibleUserDisplayName: 'Morgan Member', contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: 'customer-1', legalName: 'Acme', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [{ id: responsibleId, displayName: 'Morgan Member', email: 'morgan@example.com' }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(path, 'http://localhost').searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'label-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Renewal call')).toBeInTheDocument())
    expect(screen.getByText('Responsible: Morgan Member')).toBeInTheDocument()
    expect(screen.queryByText(responsibleId)).not.toBeInTheDocument()
  })

  it('MVP-007 - shows the activity title and contact names in the collapsed card', async () => {
    const contactId = '00000000-0000-0000-0000-000000000778'
    const activity = { id: 'activity-contact-label', customerId: 'customer-1', title: 'Customer visit', type: 'VISIT', status: 'PLANNED', startsAtUtc: '2099-01-02T10:00:00Z', endsAtUtc: null, notes: null, summary: null, location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [contactId], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const contact = { id: contactId, customerId: 'customer-1', name: 'Visit contact', role: null, email: 'contact@example.com' }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: 'customer-1', legalName: 'Acme', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers/customer-1/contacts?')) return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 100, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(path, 'http://localhost').searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'contact-label-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Customer visit')).toBeInTheDocument())
    await waitFor(() => expect(screen.getByText('Contacts: Visit contact')).toBeInTheDocument())
    expect(screen.queryByText(contactId)).not.toBeInTheDocument()
    const card = screen.getByText('Customer visit').closest('li') as HTMLElement
    expect(card.querySelector('.activity-card-title')).toHaveTextContent('Customer visit')
    expect(card.querySelector('.activity-card-meta')).toHaveTextContent('Visit')
    expect(card.querySelector('.activity-card-meta')).toHaveTextContent('PLANNED')
    expect(card.querySelector('.activity-card-meta time')).toBeInTheDocument()
    await expandActivityCard('Customer visit')
    const expandedCard = screen.getByText('Customer visit').closest('li') as HTMLElement
    const details = expandedCard.querySelector('.activity-card-details') as HTMLElement
    expect(within(details).queryByText(/Contacts:/)).not.toBeInTheDocument()
    expect(screen.getAllByText('Contacts: Visit contact')).toHaveLength(1)
  })

  it('MVP-007 - does not repeatedly reload responsible users when the selector is focused', async () => {
    const responsibleRequests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/users/active')) {
        responsibleRequests.push(path)
        return new Response(JSON.stringify({ items: [], totalCount: 0 }), { status: 200 })
      }
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'responsible-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    expect(screen.getByRole('group', { name: 'Notes' })).toHaveClass('activity-form-notes')
    expect(screen.getByRole('group', { name: 'Summary' })).toHaveClass('activity-form-summary')
    const activityDialog = screen.getByRole('dialog', { name: 'New activity' })
    expect(activityDialog.querySelector('.activity-details-grid')).toBeInTheDocument()
    expect(screen.getByLabelText('Notes')).toHaveClass('activity-notes-field')
    expect(screen.getByLabelText('Summary')).toHaveClass('activity-summary-field')
    expect(screen.getByRole('button', { name: 'Generate with AI' })).toBeInTheDocument()
    await waitFor(() => expect(responsibleRequests).toHaveLength(1))

    fireEvent.focus(screen.getByLabelText('Responsible'))
    await waitFor(() => expect(responsibleRequests).toHaveLength(2), { timeout: 1_000 })
    const requestCountAfterSearch = responsibleRequests.length
    await new Promise(resolve => window.setTimeout(resolve, 700))

    expect(responsibleRequests).toHaveLength(requestCountAfterSearch)
  })

  it('MVP-007 - carries the commercial group filter from the group list to Activities', async () => {
    const activityRequests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path === '/api/v1/commercial-groups' || path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([group], 1)
      if (path.startsWith('/api/v1/activities?')) {
        activityRequests.push(path)
        return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'group-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: new URL(path, 'http://localhost').searchParams.get('section') }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/commercial-groups')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Commercial Groups' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByText(group.name)).toBeInTheDocument())
    const groupListItem = screen.getByText(group.name).closest('li')
    expect(groupListItem).not.toBeNull()
    await within(groupListItem as HTMLElement).getByRole('button', { name: 'Activities' }).click()
    await waitFor(() => expect(window.location.pathname).toBe('/activities'))
    await waitFor(() => expect(activityRequests.length).toBeGreaterThanOrEqual(1))

    expect(new URL(activityRequests[0], 'http://localhost').searchParams.get('commercialGroupId')).toBe(group.id)
    const groupFilter = screen.getByRole('combobox', { name: 'Filter activities by commercial group' })
    expect(groupFilter).toHaveValue(group.name)
    expect(groupFilter.closest('.searchable-select')?.querySelector('input[type="hidden"]')).toHaveValue(group.id)
  })

  it('MVP-007 - creates a customer activity with an explicit type, local-to-UTC conversion and idempotency', async () => {
    const customerId = '00000000-0000-0000-0000-000000000701'
    const customer = navigationCustomer(customerId, 'Activity customer')
    const activityRequests: Array<{ path: string; init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [customer], total: 1 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-activity-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`)) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [{ id: 'member', displayName: 'Member', email: 'member@example.com' }], totalCount: 1 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-activity' }), { status: 200 })
      if (path.startsWith(`/api/v1/customers/${customerId}/activities`) && (!init || init.method === undefined)) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'ref-activity', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: path.includes('section=history') ? 'history' : 'upcoming' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities` && init?.method === 'POST') { activityRequests.push({ path, init }); return new Response(JSON.stringify({}), { status: 201, headers: { ETag: '"activity-etag"' } }) }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=activities`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    expect(screen.getByLabelText('Type *')).toHaveValue('')
    expect(screen.getByPlaceholderText('Search statuses')).toHaveValue('PLANNED')
    const defaultStart = screen.getByLabelText('Starts *') as HTMLInputElement
    expect(defaultStart.value).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/)
    expect(Math.abs(new Date(defaultStart.value).getTime() - Date.now())).toBeLessThan(61_000)
    fireEvent.change(screen.getByLabelText('Title *'), { target: { value: 'Customer call' } })
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    expect(screen.getByPlaceholderText('Search statuses')).toHaveValue('PLANNED')
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'EMAIL' } })
    expect(screen.getByPlaceholderText('Search statuses')).toHaveValue('COMPLETED')
    fireEvent.change(screen.getByPlaceholderText('Search statuses'), { target: { value: 'CANCELLED' } })
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'MEETING' } })
    await waitFor(() => expect(screen.getByPlaceholderText('Search statuses')).toHaveValue('CANCELLED'))
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    fireEvent.change(screen.getByLabelText('Starts *'), { target: { value: '2030-01-02T10:30' } })
    fireEvent.change(screen.getByLabelText('Hours'), { target: { value: '1' } })
    fireEvent.change(screen.getByLabelText('Minutes'), { target: { value: '30' } })
    await screen.getByRole('button', { name: 'Save activity' }).click()
    await waitFor(() => expect(activityRequests).toHaveLength(1))
    const request = activityRequests[0].init
    expect((request?.headers as Record<string, string>)['Idempotency-Key']).toBeTruthy()
    expect(JSON.parse(String(request?.body))).toMatchObject({ title: 'Customer call', type: 'CALL', status: 'CANCELLED', startsAtUtc: new Date('2030-01-02T10:30').toISOString(), endsAtUtc: new Date('2030-01-02T12:00').toISOString(), responsibleUserId: 'member' })
  })

  it('MVP-007 - adds a contact to an existing visit through the edit PATCH', async () => {
    const customerId = '00000000-0000-0000-0000-000000000704'
    const activityId = '00000000-0000-0000-0000-000000000705'
    const contactId = '00000000-0000-0000-0000-000000000706'
    const customer = navigationCustomer(customerId, 'Visit customer')
    const contact = { id: contactId, customerId, name: 'Visit contact', role: null, email: 'contact@example.com', phone: null, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const activity = { id: activityId, customerId, title: 'Customer visit', type: 'VISIT', status: 'PLANNED', startsAtUtc: '2026-10-17T10:00:00Z', endsAtUtc: null, notes: null, summary: null, location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const patchRequests: Array<{ path: string; init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [customer], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-activity-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`)) return new Response(JSON.stringify({ items: [contact], page: 1, pageSize: 100, total: 1 }), { status: 200 })
      if (path.startsWith(`/api/v1/commitments?activityId=${activityId}`)) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 10, total: 0 }), { status: 200 })
      if (path === `/api/v1/users/active?page=1&pageSize=100`) return new Response(JSON.stringify({ items: [], totalCount: 0 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(activity), { status: 200, headers: { ETag: '"activity-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/activities`) && (!init || init.method === undefined)) {
        const section = new URL(path, 'http://localhost').searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'visit-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section }), { status: 200 })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-activity-edit' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}` && init?.method === 'PATCH') {
        patchRequests.push({ path, init })
        return new Response(JSON.stringify({ ...activity, contactIds: [contactId] }), { status: 200, headers: { ETag: '"activity-etag-2"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=activities`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Customer visit')).toBeInTheDocument())
    await expandActivityCard('Customer visit')
    await screen.getByRole('button', { name: 'Edit activity' }).click()
    await waitFor(() => expect(screen.getByRole('dialog', { name: 'Edit activity' })).toBeInTheDocument())
    await screen.getByLabelText('Contacts').click()
    await waitFor(() => expect(screen.getByRole('option', { name: /Visit contact/ })).toBeInTheDocument())
    await screen.getByRole('option', { name: /Visit contact/ }).click()
    await screen.getByRole('button', { name: 'Save activity' }).click()

    await waitFor(() => expect(patchRequests).toHaveLength(1))
    expect((patchRequests[0].init?.headers as Record<string, string>)['If-Match']).toBe('"activity-etag"')
    expect(JSON.parse(String(patchRequests[0].init?.body))).toMatchObject({ type: 'VISIT', contactIds: [contactId] })
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('MVP-007 - uses paged server search for customer selection and ignores stale responses', async () => {
    let resolveOld!: (response: Response) => void
    let resolveNew!: (response: Response) => void
    const oldResponse = new Promise<Response>(resolve => { resolveOld = resolve })
    const newResponse = new Promise<Response>(resolve => { resolveNew = resolve })
    const customerRequests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) {
        customerRequests.push(path)
        const query = new URL(path, 'http://localhost').searchParams.get('q')
        if (query === 'old') return oldResponse
        if (query === 'new') return newResponse
        return new Response(JSON.stringify({ items: [{ id: 'initial-customer', legalName: 'Initial customer', tradeName: null }], page: 1, pageSize: 100, total: 1 }), { status: 200 })
      }
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'search-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    const customerInput = screen.getByRole('combobox', { name: 'Customer *' })
    fireEvent.focus(customerInput)
    fireEvent.change(customerInput, { target: { value: 'old' } })
    await waitFor(() => expect(customerRequests.some(path => new URL(path, 'http://localhost').searchParams.get('q') === 'old')).toBe(true), { timeout: 1000 })
    fireEvent.change(customerInput, { target: { value: 'new' } })
    await waitFor(() => expect(customerRequests.some(path => new URL(path, 'http://localhost').searchParams.get('q') === 'new')).toBe(true), { timeout: 1000 })
    resolveNew(new Response(JSON.stringify({ items: [{ id: 'new-customer', legalName: 'New customer', tradeName: null }], page: 1, pageSize: 100, total: 1 }), { status: 200 }))
    await waitFor(() => expect(within(screen.getByRole('listbox')).getByRole('option', { name: 'New customer' })).toBeInTheDocument())
    resolveOld(new Response(JSON.stringify({ items: [{ id: 'old-customer', legalName: 'Old customer', tradeName: null }], page: 1, pageSize: 100, total: 1 }), { status: 200 }))
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(within(screen.getByRole('listbox')).getByRole('option', { name: 'New customer' })).toBeInTheDocument()
    expect(within(screen.getByRole('listbox')).queryByRole('option', { name: 'Old customer' })).not.toBeInTheDocument()
    expect(customerRequests.filter(path => ['old', 'new'].includes(new URL(path, 'http://localhost').searchParams.get('q') ?? '')).every(path => new URL(path, 'http://localhost').searchParams.get('pageSize') === '25')).toBe(true)
  })

  it('MVP-007 - proposes a local end on completion but leaves a future-start activity empty', async () => {
    const customerId = '00000000-0000-0000-0000-000000000703'
    const customer = navigationCustomer(customerId, 'Completion customer')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [customer], total: 1 }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"completion-customer-etag"' } })
      if (path.startsWith(`/api/v1/customers/${customerId}/contacts?`)) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith(`/api/v1/customers/${customerId}/activities`)) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'completion-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: path.includes('section=history') ? 'history' : 'upcoming' }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=activities`)
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    fireEvent.change(screen.getByLabelText('Title *'), { target: { value: 'Past activity' } })
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    fireEvent.change(screen.getByLabelText('Starts *'), { target: { value: '2020-01-02T10:30' } })
    fireEvent.change(screen.getByPlaceholderText('Search statuses'), { target: { value: 'COMPLETED' } })
    await waitFor(() => expect(screen.getByLabelText('Ends')).not.toHaveValue(''))

    await screen.getByRole('button', { name: 'Cancel' }).click()
    await within(await screen.findByRole('dialog', { name: 'Discard unsaved activity changes?' })).getByRole('button', { name: 'Discard changes' }).click()
    await screen.getByRole('button', { name: 'New activity' }).click()
    fireEvent.change(screen.getByLabelText('Title *'), { target: { value: 'Future activity' } })
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    fireEvent.change(screen.getByLabelText('Starts *'), { target: { value: '2099-01-02T10:30' } })
    fireEvent.change(screen.getByPlaceholderText('Search statuses'), { target: { value: 'COMPLETED' } })
    expect(screen.getByLabelText('Ends')).toHaveValue('')
    expect(screen.getByRole('alert')).toHaveTextContent('future start')
  })

  it('MVP-007 - protects a clean activity creation form from navigation and preserves it when cancelled', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'ref-clean', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })
    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    await waitFor(() => expect(screen.getByRole('group', { name: 'New activity' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Customers' }).click()
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved activity changes?' })).not.toBeInTheDocument()
    expect(screen.getByRole('group', { name: 'New activity' })).toBeInTheDocument()
    expect(screen.getByRole('group', { name: 'New activity' })).toBeInTheDocument()
    expect(window.location.pathname).toBe('/activities')
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    await screen.getByRole('button', { name: 'Cancel' }).click()
    const discardFormDialog = await screen.findByRole('dialog', { name: 'Discard unsaved activity changes?' })
    await waitFor(() => expect(screen.getByLabelText('Type *')).toHaveValue('Call'))
    await within(discardFormDialog).getByRole('button', { name: 'Cancel' }).click()
    await waitFor(() => expect(screen.getByLabelText('Type *')).toHaveValue('Call'))
  })

  it('MVP-007 - blocks navigation without a discard dialog while an activity mutation is pending', async () => {
    const customerId = '00000000-0000-0000-0000-000000000702'
    let resolvePost!: (response: Response) => void
    const pendingPost = new Promise<Response>(resolve => { resolvePost = resolve })
    let postCalls = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Pending customer', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'ref-pending', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: 'upcoming' }), { status: 200 })
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], totalCount: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-pending' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities` && init?.method === 'POST') { postCalls += 1; return pendingPost }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    fireEvent.change(screen.getByLabelText('Title *'), { target: { value: 'Pending call' } })
    await screen.getByLabelText('Customer *').click()
    const customerOptions = await screen.findByRole('listbox', { name: 'Customer * options' })
    await within(customerOptions).getByRole('option', { name: 'Pending customer' }).click()
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'CALL' } })
    fireEvent.change(screen.getByLabelText('Starts *'), { target: { value: '2030-01-02T10:30' } })
    await screen.getByRole('button', { name: 'Save activity' }).click()
    await waitFor(() => expect(postCalls).toBe(1))
    await screen.getByRole('button', { name: 'Customers' }).click()
    expect(window.location.pathname).toBe('/activities')
    expect(screen.queryByRole('dialog', { name: 'Discard unsaved activity changes?' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Customers' })).toBeDisabled()
    expect(screen.getByText('Finish the activity operation or discard the activity draft to continue.')).toBeInTheDocument()
    resolvePost(new Response(JSON.stringify({}), { status: 201 }))
    await waitFor(() => expect(screen.queryByRole('group', { name: 'New activity' })).not.toBeInTheDocument())
  })

  it('MVP-007.1 - generates an editable proposal from a new activity without saving until acceptance and normal submit', async () => {
    const customer = { id: 'summary-customer', legalName: 'Summary customer', tradeName: null }
    const aiRequests: Array<{ path: string; init?: RequestInit }> = []
    const activityPosts: Array<{ path: string; init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [customer], total: 1, page: 1, pageSize: 100 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/ai/activity-summary/capability') return new Response(JSON.stringify({ available: true }), { status: 200 })
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'summary-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: new URL(path, 'http://localhost').searchParams.get('section') }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-summary' }), { status: 200 })
      if (path === '/api/v1/ai/activity-summary' && init?.method === 'POST') { aiRequests.push({ path, init }); return new Response(JSON.stringify({ summary: 'Generated proposal' }), { status: 200 }) }
      if (path === `/api/v1/customers/${customer.id}/activities` && init?.method === 'POST') { activityPosts.push({ path, init }); return new Response(JSON.stringify({}), { status: 201, headers: { ETag: '"summary-etag"' } }) }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    fireEvent.change(screen.getByLabelText('Title *'), { target: { value: 'AI visit' } })
    await screen.getByLabelText('Customer *').click()
    const customerOptions = await screen.findByRole('listbox', { name: 'Customer * options' })
    await waitFor(() => expect(within(customerOptions).getByRole('option', { name: 'Summary customer' })).toBeInTheDocument())
    await within(customerOptions).getByRole('option', { name: 'Summary customer' }).click()
    fireEvent.change(screen.getByLabelText('Type *'), { target: { value: 'VISIT' } })
    fireEvent.change(screen.getByLabelText('Starts *'), { target: { value: '2030-01-02T10:30' } })
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Discussed renewal and next steps.' } })
    await waitFor(() => expect(screen.getByRole('button', { name: 'Generate with AI' })).toBeEnabled())
    await screen.getByRole('button', { name: 'Generate with AI' }).click()
    const summaryDialog = await screen.findByRole('dialog', { name: 'Generate activity summary' })
    expect(within(summaryDialog).getByRole('button', { name: 'Short' })).toBeInTheDocument()
    expect(within(summaryDialog).getByRole('button', { name: 'Medium' })).toBeInTheDocument()
    await within(summaryDialog).getByRole('button', { name: 'Long' }).click()

    await waitFor(() => expect(aiRequests).toHaveLength(1))
    expect(JSON.parse(String(aiRequests[0].init?.body))).toMatchObject({ notes: 'Discussed renewal and next steps.', activityType: 'VISIT', length: 'LONG' })
    expect(activityPosts).toHaveLength(0)
    await waitFor(() => expect(screen.getByRole('region', { name: 'AI summary proposal' })).toBeInTheDocument())
    expect(screen.getByLabelText('AI summary proposal text')).toHaveClass('activity-summary-proposal-field')
    expect(within(summaryDialog).getByRole('button', { name: 'Discard' })).toBeInTheDocument()
    await within(summaryDialog).getByRole('button', { name: 'Regenerate' }).click()
    await waitFor(() => expect(aiRequests).toHaveLength(2))
    fireEvent.change(screen.getByLabelText('AI summary proposal text'), { target: { value: 'Edited proposal' } })
    await screen.getByRole('button', { name: 'Accept' }).click()
    expect(screen.getByLabelText('Summary')).toHaveValue('Edited proposal')
    expect(activityPosts).toHaveLength(0)

    await screen.getByRole('button', { name: 'Save activity' }).click()
    await waitFor(() => expect(activityPosts).toHaveLength(1))
    expect(JSON.parse(String(activityPosts[0].init?.body))).toMatchObject({ summary: 'Edited proposal', notes: 'Discussed renewal and next steps.' })
  })

  it('MVP-007.1 - requires confirmation before replacing an existing Summary and preserves it when cancelled', async () => {
    const customerId = 'summary-existing-customer'
    const activityId = 'summary-existing-activity'
    const activity = { id: activityId, customerId, title: 'Existing visit', type: 'VISIT', status: 'PLANNED', startsAtUtc: '2030-01-02T10:30:00Z', endsAtUtc: null, notes: 'Existing notes', summary: 'Original summary', location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const patches: Array<{ path: string; init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Existing customer', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/ai/activity-summary/capability') return new Response(JSON.stringify({ available: true }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}` && (!init || init.method === undefined)) return new Response(JSON.stringify({ id: customerId, legalName: 'Existing customer', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', commercialGroupId: null, email: null, phone: null, website: null, notes: null, isActive: true, addresses: [] }), { status: 200, headers: { ETag: '"summary-customer-etag"' } })
      if (path === `/api/v1/customers/${customerId}/contacts?page=1&pageSize=100`) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith(`/api/v1/customers/${customerId}/activities?`)) return new Response(JSON.stringify({ items: new URL(path, 'http://localhost').searchParams.get('section') === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'summary-existing-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: new URL(path, 'http://localhost').searchParams.get('section') }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}` && (!init || init.method === undefined)) return new Response(JSON.stringify(activity), { status: 200, headers: { ETag: '"summary-existing-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-summary-existing' }), { status: 200 })
      if (path === '/api/v1/ai/activity-summary' && init?.method === 'POST') return new Response(JSON.stringify({ summary: 'Replacement proposal' }), { status: 200 })
      if (path === `/api/v1/customers/${customerId}/activities/${activityId}` && init?.method === 'PATCH') { patches.push({ path, init }); return new Response(JSON.stringify(activity), { status: 200, headers: { ETag: '"summary-existing-etag-2"' } }) }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', `/customers/${customerId}?tab=activities`)
    render(<App />)
    await waitFor(() => expect(screen.getByText('Existing visit')).toBeInTheDocument())
    await expandActivityCard('Existing visit')
    await screen.getByRole('button', { name: 'Edit activity' }).click()
    await waitFor(() => expect(screen.getByRole('dialog', { name: 'Edit activity' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('button', { name: 'Generate with AI' })).toBeEnabled())
    await screen.getByRole('button', { name: 'Generate with AI' }).click()
    const summaryDialog = await screen.findByRole('dialog', { name: 'Generate activity summary' })
    await within(summaryDialog).getByRole('button', { name: 'Medium' }).click()
    await waitFor(() => expect(screen.getByRole('region', { name: 'AI summary proposal' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Customers' }).click()
    const navigationDialog = await screen.findByRole('dialog', { name: 'Discard unsaved activity changes?' })
    await within(navigationDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByRole('region', { name: 'AI summary proposal' })).toBeInTheDocument()
    await screen.getByRole('button', { name: 'Accept' }).click()
    const replaceDialog = await screen.findByRole('dialog', { name: 'Replace existing Summary?' })
    expect(screen.getByLabelText('Summary')).toHaveValue('Original summary')
    await within(replaceDialog).getByRole('button', { name: 'Cancel' }).click()
    expect(screen.getByLabelText('Summary')).toHaveValue('Original summary')
    await screen.getByRole('button', { name: 'Accept' }).click()
    await within(await screen.findByRole('dialog', { name: 'Replace existing Summary?' })).getByRole('button', { name: 'Replace summary' }).click()
    expect(screen.getByLabelText('Summary')).toHaveValue('Replacement proposal')
    await screen.getByRole('button', { name: 'Save activity' }).click()
    await waitFor(() => expect(patches).toHaveLength(1))
    expect(JSON.parse(String(patches[0].init?.body))).toMatchObject({ summary: 'Replacement proposal' })
  })

  it('MVP-007.1 - ignores an AI response when Notes change while generation is pending', async () => {
    let resolveAi!: (response: Response) => void
    const aiResponse = new Promise<Response>(resolve => { resolveAi = resolve })
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path === '/api/v1/ai/activity-summary/capability') return new Response(JSON.stringify({ available: true }), { status: 200 })
      if (path === '/api/v1/users/active?page=1&pageSize=100') return new Response(JSON.stringify({ items: [], total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/activities?')) return new Response(JSON.stringify({ items: [], nextCursor: null, timelineReference: 'summary-stale-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section: new URL(path, 'http://localhost').searchParams.get('section') }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-summary-stale' }), { status: 200 })
      if (path === '/api/v1/ai/activity-summary' && init?.method === 'POST') return aiResponse
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Activities' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New activity' }).click()
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'Old notes' } })
    await waitFor(() => expect(screen.getByRole('button', { name: 'Generate with AI' })).toBeEnabled())
    await screen.getByRole('button', { name: 'Generate with AI' }).click()
    const summaryDialog = await screen.findByRole('dialog', { name: 'Generate activity summary' })
    await within(summaryDialog).getByRole('button', { name: 'Medium' }).click()
    const generationStatus = screen.getByText('Generating summary...').closest('[role="status"]')
    expect(generationStatus).not.toBeNull()
    expect(generationStatus?.querySelector('.activity-summary-spinner')).toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'New notes' } })
    resolveAi(new Response(JSON.stringify({ summary: 'Stale proposal' }), { status: 200 }))
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(screen.queryByText('Generating summary...')).not.toBeInTheDocument()
    expect(screen.getByLabelText('Notes')).toHaveValue('New notes')
    expect(screen.queryByRole('region', { name: 'AI summary proposal' })).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Summary')).toHaveValue('')
  })

  it('MVP-008 Slice 2 - loads activity commitments with real pagination and terminal cards are view-only', async () => {
    const activityId = '00000000-0000-0000-0000-000000008201'
    const customerId = '00000000-0000-0000-0000-000000008202'
    const activity = { id: activityId, customerId, title: 'Renewal visit', type: 'VISIT', status: 'PLANNED', startsAtUtc: '2099-01-02T10:00:00Z', endsAtUtc: null, notes: null, summary: null, location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const commitment = { id: '00000000-0000-0000-0000-000000008203', description: 'Send renewal proposal', category: 'TASK', status: 'OPEN', assignedUserId: 'member', assignedUserDisplayName: 'Member', dueDate: '2099-01-03', activityId, customerId, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    const terminal = { ...commitment, id: '00000000-0000-0000-0000-000000008204', description: 'Already completed', status: 'COMPLETED' }
    const pageRequests: string[] = []
    const transitionPatches: Array<{ init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Commitment customer', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(path, 'http://localhost').searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'commitment-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section }), { status: 200 })
      }
      if (path.startsWith(`/api/v1/commitments?activityId=${activityId}`)) {
        pageRequests.push(path)
        const page = new URL(path, 'http://localhost').searchParams.get('page')
        const firstPage = [commitment, ...Array.from({ length: 9 }, (_, index) => ({ ...commitment, id: `${commitment.id}-${index}`, description: `Additional commitment ${index + 1}` }))]
        return new Response(JSON.stringify({ items: page === '2' ? [terminal] : firstPage, page: Number(page), pageSize: 10, total: 11 }), { status: 200 })
      }
      if (path === `/api/v1/commitments/${commitment.id}` && (!init || init.method === undefined)) return new Response(JSON.stringify(commitment), { status: 200, headers: { ETag: '"commitment-etag"' } })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-transition' }), { status: 200 })
      if (path === `/api/v1/commitments/${commitment.id}` && init?.method === 'PATCH') { transitionPatches.push({ init }); return new Response(JSON.stringify({ ...commitment, status: 'COMPLETED' }), { status: 200, headers: { ETag: '"commitment-etag-2"' } }) }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Renewal visit')).toBeInTheDocument())
    await expandActivityCard('Renewal visit')
    await waitFor(() => expect(screen.getByText('Send renewal proposal')).toBeInTheDocument())
    expect(screen.getByRole('navigation', { name: 'Commitments pagination' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Previous' })).toBeDisabled()
    const firstPageRequestCount = () => pageRequests.filter(path => new URL(path, 'http://localhost').searchParams.get('page') === '1').length
    const firstPageRequestsBeforeTransition = firstPageRequestCount()
    await within(screen.getByText('Send renewal proposal').closest('li') as HTMLElement).getByRole('button', { name: 'Mark completed' }).click()
    const completionDialog = await screen.findByRole('dialog', { name: 'Complete commitment?' })
    await within(completionDialog).getByRole('button', { name: 'Mark completed' }).click()
    await waitFor(() => expect(transitionPatches).toHaveLength(1))
    expect((transitionPatches[0].init?.headers as Record<string, string>)['If-Match']).toBe('"commitment-etag"')
    expect(JSON.parse(String(transitionPatches[0].init?.body))).toEqual({ status: 'COMPLETED' })
    await waitFor(() => expect(firstPageRequestCount()).toBeGreaterThan(firstPageRequestsBeforeTransition))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Next' })).toBeEnabled())
    await screen.getByRole('button', { name: 'Next' }).click()
    await waitFor(() => expect(screen.getByText('Already completed')).toBeInTheDocument())
    expect(screen.queryByRole('button', { name: 'Edit commitment' })).not.toBeInTheDocument()
    expect(pageRequests.some(path => new URL(path, 'http://localhost').searchParams.get('page') === '2')).toBe(true)
  })

  it('MVP-008 Slice 2 - creates an activity commitment with stable idempotency and preserves a stale edit draft', async () => {
    const activityId = '00000000-0000-0000-0000-000000008211'
    const customerId = '00000000-0000-0000-0000-000000008212'
    const activity = { id: activityId, customerId, title: 'Customer follow-up', type: 'CALL', status: 'PLANNED', startsAtUtc: '2099-01-02T10:00:00Z', endsAtUtc: null, notes: null, summary: null, location: null, responsibleUserId: null, responsibleUserDisplayName: null, contactIds: [], createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: null, createdByIntegrationId: null, updatedByUserId: null, updatedByIntegrationId: null }
    const commitment = { id: '00000000-0000-0000-0000-000000008213', description: 'Call customer', category: 'FOLLOW_UP', status: 'OPEN', assignedUserId: 'member', assignedUserDisplayName: 'Member', dueDate: null, activityId, customerId, createdAtUtc: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', createdByUserId: 'member', createdByIntegrationId: null, updatedByUserId: 'member', updatedByIntegrationId: null }
    const creates: Array<{ init?: RequestInit }> = []
    const patches: Array<{ init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Commitment customer', tradeName: null }], total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/commercial-groups?')) return commercialGroupListResponse([], 0)
      if (path.startsWith('/api/v1/activities?')) {
        const section = new URL(path, 'http://localhost').searchParams.get('section')
        return new Response(JSON.stringify({ items: section === 'upcoming' ? [activity] : [], nextCursor: null, timelineReference: 'commitment-edit-ref', hasMore: false, asOfUtc: '2026-01-01T00:00:00Z', section }), { status: 200 })
      }
      if (path.startsWith(`/api/v1/commitments?activityId=${activityId}`)) return new Response(JSON.stringify({ items: [commitment], page: 1, pageSize: 10, total: 1 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-commitment' }), { status: 200 })
      if (path === '/api/v1/commitments' && init?.method === 'POST') { creates.push({ init }); return new Response(JSON.stringify(commitment), { status: 201, headers: { ETag: '"commitment-etag"' } }) }
      if (path === `/api/v1/commitments/${commitment.id}` && (!init || init.method === undefined)) return new Response(JSON.stringify(commitment), { status: 200, headers: { ETag: '"commitment-etag"' } })
      if (path === `/api/v1/commitments/${commitment.id}` && init?.method === 'PATCH') { patches.push({ init }); return new Response(JSON.stringify(commitment), { status: 412, headers: { 'Content-Type': 'application/problem+json' } }) }
      throw new Error(`Unexpected request: ${path}`)
    })

    window.history.replaceState({}, '', '/activities')
    render(<App />)
    await waitFor(() => expect(screen.getByText('Customer follow-up')).toBeInTheDocument())
    await expandActivityCard('Customer follow-up')
    await waitFor(() => expect(screen.getByText('Call customer')).toBeInTheDocument())
    await screen.getByRole('button', { name: 'New commitment' }).click()
    fireEvent.change(screen.getByLabelText('Description *'), { target: { value: 'Call customer tomorrow' } })
    await screen.getByRole('button', { name: 'Save commitment' }).click()
    await waitFor(() => expect(creates).toHaveLength(1))
    expect(JSON.parse(String(creates[0].init?.body))).toMatchObject({ activityId, customerId, assignedUserId: 'member' })
    expect((creates[0].init?.headers as Record<string, string>)['Idempotency-Key']).toBeTruthy()

    await screen.getByRole('button', { name: 'Edit commitment' }).click()
    await waitFor(() => expect(screen.getByRole('dialog', { name: 'Edit commitment' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Description *'), { target: { value: 'Changed draft' } })
    await screen.getByRole('button', { name: 'Save commitment' }).click()
    await waitFor(() => expect(patches).toHaveLength(1))
    expect((patches[0].init?.headers as Record<string, string>)['If-Match']).toBe('"commitment-etag"')
    expect(screen.getByLabelText('Description *')).toHaveValue('Changed draft')
    expect(screen.getByRole('alert')).toHaveTextContent('This record changed elsewhere.')
  })
})

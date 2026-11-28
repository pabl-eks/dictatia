import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { HomeDashboard } from './HomeDashboard'
import type { Activity } from './Activities'
import type { Commitment } from './Commitments'

function localDate(offsetDays = 0) {
  const date = new Date()
  date.setDate(date.getDate() + offsetDays)
  return date.getFullYear() + '-' + String(date.getMonth() + 1).padStart(2, '0') + '-' + String(date.getDate()).padStart(2, '0')
}

function activity(id: string, title: string): Activity {
  return {
    id,
    customerId: 'customer-1',
    title,
    type: 'VISIT',
    status: 'COMPLETED',
    startsAtUtc: '2026-11-14T09:00:00Z',
    endsAtUtc: '2026-11-14T10:00:00Z',
    notes: 'Shared CRM notes must not be rendered on Home.',
    summary: null,
    location: null,
    responsibleUserId: null,
    responsibleUserDisplayName: null,
    contactIds: [],
    createdAtUtc: '2026-11-14T10:00:00Z',
    updatedAtUtc: '2026-11-14T10:00:00Z',
    createdByUserId: null,
    createdByIntegrationId: null,
    updatedByUserId: null,
    updatedByIntegrationId: null,
  }
}

function commitment(id: string, description: string, dueDate: string | null): Commitment {
  return {
    id,
    description,
    category: 'TASK',
    status: 'OPEN',
    assignedUserId: 'member-1',
    assignedUserDisplayName: 'Member',
    dueDate,
    activityId: null,
    customerId: null,
    createdAtUtc: '2026-11-01T00:00:00Z',
    updatedAtUtc: '2026-11-01T00:00:00Z',
    createdByUserId: 'member-1',
    createdByIntegrationId: null,
    updatedByUserId: 'member-1',
    updatedByIntegrationId: null,
  }
}

function proposal(id: string, aiJobId: string, privateNoteId: string, summary: string) {
  return { id, aiJobId, privateNoteId, state: 'DRAFT', summary, updatedAtUtc: '2026-11-14T10:00:00Z' }
}

function jsonResponse(value: unknown, status = 200) {
  return new Response(JSON.stringify(value), { status })
}

function setup(readProblem = async (response: Response) => 'Request failed (' + response.status + ').') {
  const navigate = vi.fn()
  const fetchMock = vi.spyOn(globalThis, 'fetch')
  render(<HomeDashboard readProblem={readProblem} navigate={navigate} />)
  return { fetchMock, navigate }
}

describe('HomeDashboard', () => {
  afterEach(() => {
    cleanup()
    vi.restoreAllMocks()
  })

  it('loads overdue commitments, recent Activities and only the current owner proposal list', async () => {
    const oldDate = localDate(-1)
    const records = [
      commitment('commitment-overdue', 'Send the overdue proposal', oldDate),
      commitment('commitment-today', 'Call the customer today', localDate()),
      commitment('commitment-undated', 'Prepare a follow-up', null),
    ]
    const ownerProposal = proposal('private-proposal-identifier', 'private-job-identifier', 'private-note-identifier', 'Private proposal summary')
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/api/v1/commitments?status=OPEN&page=1&pageSize=5') return jsonResponse({ items: records, page: 1, pageSize: 5, total: 3 })
      if (path === '/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=5') return jsonResponse({ items: [ownerProposal], page: 1, pageSize: 5, total: 1 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return jsonResponse({ items: [], timelineReference: 'protected-home-reference' })
      if (path.startsWith('/api/v1/activities?')) {
        const params = new URL(path, 'http://localhost').searchParams
        expect(params.get('section')).toBe('history')
        expect(params.get('limit')).toBe('5')
        expect(params.get('timelineReference')).toBe('protected-home-reference')
        return jsonResponse({ items: [activity('activity-1', 'Recent customer visit')] })
      }
      throw new Error('Unexpected request: ' + path)
    })
    const navigate = vi.fn()
    render(<HomeDashboard readProblem={async response => 'Request failed (' + response.status + ').'} navigate={navigate} />)

    expect(await screen.findByText('Send the overdue proposal')).toBeInTheDocument()
    const overdueCard = screen.getByText('Send the overdue proposal').closest('li') as HTMLElement
    expect(overdueCard.querySelector('.home-due')).toHaveClass('home-due-overdue')
    const todayCard = screen.getByText('Call the customer today').closest('li') as HTMLElement
    expect(todayCard.querySelector('.home-due')).not.toHaveClass('home-due-overdue')
    expect(screen.getByText('Without due date')).toBeInTheDocument()
    expect(await screen.findByText('Recent customer visit')).toBeInTheDocument()
    expect(screen.getByText('Private proposal summary')).toBeInTheDocument()
    expect(screen.queryByText('Shared CRM notes must not be rendered on Home.')).not.toBeInTheDocument()

    const privateIds = ['private-proposal-identifier', 'private-job-identifier', 'private-note-identifier']
    for (const privateId of privateIds) expect(document.body.textContent).not.toContain(privateId)
    const commitmentRequest = fetchMock.mock.calls.find(([input]) => String(input).startsWith('/api/v1/commitments?'))
    const proposalRequest = fetchMock.mock.calls.find(([input]) => String(input).startsWith('/api/v1/ai-proposals?'))
    const activityRequests = fetchMock.mock.calls.filter(([input]) => String(input).startsWith('/api/v1/activities?'))
    expect((commitmentRequest?.[1] as RequestInit).credentials).toBe('include')
    expect((commitmentRequest?.[1] as RequestInit).cache).toBe('no-store')
    expect((proposalRequest?.[1] as RequestInit).credentials).toBe('include')
    expect((proposalRequest?.[1] as RequestInit).cache).toBe('no-store')
    expect(proposalRequest?.[0]).toBe('/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=5')
    expect(activityRequests).toHaveLength(2)
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/ai-jobs'))).toBe(false)
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/ai-proposals/'))).toBe(false)

    fireEvent.click(screen.getByRole('button', { name: 'Open customers' }))
    expect(navigate).toHaveBeenCalledWith('/customers')
    fireEvent.click(screen.getByRole('button', { name: 'Review in Private Notes' }))
    expect(navigate).toHaveBeenCalledWith('/private-notes')
    fireEvent.click(screen.getAllByRole('button', { name: 'View all' })[0])
    expect(navigate).toHaveBeenCalledWith('/commitments')
  })

  it('shows independent empty states when there are no commitments, proposals or recent Activities', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return jsonResponse({ items: [], page: 1, pageSize: 5, total: 0 })
      if (path.startsWith('/api/v1/ai-proposals?')) return jsonResponse({ items: [], page: 1, pageSize: 5, total: 0 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return jsonResponse({ items: [], timelineReference: 'empty-reference' })
      if (path.startsWith('/api/v1/activities?')) return jsonResponse({ items: [] })
      throw new Error('Unexpected request: ' + path)
    })
    setup()

    expect(await screen.findByText('No open commitments.')).toBeInTheDocument()
    expect(await screen.findByText('No saved proposals need review.')).toBeInTheDocument()
    expect(await screen.findByText('No recent activities.')).toBeInTheDocument()
  })

  it('announces loading in each dashboard panel and clears it when data arrives', async () => {
    let resolveCommitments!: (response: Response) => void
    let resolveProposals!: (response: Response) => void
    let resolveUpcoming!: (response: Response) => void
    const commitmentsResponse = new Promise<Response>(resolve => { resolveCommitments = resolve })
    const proposalsResponse = new Promise<Response>(resolve => { resolveProposals = resolve })
    const upcomingResponse = new Promise<Response>(resolve => { resolveUpcoming = resolve })
    vi.spyOn(globalThis, 'fetch').mockImplementation(input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return commitmentsResponse
      if (path.startsWith('/api/v1/ai-proposals?')) return proposalsResponse
      if (path === '/api/v1/activities?section=upcoming&limit=1') return upcomingResponse
      if (path.startsWith('/api/v1/activities?')) return Promise.resolve(jsonResponse({ items: [] }))
      throw new Error('Unexpected request: ' + path)
    })
    render(<HomeDashboard readProblem={async () => 'Request failed.'} navigate={vi.fn()} />)

    expect(screen.getByText('Loading commitments…')).toBeInTheDocument()
    expect(screen.getByText('Loading saved proposals…')).toBeInTheDocument()
    expect(screen.getByText('Loading recent activities…')).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Open commitments' })).toHaveAttribute('aria-busy', 'true')
    expect(screen.getByRole('region', { name: 'Saved proposals' })).toHaveAttribute('aria-busy', 'true')

    await act(async () => {
      resolveCommitments(jsonResponse({ items: [], total: 0 }))
      resolveProposals(jsonResponse({ items: [], total: 0 }))
      resolveUpcoming(jsonResponse({ items: [], timelineReference: 'loading-reference' }))
      await Promise.resolve()
    })
    expect(await screen.findByText('No open commitments.')).toBeInTheDocument()
    expect(await screen.findByText('No saved proposals need review.')).toBeInTheDocument()
    expect(await screen.findByText('No recent activities.')).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Saved proposals' })).toHaveAttribute('aria-busy', 'false')
  })

  it('renders authorization failures accessibly and retries each dashboard panel independently', async () => {
    let commitmentCalls = 0
    let proposalCalls = 0
    let upcomingCalls = 0
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) {
        commitmentCalls += 1
        return commitmentCalls === 1 ? jsonResponse({ code: 'forbidden' }, 403) : jsonResponse({ items: [], total: 0 })
      }
      if (path.startsWith('/api/v1/ai-proposals?')) {
        proposalCalls += 1
        return proposalCalls === 1 ? jsonResponse({ code: 'forbidden' }, 403) : jsonResponse({ items: [], total: 0 })
      }
      if (path.startsWith('/api/v1/activities?section=upcoming')) {
        upcomingCalls += 1
        return upcomingCalls === 1 ? jsonResponse({ code: 'unauthorized' }, 401) : jsonResponse({ items: [], timelineReference: 'retry-reference' })
      }
      if (path.startsWith('/api/v1/activities?')) return jsonResponse({ items: [] })
      throw new Error('Unexpected request: ' + path)
    })
    setup(async response => response.status === 401 ? 'Session expired.' : 'Access denied.')

    const alerts = await screen.findAllByRole('alert')
    expect(alerts).toHaveLength(3)
    expect(screen.getByText('Session expired.')).toBeInTheDocument()
    expect(screen.getAllByText('Access denied.')).toHaveLength(2)

    fireEvent.click(screen.getByRole('button', { name: 'Retry commitments' }))
    await waitFor(() => expect(screen.getByText('No open commitments.')).toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Retry proposals' }))
    await waitFor(() => expect(screen.getByText('No saved proposals need review.')).toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Retry activities' }))
    await waitFor(() => expect(screen.getByText('No recent activities.')).toBeInTheDocument())
    expect(commitmentCalls).toBe(2)
    expect(proposalCalls).toBe(2)
    expect(upcomingCalls).toBe(2)
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/ai-jobs'))).toBe(false)
  })

  it('keeps a replaceable assistant mount point outside shared CRM data requests', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return jsonResponse({ items: [], total: 0 })
      if (path.startsWith('/api/v1/ai-proposals?')) return jsonResponse({ items: [], total: 0 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return jsonResponse({ items: [], timelineReference: 'assistant-slot-reference' })
      if (path.startsWith('/api/v1/activities?')) return jsonResponse({ items: [] })
      throw new Error('Unexpected request: ' + path)
    })
    render(<HomeDashboard readProblem={async () => 'Request failed.'} navigate={vi.fn()} assistantSlot={<div>Assistant mounts here.</div>} />)

    expect(await screen.findByText('Assistant mounts here.')).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Assistant' })).toBeInTheDocument()
  })

  it('routes the recording shortcut into the existing Private Notes create flow', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/commitments?')) return jsonResponse({ items: [], total: 0 })
      if (path.startsWith('/api/v1/ai-proposals?')) return jsonResponse({ items: [], total: 0 })
      if (path === '/api/v1/activities?section=upcoming&limit=1') return jsonResponse({ items: [], timelineReference: 'record-shortcut' })
      if (path.startsWith('/api/v1/activities?')) return jsonResponse({ items: [] })
      throw new Error('Unexpected request: ' + path)
    })
    const navigate = vi.fn()
    render(<HomeDashboard readProblem={async () => 'Request failed.'} navigate={navigate} />)

    fireEvent.click(screen.getByRole('button', { name: 'Record a private note' }))

    expect(navigate).toHaveBeenCalledWith('/private-notes?new=record&start=recording')
  })
})

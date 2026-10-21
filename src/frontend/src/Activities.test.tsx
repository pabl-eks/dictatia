import { cleanup, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ActivityTimelinePage } from './Activities'

const customerId = '00000000-0000-0000-0000-000000000911'
const activityId = '00000000-0000-0000-0000-000000000912'

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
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

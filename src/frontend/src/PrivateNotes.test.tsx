import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PrivateNotesPage } from './PrivateNotes'
import { serverStateCache } from './serverStateCache'

const userId = '00000000-0000-0000-0000-000000000901'
const firstNoteId = '00000000-0000-0000-0000-000000000902'
const secondNoteId = '00000000-0000-0000-0000-000000000903'

function note(id: string, text: string) {
  return {
    id,
    customerId: null,
    text,
    audio: null,
    createdAtUtc: '2026-10-23T10:00:00Z',
    updatedAtUtc: '2026-10-23T10:00:00Z',
  }
}

function noteForCustomer(id: string, customerId: string | null, text = 'Private note') {
  return { ...note(id, text), customerId }
}

function renderNotes() {
  return render(
    <PrivateNotesPage
      currentUserId={userId}
      readProblem={async response => `Request failed (${response.status}).`}
      onEditingChange={vi.fn()}
      onOperationPendingChange={vi.fn()}
      onCreationLockChange={vi.fn()}
    />,
  )
}

afterEach(() => {
  cleanup()
  serverStateCache.clear()
  vi.useRealTimers()
  vi.restoreAllMocks()
})

describe('PrivateNotesPage', () => {
  it('debounces private note list searches by 300 milliseconds', async () => {
    vi.useFakeTimers()
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) {
        requests.push(path)
        return new Response(JSON.stringify({ items: [note(firstNoteId, 'Private note')], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    expect(requests).toHaveLength(1)
    const search = screen.getByRole('textbox', { name: 'Search private notes' })
    fireEvent.change(search, { target: { value: 'alpha' } })
    fireEvent.change(search, { target: { value: 'alpha beta' } })
    expect(requests).toHaveLength(1)

    await act(async () => { vi.advanceTimersByTime(299) })
    expect(requests).toHaveLength(1)
    await act(async () => { vi.advanceTimersByTime(1); await Promise.resolve() })

    expect(requests).toHaveLength(2)
    expect(new URL(requests[1], 'http://localhost').searchParams.get('q')).toBe('alpha beta')
  })

  it('reuses an owner-scoped list cache when navigating away and back', async () => {
    const first = note(firstNoteId, 'Private first note')
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) {
        return new Response(JSON.stringify({ items: [first], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    const view = renderNotes()
    expect(await screen.findByText('Private first note')).toBeInTheDocument()
    view.unmount()
    renderNotes()

    expect(screen.getByText('Private first note')).toBeInTheDocument()
    expect(fetchMock.mock.calls.filter(([input]) => String(input).startsWith('/api/v1/private-notes?'))).toHaveLength(1)
  })

  it('does not let a late detail response overwrite the currently edited note', async () => {
    const first = note(firstNoteId, 'First list text')
    const second = note(secondNoteId, 'Second list text')
    const detailResolvers = new Map<string, (response: Response) => void>()
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) {
        return new Response(JSON.stringify({ items: [first, second], page: 1, pageSize: 25, total: 2 }), { status: 200 })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      const detail = path.match(/^\/api\/v1\/private-notes\/([^/?]+)$/)
      if (detail) return new Promise<Response>(resolve => detailResolvers.set(detail[1], resolve))
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('First list text')
    const editButtons = screen.getAllByRole('button', { name: 'Edit note' })
    await fireEvent.click(editButtons[0])
    await waitFor(() => expect(detailResolvers.has(firstNoteId)).toBe(true))
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }))

    await screen.findByText('Second list text')
    await fireEvent.click(screen.getAllByRole('button', { name: 'Edit note' })[1])
    await waitFor(() => expect(detailResolvers.has(secondNoteId)).toBe(true))
    detailResolvers.get(secondNoteId)!(new Response(JSON.stringify(note(secondNoteId, 'Second detail text')), { status: 200, headers: { ETag: '"second"' } }))
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Private note text' })).toHaveValue('Second detail text'))

    detailResolvers.get(firstNoteId)!(new Response(JSON.stringify(note(firstNoteId, 'Stale first detail')), { status: 200, headers: { ETag: '"first"' } }))
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Private note text' })).toHaveValue('Second detail text'))
  })

  it('searches customers server-side and sends the selected association when editing', async () => {
    const customerA = '00000000-0000-0000-0000-000000000910'
    const customerB = '00000000-0000-0000-0000-000000000911'
    const existing = noteForCustomer(firstNoteId, customerA, 'Associated note')
    let patchBody: Record<string, unknown> | undefined
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === `/api/v1/customers/${customerA}`) return new Response(JSON.stringify({ id: customerA, legalName: 'Acme customer' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) {
        const url = new URL(path, 'http://localhost')
        if (url.searchParams.get('q') === 'Beta') return new Response(JSON.stringify({ items: [{ id: customerB, legalName: 'Beta customer' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
        return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      }
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        patchBody = JSON.parse(String(init?.body)) as Record<string, unknown>
        return new Response(JSON.stringify(noteForCustomer(firstNoteId, customerB, 'Associated note')), { status: 200, headers: { ETag: '"note-2"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Associated note')
    expect(await screen.findByText('Customer: Acme customer')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    expect(screen.getByRole('dialog')).toHaveClass('entity-form-dialog-lg', 'private-note-dialog')
    const customerInput = await screen.findByRole('combobox', { name: 'Private note customer' })
    const fieldset = screen.getByRole('dialog').querySelector('fieldset')
    expect(fieldset?.children[0]).toHaveClass('searchable-select')
    expect(fieldset?.children[1]).toContainElement(screen.getByRole('textbox', { name: 'Private note text' }))
    fireEvent.click(customerInput)
    expect(screen.getByRole('listbox', { name: 'Private note customer options' })).toBeInTheDocument()
    fireEvent.change(customerInput, { target: { value: 'Beta' } })
    await waitFor(() => expect(fetchMock.mock.calls.some(([request]) => String(request).includes('q=Beta'))).toBe(true))
    fireEvent.click(await screen.findByRole('option', { name: 'Beta customer' }))
    fireEvent.click(screen.getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(patchBody).toEqual({ text: 'Associated note', customerId: customerB }))
  })
})

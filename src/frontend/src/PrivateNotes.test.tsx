import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PrivateNotesPage } from './PrivateNotes'
import { LanguageSelector, LocalizationProvider } from './localization'
import { cacheContextKey, queryKey, serverStateCache } from './serverStateCache'
import { enqueueOfflineAudio } from './offlineAudioQueue'
import { MemoryIndexedDbFactory } from './offlineAudioQueue.testSupport'

const userId = '00000000-0000-0000-0000-000000000901'
const firstNoteId = '00000000-0000-0000-0000-000000000902'
const secondNoteId = '00000000-0000-0000-0000-000000000903'
let restoreRoute: (() => void) | null = null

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

function audioClip(id: string, name: string, contentType = 'audio/wav', byteLength = 100, durationSeconds = 1) {
  return { id, originalFileName: name, contentType, byteLength, durationSeconds, createdAtUtc: '2026-10-23T10:00:00Z' }
}

function multiClipNote(id = firstNoteId, text = 'Multiple audio note') {
  return { ...note(id, text), audioClips: [audioClip(`${id}-clip-1`, 'first.wav'), audioClip(`${id}-clip-2`, 'second.wav', 'audio/webm', 200, 2)] }
}

function threeClipNote(id = firstNoteId) {
  const existing = multiClipNote(id, 'Three audio note')
  return { ...existing, audioClips: [...existing.audioClips, audioClip(`${id}-clip-3`, 'third.wav', 'audio/mpeg', 300, 3)] }
}

function renderNotes(currentUserId = userId) {
  return render(
    <PrivateNotesPage
      currentUserId={currentUserId}
      readProblem={async response => `Request failed (${response.status}).`}
      onEditingChange={vi.fn()}
      onOperationPendingChange={vi.fn()}
      onCreationLockChange={vi.fn()}
    />,
  )
}

function renderSpanishNotes(currentUserId = userId) {
  window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
  return render(
    <LocalizationProvider>
      <PrivateNotesPage
        currentUserId={currentUserId}
        readProblem={async response => `Request failed (${response.status}).`}
        onEditingChange={vi.fn()}
        onOperationPendingChange={vi.fn()}
        onCreationLockChange={vi.fn()}
      />
    </LocalizationProvider>,
  )
}

beforeEach(() => vi.stubGlobal('indexedDB', new MemoryIndexedDbFactory()))

afterEach(() => {
  cleanup()
  restoreRoute?.()
  restoreRoute = null
  serverStateCache.clear()
  window.localStorage.removeItem('dictatia.preferredLanguage')
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('PrivateNotesPage', () => {
  it('localizes the private note save action in Spanish', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderSpanishNotes()
    await screen.findByText('No se encontraron notas privadas.')
    fireEvent.click(screen.getByRole('button', { name: 'Nueva nota privada' }))

    const dialog = await screen.findByRole('dialog', { name: 'Nueva nota privada' })
    expect(within(dialog).getByRole('button', { name: 'Guardar nota' })).toBeInTheDocument()
  })

  it('consumes the Home recording shortcut by opening the existing note form once', async () => {
    const originalUrl = window.location.pathname + window.location.search
    restoreRoute = () => window.history.replaceState({}, '', originalUrl || '/')
    window.history.replaceState({}, '', '/private-notes?new=record')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      throw new Error('Unexpected request: ' + path)
    })

    renderNotes()

    expect(await screen.findByRole('dialog', { name: 'New private note' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Start recording' })).toBeInTheDocument()
    expect(window.location.search).toBe('')
    restoreRoute()
    restoreRoute = null
  })

  it('starts microphone capture directly from the Home recording shortcut and keeps the stop control available', async () => {
    const originalUrl = window.location.pathname + window.location.search
    restoreRoute = () => window.history.replaceState({}, '', originalUrl || '/')
    window.history.replaceState({}, '', '/private-notes?new=record&start=recording')
    const track = { stop: vi.fn(), onended: null as (() => void) | null }
    const stream = { getTracks: () => [track] } as unknown as MediaStream
    const getUserMedia = vi.fn(async () => stream)
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia } })
    class FakeMediaRecorder {
      static isTypeSupported = vi.fn(() => true)
      state = 'inactive'
      mimeType = 'audio/webm;codecs=opus'
      ondataavailable: ((event: { data: Blob }) => void) | null = null
      onstop: (() => void) | null = null
      constructor(_stream: MediaStream) {}
      start = vi.fn(() => { this.state = 'recording' })
      stop = vi.fn(() => {
        this.ondataavailable?.({ data: new Blob(['fictional recording'], { type: 'audio/webm' }) })
        this.state = 'inactive'
        this.onstop?.()
      })
    }
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      throw new Error('Unexpected request: ' + path)
    })

    renderNotes()

    expect(await screen.findByRole('dialog', { name: 'New private note' })).toBeInTheDocument()
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledWith({ audio: true }))
    expect(await screen.findByRole('button', { name: 'Stop recording' })).toBeInTheDocument()
    expect(window.location.search).toBe('')
  })

  it('keeps an offline microphone recording across reconnect, account switches and an ambiguous retry', async () => {
    const ownerB = '00000000-0000-0000-0000-000000000999'
    const originalMediaDevices = navigator.mediaDevices
    const originalOnline = navigator.onLine
    const track = { stop: vi.fn(), onended: null as (() => void) | null }
    const stream = { getTracks: () => [track] } as unknown as MediaStream
    class FakeMediaRecorder {
      static isTypeSupported = vi.fn(() => true)
      state = 'inactive'
      mimeType = 'audio/webm;codecs=opus'
      ondataavailable: ((event: { data: Blob }) => void) | null = null
      onstop: (() => void) | null = null
      constructor(_stream: MediaStream) {}
      start = vi.fn(() => { this.state = 'recording' })
      stop = vi.fn(() => {
        this.ondataavailable?.({ data: new Blob(['fictional recording'], { type: 'audio/webm' }) })
        this.state = 'inactive'
        this.onstop?.()
      })
    }
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn(async () => stream) } })
    Object.defineProperty(navigator, 'onLine', { configurable: true, value: false })
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:offline-capture')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined)
    const fetchMock = vi.spyOn(globalThis, 'fetch')
    const createdNote = { ...note('00000000-0000-0000-0000-000000000999', ''), text: null, audioClips: [audioClip('offline-clip', 'recording.webm', 'audio/webm', 19, 1)] }
    let currentIdentity = userId
    let serverCreated = false
    const uploadKeys: string[] = []
    const uploadedBodies: FormData[] = []
    fetchMock.mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? 'GET'
      if (path.startsWith('/api/v1/private-notes?')) return Response.json({ items: serverCreated && currentIdentity === userId ? [createdNote] : [], page: 1, pageSize: 25, total: serverCreated && currentIdentity === userId ? 1 : 0 })
      if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      if (path === '/api/v1/auth/csrf') return Response.json({ token: 'fictional-csrf' })
      if (path === '/api/v1/private-notes' && method === 'POST') {
        uploadKeys.push(new Headers(init?.headers).get('Idempotency-Key') ?? '')
        uploadedBodies.push(init?.body as FormData)
        if (!serverCreated) {
          serverCreated = true
          throw new TypeError('Simulated timeout after the server accepted the recording')
        }
        return Response.json(createdNote, { status: 200 })
      }
      throw new Error(`Unexpected request: ${path} ${method}`)
    })

    try {
      const view = renderNotes()
      await screen.findByText('No private notes found.')
      fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
      fireEvent.click(screen.getByRole('button', { name: 'Start recording' }))
      await act(async () => { await Promise.resolve(); await Promise.resolve() })
      fireEvent.click(screen.getByRole('button', { name: 'Stop recording' }))
      await screen.findAllByText(/Recording saved in this browser/)
      expect(uploadedBodies).toHaveLength(0)
      fireEvent.click(screen.getByRole('button', { name: 'Cancel' }))
      await screen.findByText('recording.webm')
      expect(screen.getByRole('button', { name: 'Upload when online' })).toBeDisabled()

      Object.defineProperty(navigator, 'onLine', { configurable: true, value: true })
      window.dispatchEvent(new Event('online'))
      await waitFor(() => expect(screen.getByRole('button', { name: 'Upload when online' })).toBeEnabled())
      fireEvent.click(screen.getByRole('button', { name: 'Upload when online' }))
      await screen.findByText(/Upload was not confirmed/)
      expect(screen.getByText(/outcome is uncertain/)).toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Retry upload' })).toBeEnabled()
      expect(uploadedBodies[0]?.get('audio')).toBeInstanceOf(Blob)
      expect(uploadedBodies[0]?.get('recordedAtUtc')).toEqual(expect.any(String))
      expect(uploadedBodies[0]?.has('text')).toBe(false)
      expect(uploadedBodies[0]?.has('customerId')).toBe(false)

      currentIdentity = ownerB
      view.rerender(<PrivateNotesPage currentUserId={ownerB} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} onOperationPendingChange={vi.fn()} onCreationLockChange={vi.fn()} />)
      await waitFor(() => expect(screen.queryByText('recording.webm')).not.toBeInTheDocument())
      currentIdentity = userId
      view.rerender(<PrivateNotesPage currentUserId={userId} readProblem={async response => `Request failed (${response.status}).`} onEditingChange={vi.fn()} onOperationPendingChange={vi.fn()} onCreationLockChange={vi.fn()} />)
      await screen.findByRole('button', { name: 'Retry upload' })

      const stableKey = uploadKeys[0]
      fireEvent.click(screen.getByRole('button', { name: 'Retry upload' }))
      await screen.findAllByText(/device-only copy was removed after server confirmation/)
      await screen.findByLabelText('Private note audio')
      expect(uploadKeys).toHaveLength(2)
      expect(uploadKeys[1]).toBe(stableKey)
      expect(uploadedBodies[1]?.get('audio')).toBeInstanceOf(Blob)
      expect(screen.queryByRole('button', { name: 'Delete from this device' })).not.toBeInTheDocument()
    } finally {
      Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: originalMediaDevices })
      Object.defineProperty(navigator, 'onLine', { configurable: true, value: originalOnline })
    }
  })

  it('lets the owner delete a queued recording after explicit confirmation', async () => {
    const blob = new Blob(['fictional audio'], { type: 'audio/webm' })
    await enqueueOfflineAudio({
      id: 'local-delete-test',
      ownerId: userId,
      blob,
      originalFileName: 'delete-me.webm',
      contentType: blob.type,
      byteLength: blob.size,
      durationSeconds: 2,
      capturedAtUtc: '2026-11-15T10:00:00.000Z',
      idempotencyKey: 'stable-delete-test-key',
    })
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return Response.json({ items: [], page: 1, pageSize: 25, total: 0 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('delete-me.webm')
    fireEvent.click(screen.getByRole('button', { name: 'Delete from this device' }))
    fireEvent.click(screen.getByRole('button', { name: 'Delete from device' }))
    await waitFor(() => expect(screen.queryByText('delete-me.webm')).not.toBeInTheDocument())
  })

  it('localizes a device storage error again after the language changes', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    const factory = new MemoryIndexedDbFactory()
    vi.stubGlobal('indexedDB', factory)
    const blob = new Blob(['fictional audio'], { type: 'audio/webm' })
    await enqueueOfflineAudio({
      id: 'quota-recording', ownerId: userId, blob, originalFileName: 'fictional.webm',
      contentType: blob.type, byteLength: blob.size, durationSeconds: 2,
      capturedAtUtc: '2026-11-15T10:00:00.000Z', idempotencyKey: 'quota-recording-key',
    })
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json({ items: [], page: 1, pageSize: 25, total: 0 }))
    render(<LocalizationProvider><LanguageSelector /><PrivateNotesPage currentUserId={userId}
      readProblem={async () => 'Request failed.'} onEditingChange={vi.fn()} onOperationPendingChange={vi.fn()} onCreationLockChange={vi.fn()} />
    </LocalizationProvider>)

    await screen.findByText('fictional.webm')
    fireEvent.click(screen.getByRole('button', { name: 'Delete from this device' }))
    factory.failNextWrite = true
    fireEvent.click(screen.getByRole('button', { name: 'Delete from device' }))
    expect(await screen.findByText(/Browser storage is full/)).toHaveAttribute('role', 'alert')
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(screen.getByText(/El almacenamiento del navegador está lleno/)).toHaveAttribute('role', 'alert')
    expect(screen.getByText('fictional.webm')).toBeInTheDocument()
  })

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

  it('refreshes the note list after cancelling an edit loaded from a newer server version', async () => {
    const initial = note(firstNoteId, 'Old list text')
    const latest = note(firstNoteId, 'Latest persisted text')
    let listReads = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) {
        listReads += 1
        return new Response(JSON.stringify({ items: [listReads === 1 ? initial : latest], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      }
      if (path === `/api/v1/private-notes/${firstNoteId}`) return new Response(JSON.stringify(latest), { status: 200, headers: { ETag: '"latest"' } })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Old list text')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: 'Private note text' })).toHaveValue('Latest persisted text'))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }))

    await waitFor(() => expect(screen.getByText('Latest persisted text')).toBeInTheDocument())
    expect(screen.queryByText('Old list text')).not.toBeInTheDocument()
    expect(listReads).toBe(2)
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

  it('keeps the optional Customer input empty while clearing an edit search', async () => {
    const existing = note(firstNoteId, 'Unassociated note')
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path.startsWith('/api/v1/customers?')) {
        const url = new URL(path, 'http://localhost')
        return new Response(JSON.stringify({ items: url.searchParams.get('q') ? [{ id: 'customer-1', legalName: 'Acme customer' }] : [], page: 1, pageSize: 25, total: url.searchParams.get('q') ? 1 : 0 }), { status: 200 })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Unassociated note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const customerInput = await screen.findByRole('combobox', { name: 'Private note customer' })
    expect(customerInput).toHaveValue('')

    fireEvent.click(customerInput)
    fireEvent.change(customerInput, { target: { value: 'Acme' } })
    await waitFor(() => expect(fetchMock.mock.calls.some(([request]) => String(request).includes('q=Acme'))).toBe(true))
    fireEvent.change(customerInput, { target: { value: '' } })
    fireEvent.keyDown(customerInput, { key: 'Backspace' })
    fireEvent.keyDown(customerInput, { key: 'Backspace' })

    expect(customerInput).toHaveValue('')
    expect(customerInput).not.toHaveValue('No customer')
  })

  it('uploads an approved audio file as multipart content without caching its bytes', async () => {
    const uploaded = { ...note(firstNoteId, 'Audio note'), audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    let uploadedBody: FormData | undefined
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [uploaded], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === '/api/v1/private-notes' && method === 'POST') {
        uploadedBody = init?.body as FormData
        return new Response(JSON.stringify(uploaded), { status: 201, headers: { ETag: '"audio-note"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Audio note')
    fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
    const file = new File([new Uint8Array([1, 2, 3])], 'recording.wav', { type: 'audio/wav' })
    fireEvent.change(screen.getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Audio note' } })
    fireEvent.change(screen.getByLabelText('Upload private note audio'), { target: { files: [file] } })
    fireEvent.click(screen.getByRole('button', { name: 'Save note' }))

    await waitFor(() => expect(uploadedBody).toBeInstanceOf(FormData))
    expect(uploadedBody?.get('audio')).toBeInstanceOf(File)
    const cached = serverStateCache.getState<{ items: typeof uploaded[] }>(queryKey(cacheContextKey(userId, 'private-notes'), 'private-notes:list', { page: 1, pageSize: 25, q: '' }))
    expect(cached.data?.items[0].audio?.contentType).toBe('audio/wav')
  })

  it('opens the audio format selector and prevents duplicate MP3 requests while converting', async () => {
    const uploaded = { ...note(firstNoteId, 'Downloadable note'), audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    let resolveDownload: ((response: Response) => void) | undefined
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [uploaded], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path.includes(`/private-notes/${firstNoteId}/audio?format=mp3`)) return new Promise<Response>(resolve => { resolveDownload = resolve })
      if (path.includes(`/private-notes/${firstNoteId}/audio?format=original`)) return new Response(new Uint8Array([4, 5, 6]), { status: 200, headers: { 'Content-Type': 'audio/wav' } })
      throw new Error(`Unexpected request: ${path}`)
    })
    const createObjectUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:private-note')
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined)

    renderNotes()
    await screen.findByText('Downloadable note')
    fireEvent.click(screen.getByRole('button', { name: 'Download audio' }))
    expect(screen.getByRole('dialog', { name: 'Download audio' })).toHaveTextContent('Original format: audio/wav')
    fireEvent.click(screen.getByRole('button', { name: 'MP3' }))
    expect(screen.getByRole('button', { name: 'Converting to MP3…' })).toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Converting to MP3…' }))
    expect(fetchMock.mock.calls.filter(([input]) => String(input).includes('format=mp3'))).toHaveLength(1)

    resolveDownload?.(new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'Content-Type': 'audio/mpeg' } }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Download audio' })).not.toBeInTheDocument())
    expect(createObjectUrl).toHaveBeenCalled()
    expect(click).toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Download audio' }))
    fireEvent.click(screen.getByRole('button', { name: 'Original audio' }))
    await waitFor(() => expect(fetchMock.mock.calls.some(([input]) => String(input).includes('format=original'))).toBe(true))
  })

  it('rejects an unsupported audio filename before sending it', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('No private notes found.')
    fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
    fireEvent.change(screen.getByLabelText('Upload private note audio'), {
      target: { files: [new File([new Uint8Array([1])], 'recording.txt', { type: 'text/plain' })] },
    })
    expect(screen.getByRole('alert')).toHaveTextContent('Unsupported audio format')
  })

  it('accepts a .weba WebM upload and preserves the server-supported MIME type', async () => {
    const uploaded = { ...note(firstNoteId, 'WebA note'), audio: { contentType: 'audio/webm', byteLength: 100, durationSeconds: 1 } }
    let uploadedBody: FormData | undefined
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === '/api/v1/private-notes' && method === 'POST') {
        uploadedBody = init?.body as FormData
        return new Response(JSON.stringify(uploaded), { status: 201, headers: { ETag: '"weba-note"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('No private notes found.')
    fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
    const file = new File([new Uint8Array([1, 2, 3])], 'recording.weba', { type: 'audio/webm;codecs=opus' })
    fireEvent.change(screen.getByLabelText('Upload private note audio'), { target: { files: [file] } })
    fireEvent.click(screen.getByRole('button', { name: 'Save note' }))

    await waitFor(() => expect(uploadedBody).toBeInstanceOf(FormData))
    expect(uploadedBody?.get('audio')).toBeInstanceOf(File)
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('accumulates pending uploads and lets the user discard one clip independently', async () => {
    const createObjectUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValueOnce('blob:first-audio').mockReturnValueOnce('blob:replacement')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('No private notes found.')
    fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
    const formFields = document.querySelector('.private-note-form-fields')
    expect(formFields).not.toBeNull()
    expect(formFields?.querySelector('textarea[aria-label="Private note text"]')).toBeInTheDocument()
    expect(formFields?.querySelector('.private-note-audio-controls')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Add audio clips' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: /Pending audio clips/ })).not.toBeInTheDocument()
    const upload = screen.getByLabelText('Upload private note audio')
    const first = new File([new Uint8Array([1, 2, 3])], 'first.wav', { type: 'audio/wav' })
    const replacement = new File([new Uint8Array([4, 5, 6])], 'replacement.wav', { type: 'audio/wav' })

    fireEvent.change(upload, { target: { files: [first] } })
    expect(screen.getByRole('heading', { name: 'Pending audio clips (1)' })).toBeInTheDocument()
    expect(upload).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
    expect(screen.getByLabelText('Audio preview')).toHaveAttribute('src', 'blob:first-audio')

    // A second selection is appended to the same local draft.
    fireEvent.change(upload, { target: { files: [replacement] } })
    expect(screen.getByRole('heading', { name: 'Pending audio clips (2)' })).toBeInTheDocument()
    expect(screen.getByLabelText('Audio preview 1')).toHaveAttribute('src', 'blob:first-audio')
    expect(screen.getByLabelText('Audio preview 2')).toHaveAttribute('src', 'blob:replacement')

    fireEvent.click(screen.getByRole('button', { name: 'Discard clip 1' }))
    expect(screen.queryByLabelText('Audio preview 1')).not.toBeInTheDocument()
    expect(screen.getByLabelText('Audio preview')).toHaveAttribute('src', 'blob:replacement')
    expect(upload).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
    expect(screen.getByRole('heading', { name: 'Pending audio clips (1)' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Discard audio' }))
    expect(screen.queryByRole('heading', { name: /Pending audio clips/ })).not.toBeInTheDocument()
    expect(createObjectUrl).toHaveBeenCalledTimes(2)
  })

  it('keeps pending edit audio rules and preserves text and customer when discarding it', async () => {
    const customerId = '00000000-0000-0000-0000-000000000920'
    const existing = noteForCustomer(firstNoteId, customerId, 'Original note')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify({ id: customerId, legalName: 'Acme customer' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme customer' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Original note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    await screen.findByDisplayValue('Original note')
    const customer = await screen.findByRole('combobox', { name: 'Private note customer' })
    await waitFor(() => expect(customer).toHaveValue('Acme customer'))
    fireEvent.change(screen.getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Edited note' } })
    fireEvent.change(screen.getByLabelText('Upload private note audio'), { target: { files: [new File([new Uint8Array([1])], 'pending.wav', { type: 'audio/wav' })] } })

    expect(screen.getByLabelText('Upload private note audio')).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Discard audio' }))

    expect(screen.getByRole('textbox', { name: 'Private note text' })).toHaveValue('Edited note')
    expect(customer).toHaveValue('Acme customer')
    expect(screen.getByLabelText('Upload private note audio')).not.toBeDisabled()
    expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
  })

  it('defers persisted audio deletion until the note is saved', async () => {
    const existing = { ...note(firstNoteId, 'Persisted audio'), audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    const withoutAudio = { ...existing, audio: null }
    let patchBody: Record<string, unknown> | undefined
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      requests.push(`${method} ${path}`)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [withoutAudio], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        patchBody = JSON.parse(String(init?.body)) as Record<string, unknown>
        return new Response(JSON.stringify(withoutAudio), { status: 200, headers: { ETag: '"note-2"' } })
      }
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Persisted audio')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    await screen.findByLabelText('Saved private note audio')
    const dialog = screen.getByRole('dialog', { name: 'Edit private note' })
    expect(within(dialog).getByLabelText('Upload private note audio')).toBeDisabled()
    expect(within(dialog).getByRole('button', { name: 'Start recording' })).toBeDisabled()
    expect(within(dialog).getByRole('button', { name: 'Download audio' })).toBeInTheDocument()

    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    expect(screen.getByRole('status')).toHaveTextContent('Audio will be deleted when you save.')
    expect(requests.some(request => request.includes('DELETE'))).toBe(false)
    expect(within(dialog).getByRole('button', { name: 'Undo removal' })).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Upload private note audio')).toBeDisabled()

    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo removal' }))
    expect(within(dialog).getByRole('button', { name: 'Delete audio' })).toBeInTheDocument()
    expect(screen.queryByText('Audio will be deleted when you save.')).not.toBeInTheDocument()

    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(patchBody).toEqual({ text: 'Persisted audio', customerId: null, removeAudio: true }))
    expect(requests.filter(request => request.includes('PATCH'))).toHaveLength(1)
    expect(requests.some(request => request.includes('DELETE'))).toBe(false)
  })

  it('discards pending audio deletion on cancel and keeps the persisted attachment', async () => {
    const existing = { ...note(firstNoteId, 'Cancelled deletion'), audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      requests.push(`${method} ${path}`)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Cancelled deletion')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }))

    const discardDialog = await screen.findByRole('dialog', { name: 'Discard unsaved private note changes?' })
    fireEvent.click(within(discardDialog).getByRole('button', { name: 'Discard changes' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Edit private note' })).not.toBeInTheDocument())

    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const reopened = await screen.findByRole('dialog', { name: 'Edit private note' })
    expect(within(reopened).getByLabelText('Saved private note audio')).toBeInTheDocument()
    expect(within(reopened).getByRole('button', { name: 'Delete audio' })).toBeInTheDocument()
    expect(requests.some(request => request.includes('DELETE'))).toBe(false)
  })

  it('saves text and deferred audio removal together for an audio-only note', async () => {
    const existing = { ...note(firstNoteId, ''), text: null, audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    const withoutAudio = { ...existing, text: 'Text added', audio: null }
    let patchBody: Record<string, unknown> | undefined
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        patchBody = JSON.parse(String(init?.body)) as Record<string, unknown>
        return new Response(JSON.stringify(withoutAudio), { status: 200, headers: { ETag: '"note-2"' } })
      }
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    fireEvent.click(await screen.findByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Text added' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))

    await waitFor(() => expect(patchBody).toEqual({ text: 'Text added', customerId: null, removeAudio: true }))
  })

  it('preserves persisted audio and the pending deletion when the combined save fails', async () => {
    const existing = { ...note(firstNoteId, 'Protected audio'), audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') return new Response('{}', { status: 412 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Protected audio')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    await screen.findByLabelText('Saved private note audio')
    const dialog = screen.getByRole('dialog', { name: 'Edit private note' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('This note has changed'))
    expect(screen.getByRole('alert')).toHaveTextContent("This note was updated in another tab or session after you opened it. Your changes haven't been saved.")
    expect(screen.getByRole('alert')).toHaveTextContent('Your draft is still open. Reloading the latest version will discard pending changes.')
    expect(within(dialog).getByLabelText('Saved private note audio')).toBeInTheDocument()
    expect(within(dialog).getByLabelText('Upload private note audio')).toBeDisabled()
    expect(within(dialog).getByRole('button', { name: 'Start recording' })).toBeDisabled()
    expect(within(dialog).getByRole('button', { name: 'Undo removal' })).toBeInTheDocument()
  })

  it('preserves the complete draft and blocks stale retries after a concurrency conflict', async () => {
    const customerId = '00000000-0000-0000-0000-000000000922'
    const existing = { ...multiClipNote(), customerId }
    const revokeObjectUrl = vi.spyOn(URL, 'revokeObjectURL')
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:pending-conflict')
    const pending = new File([new Uint8Array([1, 2])], 'pending.wav', { type: 'audio/wav' })
    let patchCalls = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify({ id: customerId, legalName: 'Acme customer' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme customer' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') { patchCalls += 1; return new Response('{}', { status: 412 }) }
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    await waitFor(() => expect(within(dialog).getByRole('combobox', { name: 'Private note customer' })).toHaveValue('Acme customer'))
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Pending text' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete clip 2' }))
    fireEvent.change(within(dialog).getByLabelText('Upload private note audio'), { target: { files: [pending] } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))

    const alert = await within(dialog).findByRole('alert')
    expect(alert).toHaveClass('private-note-concurrency-popup')
    expect(alert.closest('form')).toBeNull()
    expect(alert).toHaveTextContent('This note has changed')
    expect(alert).toHaveTextContent("This note was updated in another tab or session after you opened it. Your changes haven't been saved.")
    expect(within(dialog).getByRole('textbox', { name: 'Private note text' })).toHaveValue('Pending text')
    expect(within(dialog).getByRole('combobox', { name: 'Private note customer' })).toHaveValue('Acme customer')
    expect(within(dialog).getByText('pending.wav')).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Undo clip 2 removal' })).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Save note' })).toBeDisabled()
    expect(patchCalls).toBe(1)
    expect(revokeObjectUrl).not.toHaveBeenCalled()

    fireEvent.click(within(alert).getByRole('button', { name: 'Cancel' }))
    const discardDialog = await screen.findByRole('dialog', { name: 'Discard unsaved private note changes?' })
    fireEvent.click(within(discardDialog).getByRole('button', { name: 'Cancel' }))
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Save note' })).toBeDisabled()
  })

  it('reloads the latest version directly from the conflict popup and updates the ETag', async () => {
    const existing = multiClipNote()
    const latest = { ...existing, text: 'Latest server text', audioClips: [...existing.audioClips, audioClip(`${firstNoteId}-clip-3`, 'latest.wav')] }
    const revokeObjectUrl = vi.spyOn(URL, 'revokeObjectURL')
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:pending-reload')
    const pending = new File([new Uint8Array([3, 4])], 'pending.wav', { type: 'audio/wav' })
    let detailReads = 0
    let patchCalls = 0
    let saveHeaders: HeadersInit | undefined
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') {
        detailReads += 1
        return new Response(JSON.stringify(detailReads === 1 ? existing : latest), { status: 200, headers: { ETag: detailReads === 1 ? '"note-1"' : '"note-2"' } })
      }
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        patchCalls += 1
        saveHeaders = init?.headers
        return patchCalls === 1 ? new Response('{}', { status: 412 }) : new Response(JSON.stringify(latest), { status: 200, headers: { ETag: '"note-3"' } })
      }
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Pending text' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete clip 1' }))
    fireEvent.change(within(dialog).getByLabelText('Upload private note audio'), { target: { files: [pending] } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await within(dialog).findByRole('alert')

    const alert = await within(dialog).findByRole('alert')
    expect(within(alert).getByRole('button', { name: 'Reload latest version' })).toBeInTheDocument()
    expect(within(alert).getByRole('button', { name: 'Cancel' })).toBeInTheDocument()
    fireEvent.click(within(alert).getByRole('button', { name: 'Reload latest version' }))
    expect(screen.queryByRole('dialog', { name: 'Reload latest private note version?' })).not.toBeInTheDocument()
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: 'Private note text' })).toHaveValue('Latest server text'))
    expect(detailReads).toBe(2)
    expect(within(dialog).queryByText('pending.wav')).not.toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Delete clip 1' })).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Delete clip 3' })).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Save note' })).not.toBeDisabled()
    expect(revokeObjectUrl).toHaveBeenCalledWith('blob:pending-reload')

    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Saved latest edit' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(saveHeaders).toMatchObject({ 'If-Match': '"note-2"' }))
  })

  it('prevents saving removal of the only persisted audio without text', async () => {
    const customerId = '00000000-0000-0000-0000-000000000921'
    const existing = { ...noteForCustomer(firstNoteId, customerId, ''), text: null, audio: { contentType: 'audio/wav', byteLength: 100, durationSeconds: 1 } }
    const requests: Array<{ path: string; method: string }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      requests.push({ path, method })
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify({ id: customerId, legalName: 'Acme customer' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ id: customerId, legalName: 'Acme customer' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Customer: Acme customer')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    await screen.findByLabelText('Saved private note audio')
    const dialog = screen.getByRole('dialog', { name: 'Edit private note' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete audio' }))
    expect(within(dialog).getByRole('status')).toHaveTextContent('Audio will be deleted when you save.')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Text or audio is required.'))
    expect(requests.some(request => request.method === 'DELETE')).toBe(false)
    expect(requests.some(request => request.method === 'PATCH')).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo removal' }))
    expect(within(dialog).getByRole('button', { name: 'Delete audio' })).toBeInTheDocument()
  })

  it('reports microphone permission denial without creating a recording', async () => {
    const originalMediaDevices = navigator.mediaDevices
    const getUserMedia = vi.fn(async () => { throw new DOMException('Permission denied', 'NotAllowedError') })
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia } })
    vi.stubGlobal('MediaRecorder', class FakeMediaRecorder {})
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    try {
      renderNotes()
      await screen.findByText('No private notes found.')
      fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
      fireEvent.click(screen.getByRole('button', { name: 'Start recording' }))
      await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Unable to start audio recording. Check microphone permissions and browser support.'))
      expect(getUserMedia).toHaveBeenCalledWith({ audio: true })
      expect(screen.queryByRole('button', { name: 'Stop recording' })).not.toBeInTheDocument()
    } finally {
      Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: originalMediaDevices })
    }
  })

  it('keeps manual upload available when microphone capture is unavailable', async () => {
    const originalMediaDevices = navigator.mediaDevices
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: undefined })
    vi.stubGlobal('MediaRecorder', undefined)
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    try {
      renderNotes()
      await screen.findByText('No private notes found.')
      fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
      fireEvent.click(screen.getByRole('button', { name: 'Start recording' }))
      expect(screen.getByRole('alert')).toHaveTextContent('Audio recording is not supported')
      expect(screen.getByLabelText('Upload private note audio')).toBeInTheDocument()
    } finally {
      Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: originalMediaDevices })
    }
  })

  it('shows a live recording indicator, uses the recording stream for the analyser and releases resources', async () => {
    const track = { stop: vi.fn(), onended: null as (() => void) | null }
    const stream = { getTracks: () => [track] } as unknown as MediaStream
    const frames: FrameRequestCallback[] = []
    const requestFrame = vi.spyOn(window, 'requestAnimationFrame').mockImplementation(callback => {
      frames.push(callback)
      return frames.length
    })
    vi.spyOn(window, 'cancelAnimationFrame').mockImplementation(() => undefined)
    const analyser = {
      fftSize: 0,
      smoothingTimeConstant: 0,
      connect: vi.fn(),
      disconnect: vi.fn(),
      getByteTimeDomainData: vi.fn((data: Uint8Array) => data.fill(128)),
    } as unknown as AnalyserNode
    const source = { connect: vi.fn(), disconnect: vi.fn() } as unknown as MediaStreamAudioSourceNode
    const closeContext = vi.fn(async () => undefined)
    class FakeAudioContext {
      state = 'running'
      createMediaStreamSource = vi.fn((received: MediaStream) => {
        expect(received).toBe(stream)
        return source
      })
      createAnalyser = vi.fn(() => analyser)
      close = closeContext
    }
    class FakeMediaRecorder {
      static isTypeSupported = vi.fn(() => true)
      state = 'inactive'
      mimeType = 'audio/webm;codecs=opus'
      ondataavailable: ((event: { data: Blob }) => void) | null = null
      onstop: (() => void) | null = null
      constructor(received: MediaStream) { expect(received).toBe(stream) }
      start = vi.fn(() => { this.state = 'recording' })
      stop = vi.fn(() => { this.state = 'inactive'; this.onstop?.() })
    }
    const originalAudioContext = (window as Window & { AudioContext?: unknown }).AudioContext
    const originalMediaDevices = navigator.mediaDevices
    Object.defineProperty(window, 'AudioContext', { configurable: true, value: FakeAudioContext })
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn(async () => stream) } })
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    try {
      renderNotes()
      await screen.findByText('No private notes found.')
      vi.useFakeTimers()
      fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
      fireEvent.click(screen.getByRole('button', { name: 'Start recording' }))
      await act(async () => { await Promise.resolve(); await Promise.resolve() })
      expect(screen.getByRole('status', { name: /Recording: 0 s elapsed/ })).toBeInTheDocument()
      const bars = Array.from(document.querySelectorAll<HTMLElement>('.recording-level-bar'))
      expect(bars).toHaveLength(12)
      frames.shift()?.(0)
      const quietHeight = (bars[0] as HTMLElement).style.height
      analyser.getByteTimeDomainData = vi.fn((data: Uint8Array) => data.fill(255))
      frames.shift()?.(0)
      const loudHeight = (bars[0] as HTMLElement).style.height
      expect(Number.parseInt(loudHeight)).toBeGreaterThan(Number.parseInt(quietHeight))
      await act(async () => { vi.advanceTimersByTime(1000) })
      expect(screen.getByRole('status', { name: /Recording: 1 s elapsed/ })).toBeInTheDocument()
      expect(screen.getByLabelText('Upload private note audio')).toBeDisabled()
      fireEvent.click(screen.getByRole('button', { name: 'Stop recording' }))
      await act(async () => { await Promise.resolve() })
      expect(screen.queryByRole('status', { name: /Recording/ })).not.toBeInTheDocument()
      expect(screen.getByLabelText('Upload private note audio')).not.toBeDisabled()
      expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
      expect(screen.getByRole('button', { name: 'Discard audio' })).toBeInTheDocument()
      fireEvent.click(screen.getByRole('button', { name: 'Discard audio' }))
      expect(screen.getByLabelText('Upload private note audio')).not.toBeDisabled()
      expect(screen.getByRole('button', { name: 'Start recording' })).not.toBeDisabled()
      expect(track.stop).toHaveBeenCalled()
      expect(closeContext).toHaveBeenCalled()
      expect(requestFrame).toHaveBeenCalled()
    } finally {
      Object.defineProperty(window, 'AudioContext', { configurable: true, value: originalAudioContext })
      Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: originalMediaDevices })
    }
  })

  it('renders every persisted clip and points playback at the nested clip endpoint', async () => {
    const existing = multiClipNote()
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    expect(screen.getByLabelText('Private note clip 1 audio')).toHaveAttribute('src', `/api/v1/private-notes/${firstNoteId}/audio-clips/${firstNoteId}-clip-1/audio`)
    expect(screen.getByLabelText('Private note clip 2 audio')).toHaveAttribute('src', `/api/v1/private-notes/${firstNoteId}/audio-clips/${firstNoteId}-clip-2/audio`)
    expect(screen.getByRole('button', { name: 'Download clip 1' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Download clip 2' })).toBeInTheDocument()
  })

  it('keeps all clip actions and the modal footer accessible with three persisted clips', async () => {
    const existing = threeClipNote()
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Three audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    expect(within(dialog).getAllByRole('button', { name: /Download clip/ })).toHaveLength(3)
    expect(within(dialog).getAllByRole('button', { name: /Delete clip/ })).toHaveLength(3)
    expect(dialog.querySelectorAll('.private-note-clip-actions')).toHaveLength(3)
    expect(dialog.querySelector('.entity-form-dialog-footer')).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Save note' })).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Cancel' })).toBeInTheDocument()
  })

  it('accumulates files and saves clip additions and removals in one multipart PATCH', async () => {
    const existing = multiClipNote()
    const saved = { ...existing, audioClips: [existing.audioClips[0], audioClip(`${firstNoteId}-clip-3`, 'third.wav')] }
    let patchBody: FormData | undefined
    let patchHeaders: HeadersInit | undefined
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        patchBody = init?.body as FormData
        patchHeaders = init?.headers
        return new Response(JSON.stringify(saved), { status: 200, headers: { ETag: '"note-2"' } })
      }
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    const formFields = dialog.querySelector('.private-note-form-fields')
    expect(formFields).not.toBeNull()
    expect(formFields?.querySelector('textarea[aria-label="Private note text"]')).toBeInTheDocument()
    expect(formFields?.querySelector('.persisted-audio-clips')).toBeInTheDocument()
    expect(dialog.querySelector('.private-note-form-actions')).toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete clip 2' }))
    const importedClip = new File([new Uint8Array([1, 2])], 'third.wav', { type: 'audio/wav', lastModified: Date.parse('2026-11-01T12:00:00Z') })
    fireEvent.change(within(dialog).getByLabelText('Upload private note audio'), { target: { files: [importedClip] } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))

    await waitFor(() => expect(patchBody).toBeInstanceOf(FormData))
    expect(JSON.parse(String(patchBody?.get('operations')))).toEqual({ text: 'Multiple audio note', customerId: null, removeClipIds: [`${firstNoteId}-clip-2`], recordedAtUtc: [null], fileLastModifiedAtUtc: [new Date(importedClip.lastModified).toISOString()] })
    expect(patchBody?.getAll('audio')).toHaveLength(1)
    expect(patchHeaders).toMatchObject({ 'X-CSRF-TOKEN': 'csrf-token', 'If-Match': '"note-1"' })
    expect((patchHeaders as Record<string, string>)['Idempotency-Key']).toBeTruthy()
  })

  it('cancels a multi-clip draft without writing and restores deferred removals', async () => {
    const existing = multiClipNote()
    const writes: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (method !== 'GET') writes.push(`${method} ${path}`)
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete clip 1' }))
    fireEvent.change(within(dialog).getByLabelText('Upload private note audio'), { target: { files: [new File([new Uint8Array([1])], 'pending.wav', { type: 'audio/wav' })] } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }))
    const discardDialog = await screen.findByRole('dialog', { name: 'Discard unsaved private note changes?' })
    fireEvent.click(within(discardDialog).getByRole('button', { name: 'Discard changes' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Edit private note' })).not.toBeInTheDocument())
    expect(writes).toHaveLength(0)

    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const reopened = await screen.findByRole('dialog', { name: 'Edit private note' })
    expect(within(reopened).getByRole('button', { name: 'Delete clip 1' })).toBeInTheDocument()
    expect(within(reopened).queryByText('pending.wav')).not.toBeInTheDocument()
  })

  it('rejects a file selection that exceeds the twelve-clip limit before saving', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [] }), { status: 200 })
      throw new Error(`Unexpected request: ${path}`)
    })

    renderNotes()
    await screen.findByText('No private notes found.')
    fireEvent.click(screen.getByRole('button', { name: 'New private note' }))
    const files = Array.from({ length: 13 }, (_, index) => new File([new Uint8Array([index])], `clip-${index}.wav`, { type: 'audio/wav' }))
    fireEvent.change(screen.getByLabelText('Upload private note audio'), { target: { files } })
    expect(screen.getByRole('alert')).toHaveTextContent('at most 12 audio clips')
    expect(screen.queryByText('clip-0.wav')).not.toBeInTheDocument()
  })

  it('keeps a multipart retry key stable and changes it after the draft changes', async () => {
    const existing = multiClipNote()
    const keys: string[] = []
    let attempts = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      const method = init?.method ?? (input instanceof Request ? input.method : 'GET')
      if (path.startsWith('/api/v1/private-notes?')) return new Response(JSON.stringify({ items: [existing], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'GET') return new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-1"' } })
      if (path === '/api/v1/customers?') return new Response(JSON.stringify({ items: [], page: 1, pageSize: 25, total: 0 }), { status: 200 })
      if (path === '/api/v1/auth/csrf') return new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 })
      if (path === `/api/v1/private-notes/${firstNoteId}` && method === 'PATCH') {
        keys.push(String((init?.headers as Record<string, string>)['Idempotency-Key']))
        attempts += 1
        return attempts <= 2 ? new Response('{}', { status: 422 }) : new Response(JSON.stringify(existing), { status: 200, headers: { ETag: '"note-2"' } })
      }
      throw new Error(`Unexpected request: ${method} ${path}`)
    })

    renderNotes()
    await screen.findByText('Multiple audio note')
    fireEvent.click(screen.getByRole('button', { name: 'Edit note' }))
    const dialog = await screen.findByRole('dialog', { name: 'Edit private note' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete clip 2' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(keys).toHaveLength(1))
    expect(screen.getByRole('alert')).toHaveTextContent('Request failed (422).')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(keys).toHaveLength(2))
    expect(keys[0]).toBe(keys[1])
    fireEvent.change(within(dialog).getByRole('textbox', { name: 'Private note text' }), { target: { value: 'Changed draft' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save note' }))
    await waitFor(() => expect(keys).toHaveLength(3))
    expect(keys[2]).not.toBe(keys[0])
  })
})

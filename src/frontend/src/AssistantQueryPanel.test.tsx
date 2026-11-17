import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AssistantQueryPanel } from './AssistantQueryPanel'

const answer = {
  status: 'ANSWER', intent: 'PENDING_COMMITMENTS', scope: 'PERSONAL', answerText: 'You have 1 overdue commitment.',
  asOfUtc: '2026-11-15T12:00:00Z', items: [{ recordType: 'COMMITMENT', recordId: 'shared-commitment-id', title: 'Send fictional offer', detail: 'Due 2026-11-14', dueDate: '2026-11-14', startsAtUtc: null, status: 'OPEN', href: '/commitments' }],
  total: 1, hasMore: false, clarificationCode: null, transcribedQueryText: null,
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('AssistantQueryPanel', () => {
  it('posts a bounded text question and renders authorized CRM links', async () => {
    const requests: Array<{ path: string; init?: RequestInit }> = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      requests.push({ path, init })
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-assistant' })
      if (path === '/api/v1/assistant/queries') return jsonResponse(answer)
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What are my overdue commitments?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))

    expect(await screen.findByText('You have 1 overdue commitment.')).toBeInTheDocument()
    const link = screen.getByRole('link', { name: 'Send fictional offer' })
    expect(link).toHaveAttribute('href', '/commitments')
    expect(requests[1].path).toBe('/api/v1/assistant/queries')
    expect(JSON.parse(String(requests[1].init?.body))).toEqual({ queryText: 'What are my overdue commitments?', timeZoneId: expect.any(String) })
    expect((requests[1].init?.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf-assistant')
  })

  it('shows an actionable ambiguity response and candidate Customer cards', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-assistant' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({
        ...answer, status: 'CLARIFICATION', intent: 'CUSTOMER_LAST_VISIT', scope: 'TEAM',
        answerText: 'Please use the exact Customer name. No Customer was selected.', clarificationCode: 'AMBIGUOUS_CUSTOMER',
        items: [{ recordType: 'CUSTOMER', recordId: 'shared-customer-id', title: 'Fictional Acme Ltd', detail: null, dueDate: null, startsAtUtc: null, status: 'ACTIVE', href: '/customers/shared-customer-id' }],
      })
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'When did we last visit Acme?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Please use the exact Customer name. No Customer was selected.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Fictional Acme Ltd' })).toHaveAttribute('href', '/customers/shared-customer-id')
  })

  it('transcribes a short microphone recording transiently and places its transcript back in the editor', async () => {
    const trackStop = vi.fn()
    const stream = { getTracks: () => [{ stop: trackStop }] } as unknown as MediaStream
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue(stream) } })

    class FakeMediaRecorder extends EventTarget {
      static isTypeSupported = () => true
      state: RecordingState = 'inactive'
      mimeType = 'audio/webm;codecs=opus'
      start() { this.state = 'recording' }
      stop() {
        this.state = 'inactive'
        const available = new Event('dataavailable')
        Object.defineProperty(available, 'data', { value: new Blob(['fictional audio'], { type: 'audio/webm' }) })
        this.dispatchEvent(available)
        this.dispatchEvent(new Event('stop'))
      }
    }
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    const voiceBodies: FormData[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-voice' })
      if (String(input) === '/api/v1/assistant/queries/voice') {
        voiceBodies.push(init?.body as FormData)
        return jsonResponse({ ...answer, transcribedQueryText: 'Show my recent visits.' })
      }
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.click(screen.getByRole('button', { name: 'Ask by voice' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Stop recording' }))

    await waitFor(() => expect(screen.getByLabelText('Your question')).toHaveValue('Show my recent visits.'))
    expect(screen.getByText('Recognized question:')).toBeInTheDocument()
    expect(screen.getByText('Recognized question:').parentElement).toHaveTextContent('Show my recent visits.')
    const voiceBody = voiceBodies.at(-1)!
    expect(voiceBody.get('audio')).toBeInstanceOf(Blob)
    expect(voiceBody.get('privateNoteId')).toBeNull()
    expect(voiceBody.get('clipId')).toBeNull()
    expect(trackStop).toHaveBeenCalled()
  })

  it('discards an active recording on unmount without uploading it', async () => {
    const trackStop = vi.fn()
    const stream = { getTracks: () => [{ stop: trackStop }] } as unknown as MediaStream
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue(stream) } })
    class FakeMediaRecorder extends EventTarget {
      static isTypeSupported = () => true
      state: RecordingState = 'inactive'
      mimeType = 'audio/webm'
      start() { this.state = 'recording' }
      stop() {
        this.state = 'inactive'
        const available = new Event('dataavailable')
        Object.defineProperty(available, 'data', { value: new Blob(['unfinished audio'], { type: 'audio/webm' }) })
        this.dispatchEvent(available)
        this.dispatchEvent(new Event('stop'))
      }
    }
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    const fetchMock = vi.spyOn(globalThis, 'fetch')
    const view = render(<AssistantQueryPanel />)
    fireEvent.click(screen.getByRole('button', { name: 'Ask by voice' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument())

    view.unmount()

    expect(fetchMock).not.toHaveBeenCalled()
    expect(trackStop).toHaveBeenCalled()
  })
  it('shows safe error text for a failed provider response', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-fail' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({ code: 'assistant_query_provider_failure' }, 502)
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What happened?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('The assistant could not answer that request. Please try again.')
  })
})
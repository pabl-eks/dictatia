import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AssistantQueryPanel } from './AssistantQueryPanel'
import { LocalizationProvider } from './localization'

const answer = {
  status: 'ANSWER', intent: 'PENDING_COMMITMENTS', scope: 'PERSONAL', answerText: 'There are 1 overdue open commitments assigned to you.',
  asOfUtc: '2026-11-15T12:00:00Z', items: [{ recordType: 'COMMITMENT', recordId: 'shared-commitment-id', title: 'Send fictional offer', detail: 'Due 2026-11-14', dueDate: '2026-11-14', startsAtUtc: null, status: 'OPEN', href: '/commitments' }],
  total: 1, hasMore: false, clarificationCode: null, transcribedQueryText: null,
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

afterEach(() => {
  cleanup()
  window.localStorage.clear()
  window.sessionStorage.clear()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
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

    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()
    const link = screen.getByRole('link', { name: 'Send fictional offer' })
    expect(link).toHaveAttribute('href', '/commitments')
    expect(requests[1].path).toBe('/api/v1/assistant/queries')
    expect(JSON.parse(String(requests[1].init?.body))).toEqual({ queryText: 'What are my overdue commitments?', timeZoneId: expect.any(String) })
    expect((requests[1].init?.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf-assistant')
  })

  it('submits a text question with Enter while Shift+Enter does not submit', async () => {
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      requests.push(path)
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-enter' })
      if (path === '/api/v1/assistant/queries') return jsonResponse(answer)
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<AssistantQueryPanel />)
    const textbox = screen.getByLabelText('Your question')
    fireEvent.change(textbox, { target: { value: 'Show my overdue commitments.' } })
    fireEvent.keyDown(textbox, { key: 'Enter', code: 'Enter', shiftKey: true })
    expect(requests).toHaveLength(0)

    fireEvent.keyDown(textbox, { key: 'Enter', code: 'Enter' })

    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()
    expect(requests).toEqual(['/api/v1/auth/csrf', '/api/v1/assistant/queries'])
  })

  it('localizes generated assistant summaries and metadata while preserving CRM text in Spanish', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    const spanishTitle = 'Confirmar con Cliente Demo el siguiente paso: fichas técnicas.'
    const requests: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-assistant-es' })
      if (path === '/api/v1/assistant/queries') {
        requests.push(String(init?.body))
        return jsonResponse({
          ...answer,
          answerText: 'There are 20 open commitment(s) assigned to you. Showing the first 20.',
          items: [{ ...answer.items[0], title: spanishTitle, detail: 'Due 2026-11-14; assigned commitment.', dueDate: '2026-11-14' }],
        })
      }
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<LocalizationProvider><AssistantQueryPanel /></LocalizationProvider>)

    fireEvent.change(screen.getByLabelText('Tu pregunta'), { target: { value: 'qué compromisos tengo para esta semana' } })
    fireEvent.click(screen.getByRole('button', { name: 'Preguntar' }))

    expect(await screen.findByText('Compromisos abiertos asignados a ti: 1.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: spanishTitle })).toBeInTheDocument()
    expect(screen.getByText(/Estado: Abierto · Vence: 14 nov 2026/)).toBeInTheDocument()
    expect(screen.queryByText('There are 20 open commitment(s) assigned to you. Showing the first 20.')).not.toBeInTheDocument()
    expect(screen.queryByText('Due 2026-11-14; assigned commitment.')).not.toBeInTheDocument()
    expect(JSON.parse(requests[0])).toEqual({ queryText: 'qué compromisos tengo para esta semana', timeZoneId: expect.any(String) })
  })

  it('localizes an unresolved temporal-reference clarification in Spanish', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-assistant-date' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({
        ...answer, status: 'CLARIFICATION', intent: 'UNSUPPORTED', scope: null,
        answerText: 'I could not resolve the date.', clarificationCode: 'TEMPORAL_REFERENCE_UNRESOLVED', items: [], total: 0,
      })
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<LocalizationProvider><AssistantQueryPanel /></LocalizationProvider>)

    fireEvent.change(screen.getByLabelText('Tu pregunta'), { target: { value: 'compromisos para el próximo viernes' } })
    fireEvent.click(screen.getByRole('button', { name: 'Preguntar' }))

    expect(await screen.findByText(/No pude resolver con seguridad el periodo solicitado/)).toBeInTheDocument()
    expect(screen.queryByText('I could not resolve the date.')).not.toBeInTheDocument()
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
    expect(await screen.findByText('I found more than one possible Customer. Use the exact full legal or trade name. No Customer was selected.')).toBeInTheDocument()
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

  it('stops voice recording after speech is followed by sustained silence', async () => {
    vi.useFakeTimers()
    const trackStop = vi.fn()
    const stream = { getTracks: () => [{ stop: trackStop }] } as unknown as MediaStream
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue(stream) } })
    let sampleCount = 0
    const analyser = {
      fftSize: 32,
      getByteTimeDomainData: (samples: Uint8Array) => {
        sampleCount++
        samples.fill(sampleCount === 6 || sampleCount === 7 ? 160 : 128)
      },
    }
    const audioContextClose = vi.fn().mockResolvedValue(undefined)
    class FakeAudioContext {
      state: AudioContextState = 'running'
      createAnalyser() { return analyser as unknown as AnalyserNode }
      createMediaStreamSource() { return { connect: vi.fn() } as unknown as MediaStreamAudioSourceNode }
      resume = vi.fn().mockResolvedValue(undefined)
      close = audioContextClose
    }
    vi.stubGlobal('AudioContext', FakeAudioContext)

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
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-silence' })
      if (String(input) === '/api/v1/assistant/queries/voice') {
        voiceBodies.push(init?.body as FormData)
        return jsonResponse({ ...answer, transcribedQueryText: 'Show my recent visits.' })
      }
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Ask by voice' }))
      await Promise.resolve()
    })
    expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument()

    await act(async () => { await vi.advanceTimersByTimeAsync(500) })
    expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument()
    await act(async () => { await vi.advanceTimersByTimeAsync(200) })
    expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000)
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(screen.getByText('Recognized question:')).toBeInTheDocument()
    expect(voiceBodies).toHaveLength(1)
    expect(trackStop).toHaveBeenCalled()
    expect(audioContextClose).toHaveBeenCalled()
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

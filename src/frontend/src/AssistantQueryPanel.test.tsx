import { act, cleanup, fireEvent, render as testingRender, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AssistantQueryPanel } from './AssistantQueryPanel'
import { AssistantQuerySessionProvider } from './AssistantQuerySession'
import { LocalizationProvider } from './localization'

const answer = {
  status: 'ANSWER', intent: 'PENDING_COMMITMENTS', scope: 'PERSONAL', answerText: 'There are 1 overdue open commitments assigned to you.',
  asOfUtc: '2026-11-15T12:00:00Z', items: [{ recordType: 'COMMITMENT', recordId: 'shared-commitment-id', title: 'Send fictional offer', detail: 'Due 2026-11-14', dueDate: '2026-11-14', startsAtUtc: null, status: 'OPEN', href: '/commitments', customerId: null }],
  total: 1, hasMore: false, clarificationCode: null, transcribedQueryText: null,
  conversationContext: {
    intent: 'PENDING_COMMITMENTS', scope: 'PERSONAL', fromDate: '2026-11-09', toDate: '2026-11-15', activityType: null,
    customerReferences: [], overdueOnly: false, customerFilterId: null, rangeKind: 'ABSOLUTE_RANGE',
    rangeDirection: null, rangeUnit: null, rangeAmount: null,
  },
}

function render(ui: ReactNode) {
  return testingRender(<AssistantQuerySessionProvider>{ui}</AssistantQuerySessionProvider>)
}

function AssistantPanelRouteHarness() {
  const [home, setHome] = useState(true)
  return home
    ? <><button type="button" onClick={() => setHome(false)}>Go to customers</button><AssistantQueryPanel /></>
    : <><p>Customer area</p><button type="button" onClick={() => setHome(true)}>Return Home</button></>
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

let restoreScrollIntoView: (() => void) | null = null

afterEach(() => {
  cleanup()
  restoreScrollIntoView?.()
  restoreScrollIntoView = null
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
    expect(screen.getByRole('log', { name: 'Conversation' })).toHaveTextContent('You')
    expect(screen.getByRole('log', { name: 'Conversation' })).toHaveTextContent('CRM assistant')
  })

  it('shows the active subject, open future and truncated count', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-open-future' })
      return jsonResponse({
        ...answer, intent: 'UPCOMING_ACTIVITIES', total: 3, hasMore: true,
        conversationContext: { ...answer.conversationContext, unrestrictedPeriod: true, resultLimit: 1, titleSearch: 'gafas' },
      })
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'Next activity about gafas' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText(/from now onward/)).toBeInTheDocument()
    expect(screen.getByText('Subject contains: gafas')).toBeInTheDocument()
    expect(screen.getByText('Showing 1 of 3 matches.')).toBeInTheDocument()
  })

  it('keeps the conversation history above the composer and clears the field after submission', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-layout' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse(answer)
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    const { container } = render(<AssistantQueryPanel />)
    const textbox = screen.getByLabelText('Your question')
    fireEvent.change(textbox, { target: { value: 'What commitments do I have this week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    await screen.findByText('Open commitments assigned to you: 1.')

    const history = screen.getByRole('log', { name: 'Conversation' })
    const composer = container.querySelector('.assistant-query-form')!
    expect(history.compareDocumentPosition(composer) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(textbox).toHaveValue('')
  })

  it('keeps only successful recent questions in memory, sends them as context, and resets the conversation', async () => {
    const requestBodies: Array<Record<string, unknown>> = []
    let queryCount = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-conversation' })
      if (path === '/api/v1/assistant/queries') {
        requestBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>)
        queryCount++
        return queryCount === 2 ? jsonResponse({ code: 'assistant_query_provider_failure' }, 502) : jsonResponse(answer)
      }
      throw new Error(`Unexpected request: ${path}`)
    })
    const scrollIntoView = vi.fn()
    const originalScrollIntoView = HTMLElement.prototype.scrollIntoView
    Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', { configurable: true, value: scrollIntoView })
    restoreScrollIntoView = () => {
      if (originalScrollIntoView) Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', { configurable: true, value: originalScrollIntoView })
      else delete (HTMLElement.prototype as Partial<HTMLElement>).scrollIntoView
    }
    render(<AssistantQueryPanel />)

    const textbox = screen.getByLabelText('Your question')
    fireEvent.change(textbox, { target: { value: 'What commitments do I have this week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()

    fireEvent.change(textbox, { target: { value: 'And next week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('The assistant could not answer that request. Please try again.')
    expect(requestBodies[1].conversationContext).toEqual(answer.conversationContext)

    fireEvent.change(textbox, { target: { value: 'What about commitments for Acme?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()
    await waitFor(() => expect(requestBodies).toHaveLength(3))
    expect(requestBodies[2].conversationContext).toEqual(answer.conversationContext)
    expect(scrollIntoView).toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: 'New conversation' }))
    expect(screen.queryByRole('log', { name: 'Conversation' })).not.toBeInTheDocument()
    fireEvent.change(textbox, { target: { value: 'Fresh question' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    await waitFor(() => expect(requestBodies).toHaveLength(4))
    expect(requestBodies[3]).not.toHaveProperty('conversationContext')
  })

  it('preserves the visible transcript and semantic context while navigating between routes', async () => {
    const bodies: Record<string, unknown>[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      const path = String(input)
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-route-context' })
      if (path === '/api/v1/assistant/queries') {
        bodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>)
        return jsonResponse(answer)
      }
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<AssistantPanelRouteHarness />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What commitments do I have this week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'And next week?' } })
    const scroll = vi.spyOn(window, 'scrollTo').mockImplementation(() => {})
    vi.stubGlobal('scrollY', 230)
    fireEvent.click(screen.getByRole('button', { name: 'Go to customers' }))
    expect(screen.getByText('Customer area')).toBeInTheDocument()
    vi.stubGlobal('scrollY', 0)
    fireEvent.click(screen.getByRole('button', { name: 'Return Home' }))
    expect(screen.getByRole('log', { name: 'Conversation' })).toHaveTextContent('What commitments do I have this week?')
    expect(screen.getByRole('log', { name: 'Conversation' })).toHaveTextContent('Send fictional offer')
    expect(screen.getByLabelText('Your question')).toHaveValue('And next week?')
    await waitFor(() => expect(scroll).toHaveBeenCalledWith({ top: 230, behavior: 'instant' }))

    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'And next week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    await waitFor(() => expect(bodies).toHaveLength(2))
    expect(bodies[1].conversationContext).toEqual(answer.conversationContext)
  })

  it('adds a response received off Home and discards late responses after reset or an identity change', async () => {
    const releases: Array<(response: Response) => void> = []
    const signals: AbortSignal[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-async' })
      if (String(input) === '/api/v1/assistant/queries') {
        signals.push(init!.signal!)
        return new Promise<Response>(resolve => releases.push(resolve))
      }
      throw new Error('Unexpected request')
    })
    const view = testingRender(<AssistantQuerySessionProvider key="first"><AssistantPanelRouteHarness /></AssistantQuerySessionProvider>)
    const ask = (value: string) => {
      fireEvent.change(screen.getByLabelText('Your question'), { target: { value } })
      fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    }
    ask('Question received away from Home')
    await waitFor(() => expect(releases).toHaveLength(1))
    fireEvent.click(screen.getByRole('button', { name: 'Go to customers' }))
    expect(signals[0].aborted).toBe(false)
    await act(async () => releases[0](jsonResponse(answer)))
    fireEvent.click(screen.getByRole('button', { name: 'Return Home' }))
    expect(screen.getByText('Send fictional offer')).toBeInTheDocument()

    ask('Question from the old conversation')
    await waitFor(() => expect(releases).toHaveLength(2))
    fireEvent.click(screen.getByRole('button', { name: 'New conversation' }))
    expect(signals[1].aborted).toBe(true)
    await act(async () => releases[1](jsonResponse(answer)))
    expect(screen.queryByRole('log')).not.toBeInTheDocument()

    ask('Private question from user one')
    await waitFor(() => expect(releases).toHaveLength(3))
    view.rerender(<AssistantQuerySessionProvider key="second"><AssistantPanelRouteHarness /></AssistantQuerySessionProvider>)
    expect(signals[2].aborted).toBe(true)
    await act(async () => releases[2](jsonResponse(answer)))
    expect(screen.queryByRole('log')).not.toBeInTheDocument()
  })

  it('sends Spanish capability discovery through the same assistant route', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-capability-es' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({
        ...answer, status: 'ANSWER', intent: 'CAPABILITY_DISCOVERY', scope: null,
        answerText: 'Capability information is available in the localized interface.', items: [], total: 0,
        conversationContext: answer.conversationContext,
      })
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<LocalizationProvider><AssistantQueryPanel /></LocalizationProvider>)

    fireEvent.click(screen.getByRole('button', { name: '¿Qué puedo preguntarte?' }))

    expect(await screen.findByText(/Puedo responder preguntas sobre compromisos abiertos/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: '¿Qué llamadas ha completado el equipo esta semana?' })).toBeInTheDocument()
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(screen.getByRole('log')).toHaveTextContent('¿Qué puedo preguntarte?')

    fireEvent.click(screen.getByRole('button', { name: '¿Cuándo fue la última llamada?' }))
    await waitFor(() => expect(fetchMock).toHaveBeenLastCalledWith('/api/v1/assistant/queries',
      expect.objectContaining({ body: expect.stringContaining('"queryText":"¿Cuándo fue la última llamada?"') })))
  })

  it('sends a natural English capability question through the assistant route', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-capability-en' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({
        ...answer, status: 'ANSWER', intent: 'CAPABILITY_DISCOVERY', scope: null,
        answerText: 'Capability information is available in the localized interface.', items: [], total: 0,
        conversationContext: answer.conversationContext,
      })
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What can I ask?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))

    expect(await screen.findByText(/I can answer questions about open commitments/)).toBeInTheDocument()
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(screen.getByLabelText('Your question')).toHaveValue('')

    fireEvent.click(screen.getByRole('button', { name: 'When was the last call?' }))
    await waitFor(() => expect(fetchMock).toHaveBeenLastCalledWith('/api/v1/assistant/queries',
      expect.objectContaining({ body: expect.stringContaining('"queryText":"When was the last call?"') })))
  })

  it('does not focus the question field on mobile or when another interaction owns focus', () => {
    const originalWidth = window.innerWidth
    Object.defineProperty(window, 'innerWidth', { configurable: true, value: 375 })
    const view = render(<AssistantQueryPanel />)
    expect(screen.getByLabelText('Your question')).not.toHaveFocus()
    view.unmount()

    Object.defineProperty(window, 'innerWidth', { configurable: true, value: 1024 })
    const focusedButton = document.createElement('button')
    document.body.append(focusedButton)
    focusedButton.focus()
    const focusedView = render(<AssistantQueryPanel />)
    expect(screen.getByLabelText('Your question')).not.toHaveFocus()
    focusedView.unmount()
    focusedButton.remove()

    const dialog = document.createElement('div')
    dialog.setAttribute('role', 'dialog')
    document.body.append(dialog)
    const dialogView = render(<AssistantQueryPanel />)
    expect(screen.getByLabelText('Your question')).not.toHaveFocus()
    dialogView.unmount()
    dialog.remove()

    render(<AssistantQueryPanel />)
    expect(screen.getByLabelText('Your question')).toHaveFocus()
    Object.defineProperty(window, 'innerWidth', { configurable: true, value: originalWidth })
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

  it('summarizes the backend-applied relative period in the selected locale', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-period-es' })
      if (String(input) === '/api/v1/assistant/queries') return jsonResponse({
        ...answer, total: 0, items: [],
        appliedPeriod: { kind: 'ROLLING_WINDOW', direction: 'FUTURE', unit: 'WEEK', amount: 8, fromDate: '2026-11-26', toDate: '2027-01-20' },
      })
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<LocalizationProvider><AssistantQueryPanel /></LocalizationProvider>)
    fireEvent.change(screen.getByLabelText('Tu pregunta'), { target: { value: '¿Qué compromisos tengo durante las próximas ocho semanas?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Preguntar' }))

    expect(await screen.findByText('No tienes compromisos abiertos durante las próximas 8 semanas.')).toBeInTheDocument()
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
    const candidateContext = {
      ...answer.conversationContext,
      intent: 'CUSTOMER_LAST_VISIT',
      scope: 'TEAM' as const,
      customerReferences: [{ ordinal: 1, customerId: '00000000-0000-0000-0000-000000000207' }],
    }
    const activeWithSelection = { ...answer.conversationContext, pendingCustomerSelection: candidateContext }
    const requestBodies: Array<Record<string, unknown>> = []
    let queryCount = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-assistant' })
      if (String(input) === '/api/v1/assistant/queries') {
        requestBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>)
        queryCount++
        if (queryCount === 1) return jsonResponse({
          ...answer, status: 'CLARIFICATION', intent: 'CUSTOMER_LAST_VISIT', scope: 'TEAM',
          answerText: 'Please select a Customer to continue.', clarificationCode: 'AMBIGUOUS_CUSTOMER',
          conversationContext: activeWithSelection,
          items: [{ recordType: 'CUSTOMER', recordId: '00000000-0000-0000-0000-000000000207', title: 'Fictional Acme Ltd', detail: null, dueDate: null, startsAtUtc: null, status: 'ACTIVE', href: '/customers/00000000-0000-0000-0000-000000000207?from=assistant' }],
        })
        return jsonResponse({ ...answer, intent: 'CUSTOMER_LAST_VISIT', scope: 'TEAM' })
      }
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'When did we last visit Acme?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Choose a relevant Customer to continue your original question.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Fictional Acme Ltd' })).toHaveAttribute('href', '/customers/00000000-0000-0000-0000-000000000207?from=assistant')
    fireEvent.click(screen.getByRole('button', { name: 'Select Fictional Acme Ltd' }))
    await waitFor(() => expect(requestBodies).toHaveLength(2))
    expect(requestBodies[1].queryText).toBe('Use customer number 1 from the candidates to answer my previous question.')
    expect(requestBodies[1].conversationContext).toEqual(activeWithSelection)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Select Fictional Acme Ltd' })).toBeDisabled())
    expect(screen.getByText('When did we last visit Acme?')).toBeInTheDocument()
  })

  it('shows a successful voice transcript once as the user turn without copying it to the composer', async () => {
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

    expect(await screen.findByText('Show my recent visits.')).toBeInTheDocument()
    expect(screen.getByLabelText('Your question')).toHaveValue('')
    expect(screen.queryByText('Recognized question:')).not.toBeInTheDocument()
    expect(screen.getAllByText('Show my recent visits.')).toHaveLength(1)
    const voiceBody = voiceBodies.at(-1)!
    expect(voiceBody.get('audio')).toBeInstanceOf(Blob)
    expect(voiceBody.get('privateNoteId')).toBeNull()
    expect(voiceBody.get('clipId')).toBeNull()
    expect(trackStop).toHaveBeenCalled()
  })

  it('preserves a returned voice transcript when intent processing fails after transcription', async () => {
    const stream = { getTracks: () => [{ stop: vi.fn() }] } as unknown as MediaStream
    Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue(stream) } })
    class FakeMediaRecorder extends EventTarget {
      static isTypeSupported = () => true
      state: RecordingState = 'inactive'
      mimeType = 'audio/webm'
      start() { this.state = 'recording' }
      stop() {
        this.state = 'inactive'
        const available = new Event('dataavailable')
        Object.defineProperty(available, 'data', { value: new Blob(['synthetic audio'], { type: 'audio/webm' }) })
        this.dispatchEvent(available)
        this.dispatchEvent(new Event('stop'))
      }
    }
    vi.stubGlobal('MediaRecorder', FakeMediaRecorder)
    let voiceRequests = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-voice-failure' })
      if (String(input) === '/api/v1/assistant/queries/voice') {
        voiceRequests++
        return jsonResponse({ code: 'assistant_query_provider_failure', transcribedQueryText: 'Show my recent visits.' }, 502)
      }
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.click(screen.getByRole('button', { name: 'Ask by voice' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Stop recording' })).toBeInTheDocument())
    fireEvent.click(screen.getByRole('button', { name: 'Stop recording' }))

    const transcript = await screen.findByText('Show my recent visits.')
    expect(screen.getByLabelText('Your question')).toHaveValue('')
    expect(screen.getAllByText('Show my recent visits.')).toHaveLength(1)
    expect(screen.getByRole('alert')).toHaveTextContent('The assistant could not answer that request. Please try again.')
    expect(screen.getByRole('button', { name: 'Retry this question' })).toBeInTheDocument()
    expect(voiceRequests).toBe(1)
    expect(transcript).toBeInTheDocument()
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

    expect(screen.getByText('Show my recent visits.')).toBeInTheDocument()
    expect(screen.queryByText('Recognized question:')).not.toBeInTheDocument()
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
    const requestBodies: string[] = []
    let queryCount = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
      if (String(input) === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-fail' })
      if (String(input) === '/api/v1/assistant/queries') {
        requestBodies.push(String(init?.body))
        queryCount++
        return queryCount === 1 ? jsonResponse({ code: 'assistant_query_provider_failure' }, 502) : jsonResponse(answer)
      }
      throw new Error(`Unexpected request: ${String(input)}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What happened?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('The assistant could not answer that request. Please try again.')
    const retry = screen.getByRole('button', { name: 'Retry this question' })
    const log = screen.getByRole('log', { name: 'Conversation' })
    expect(log.querySelectorAll('.assistant-query-user-message')).toHaveLength(1)
    fireEvent.click(retry)
    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()
    expect(log.querySelectorAll('.assistant-query-user-message')).toHaveLength(1)
    expect(requestBodies).toHaveLength(2)
    expect(requestBodies[0]).toBe(requestBodies[1])
  })

  it('localizes a backend CSRF rejection without retrying automatically', async () => {
    const paths: string[] = []
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      paths.push(path)
      if (path === '/api/v1/auth/csrf') return jsonResponse({ token: 'csrf-rejected' })
      if (path === '/api/v1/assistant/queries') return jsonResponse({ code: 'csrf_validation_failed' }, 403)
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<AssistantQueryPanel />)
    fireEvent.change(screen.getByLabelText('Your question'), { target: { value: 'What commitments do I have?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Your security token could not be verified. Refresh the page and try again.')
    expect(paths).toEqual(['/api/v1/auth/csrf', '/api/v1/assistant/queries'])
    expect(screen.getByRole('button', { name: 'Retry this question' })).toBeInTheDocument()
  })

  it('clears in-memory conversation context and surfaces an error when the session expires', async () => {
    const paths: string[] = []
    let csrfRequests = 0
    vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      paths.push(path)
      if (path === '/api/v1/auth/csrf') {
        csrfRequests++
        return csrfRequests === 1 ? jsonResponse({ token: 'csrf-session-valid' }) : jsonResponse({}, 401)
      }
      if (path === '/api/v1/assistant/queries') return jsonResponse(answer)
      throw new Error(`Unexpected request: ${path}`)
    })
    render(<AssistantQueryPanel />)
    const textbox = screen.getByLabelText('Your question')
    fireEvent.change(textbox, { target: { value: 'What commitments do I have this week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByText('Open commitments assigned to you: 1.')).toBeInTheDocument()

    fireEvent.change(textbox, { target: { value: 'And next week?' } })
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('The session could not be verified.')
    expect(screen.queryByRole('log', { name: 'Conversation' })).not.toBeInTheDocument()
    expect(paths).toEqual(['/api/v1/auth/csrf', '/api/v1/assistant/queries', '/api/v1/auth/csrf'])
  })
})

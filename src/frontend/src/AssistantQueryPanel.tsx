import { FormEvent, useCallback, useEffect, useRef, useState } from 'react'
import './AssistantQueryPanel.css'
import { useLocalization } from './localization'
import { useAssistantQuerySession, type AssistantConversationTurn, type AssistantQueryItem, type AssistantQueryResponse } from './AssistantQuerySession'

type Problem = { code?: string }

const MAX_RECORDING_MILLISECONDS = 60_000
const MAX_AUDIO_UPLOAD_BYTES = 25_000_000
const AUDIO_MIME_TYPES = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
const SILENCE_DETECTION_INTERVAL_MILLISECONDS = 100
const SILENCE_STOP_AFTER_MILLISECONDS = 1_500
const VOICE_ACTIVITY_RMS_THRESHOLD = 0.018
const MAX_VISIBLE_TURNS = 8

function isCapabilityQuestion(value: string) {
  const normalized = value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim().replace(/^[¿¡\s]+/, '')
  return /^(?:what can (?:i ask|you do)|what do you do|how can you help|what questions can i ask|what can i ask about|que puedes hacer|que puedo preguntarte|que puedo preguntar|que puedo consultar|para que sirves|que preguntas puedo hacer)\b/.test(normalized)
}

function getTimeZoneId() {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined } catch { return undefined }
}

export function AssistantQueryPanel() {
  const { t, formatDate } = useLocalization()
  const { conversation, setConversation, semanticContext, setSemanticContext, clearConversation } = useAssistantQuerySession()
  const [queryText, setQueryText] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [pending, setPending] = useState(false)
  const [recording, setRecording] = useState(false)
  const [pendingQuestion, setPendingQuestion] = useState<string | null>(null)
  const queryInput = useRef<HTMLTextAreaElement | null>(null)
  const conversationEnd = useRef<HTMLDivElement | null>(null)
  const currentTurnId = useRef(conversation.reduce((maximum, turn) => Math.max(maximum, turn.id), 0))
  const requestGeneration = useRef(0)
  const activeRequest = useRef<AbortController | null>(null)

  const addTurn = useCallback((turn: AssistantConversationTurn) => setConversation(current => [...current, turn].slice(-MAX_VISIBLE_TURNS)), [setConversation])
  const updateTurn = useCallback((id: number, update: Partial<AssistantConversationTurn>) => setConversation(current => current.map(turn => turn.id === id ? { ...turn, ...update } : turn)), [setConversation])

  useEffect(() => {
    if (!pending && conversation.length === 0) return
    conversationEnd.current?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' })
  }, [conversation, pending])

  useEffect(() => {
    const field = queryInput.current
    if (!field || window.innerWidth < 768 || window.matchMedia?.('(pointer: coarse)').matches) return
    const active = document.activeElement
    if (active && active !== document.body && active !== document.documentElement) return
    if (document.querySelector('[role="dialog"], [aria-modal="true"]')) return
    field.focus({ preventScroll: true })
  }, [])
  const mediaRecorder = useRef<MediaRecorder | null>(null)
  const recordingStream = useRef<MediaStream | null>(null)
  const audioChunks = useRef<Blob[]>([])
  const recordingTimer = useRef<number | null>(null)
  const silenceDetectionTimer = useRef<number | null>(null)
  const audioContext = useRef<AudioContext | null>(null)
  const speechDetected = useRef(false)
  const lastVoiceActivityAt = useRef(0)
  const discardRecordingOnStop = useRef(false)

  const assistantAnswerText = (value: AssistantQueryResponse) => {
    if (value.status === 'PROPOSAL_REQUIRED' || value.clarificationCode === 'RECORD_REVIEW_REQUIRED')
      return t('assistant.answer.proposalRequired')
    if (value.status === 'CLARIFICATION') {
      switch (value.clarificationCode) {
        case 'AMBIGUOUS_CUSTOMER': return t('assistant.answer.ambiguousCustomer')
        case 'TEMPORAL_REFERENCE_UNRESOLVED': return t('assistant.answer.temporalUnresolved')
        case 'AMBIGUOUS_INTENT': return t('assistant.answer.ambiguousIntent')
        case 'UNSUPPORTED_INTENT':
        case 'INVALID_INTENT_RESPONSE': return t('assistant.answer.unsupported')
        default: return t('assistant.answer.ambiguousIntent')
      }
    }

    switch (value.intent) {
      case 'PENDING_COMMITMENTS':
        if (value.total === 0) return t('assistant.answer.noCommitments')
        return t(value.scope === 'PERSONAL' ? 'assistant.answer.commitmentsPersonal' : 'assistant.answer.commitmentsTeam', { count: value.total })
      case 'RECENT_VISITS':
        return value.total === 0 ? t('assistant.answer.noRecentVisits') : t('assistant.answer.recentVisits', { count: value.total })
      case 'RECENT_CALLS':
        return value.total === 0 ? t('assistant.answer.noRecentCalls') : t('assistant.answer.recentCalls', { count: value.total })
      case 'UPCOMING_ACTIVITIES':
        return value.total === 0 ? t('assistant.answer.noUpcomingActivities') : t('assistant.answer.upcomingActivities', { count: value.total })
      case 'CUSTOMER_LAST_VISIT': {
        const visit = value.items.find(item => item.recordType === 'ACTIVITY' && item.startsAtUtc)
        return visit?.startsAtUtc
          ? t('assistant.answer.customerLastVisit', { date: formatDate(visit.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })
          : t('assistant.answer.noCustomerLastVisit')
      }
      case 'CUSTOMER_LAST_CALL': {
        const call = value.items.find(item => item.recordType === 'ACTIVITY' && item.startsAtUtc)
        return call?.startsAtUtc
          ? t('assistant.answer.customerLastCall', { date: formatDate(call.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })
          : t('assistant.answer.noCustomerLastCall')
      }
      case 'CUSTOMER_ACTIVITY_GAPS':
        return value.total === 0 ? t('assistant.answer.noCustomerGaps') : t('assistant.answer.customerGaps', { count: value.total })
      default:
        return t('assistant.answer.generic', { count: value.total })
    }
  }

  const assistantItemMeta = (item: AssistantQueryItem) => {
    if (item.recordType === 'COMMITMENT') {
      const statusKey = item.status === 'COMPLETED' ? 'commitment.status.completed' : item.status === 'CANCELLED' ? 'commitment.status.cancelled' : 'commitment.status.open'
      const status = t(statusKey)
      return item.dueDate
        ? t('assistant.item.commitmentMeta', { status, date: formatDate(new Date(`${item.dueDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' }) })
        : t('assistant.item.commitmentNoDue', { status })
    }
    if (item.recordType === 'ACTIVITY') {
      const statusKey = item.status === 'COMPLETED' ? 'activityStatus.completed' : item.status === 'CANCELLED' ? 'activityStatus.cancelled' : 'activityStatus.planned'
      const status = t(statusKey)
      const date = item.startsAtUtc ? formatDate(item.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) : '—'
      return t('assistant.item.activityMeta', { status, date })
    }
    if (item.status) return t('assistant.item.customerMeta', { status: t(item.status === 'ACTIVE' ? 'common.active' : 'common.inactive') })
    return null
  }

  const renderAnswer = (value: AssistantQueryResponse) => <div className="assistant-query-answer">
    <p className="assistant-query-answer-text">{assistantAnswerText(value)}</p>
    {value.transcribedQueryText && <p className="assistant-query-transcript"><span>{t('assistant.recognizedQuestion')}</span> {value.transcribedQueryText}</p>}
    {value.items.length > 0 && <ul className="assistant-query-results">
      {value.items.map(item => <li key={`${item.recordType}:${item.recordId}`}>
        <a href={item.href}>{item.title}</a>
        <p>{assistantItemMeta(item)}</p>
      </li>)}
    </ul>}
    {value.hasMore && <p className="assistant-query-more">{t('assistant.moreResults')}</p>}
    {value.status === 'PROPOSAL_REQUIRED' && <p><a href="/private-notes">{t('assistant.openPrivateNotes')}</a></p>}
  </div>

  const resetConversation = () => {
    requestGeneration.current += 1
    activeRequest.current?.abort()
    activeRequest.current = null
    clearConversation()
    setQueryText('')
    setError(null)
    setPending(false)
    setPendingQuestion(null)
  }

  const getCsrfToken = useCallback(async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store' })
    if (!response.ok) {
      if (response.status === 401) clearConversation()
      throw new Error(t('auth.sessionUnverified'))
    }
    const body = await response.json() as { token?: string }
    if (!body.token) throw new Error(t('auth.sessionUnverified'))
    return body.token
  }, [clearConversation, t])

  const readFailure = useCallback(async (response: Response) => {
    let problem: Problem = {}
    try { problem = await response.json() as Problem } catch { /* Use the safe status message below. */ }
    if (problem.code === 'rate_limited') return t('error.assistantRateLimited')
    if (problem.code === 'forbidden') return t('error.assistantPermissionDenied')
    if (problem.code === 'assistant_query_unavailable' || problem.code === 'assistant_query_transcription_unavailable') return t('error.assistantUnavailable')
    if (problem.code === 'assistant_query_timeout' || problem.code === 'assistant_query_transcription_timeout') return t('error.assistantTimeout')
    if (problem.code === 'validation_error' || problem.code === 'invalid_json') return t('error.assistantQueryInvalid')
    if (problem.code === 'assistant_query_transcription_failure') return t('error.assistantTranscriptionFailed')
    return t('error.assistantFailed')
  }, [t])

  const submitText = useCallback(async (text: string) => {
    const question = text.trim()
    if (!question) return
    const turnId = ++currentTurnId.current
    const generation = ++requestGeneration.current
    addTurn({ id: turnId, question, state: 'pending' })
    if (isCapabilityQuestion(question)) {
      updateTurn(turnId, { state: 'answered', localCapabilities: true })
      setError(null)
      return
    }
    setPending(true)
    setPendingQuestion(question)
    setError(null)
    const controller = new AbortController()
    activeRequest.current?.abort()
    activeRequest.current = controller
    try {
      const csrf = await getCsrfToken()
      if (generation !== requestGeneration.current) return
      const response = await fetch('/api/v1/assistant/queries', {
        method: 'POST',
        credentials: 'include',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          queryText: question,
          timeZoneId: getTimeZoneId(),
          ...(semanticContext ? { conversationContext: semanticContext } : {}),
        }),
        signal: controller.signal,
      })
      if (!response.ok) {
        if (response.status === 401) clearConversation()
        throw new Error(await readFailure(response))
      }
      const result = await response.json() as AssistantQueryResponse
      if (generation !== requestGeneration.current) return
      if (result.status === 'ANSWER') setSemanticContext(result.conversationContext)
      updateTurn(turnId, { state: 'answered', answer: result })
    } catch (caught) {
      if (generation === requestGeneration.current) {
        const message = caught instanceof Error ? caught.message : t('error.assistantFailed')
        updateTurn(turnId, { state: 'error', error: message })
      }
    } finally {
      if (generation === requestGeneration.current) { setPending(false); setPendingQuestion(null) }
    }
  }, [addTurn, clearConversation, getCsrfToken, readFailure, semanticContext, setSemanticContext, t, updateTurn])

  const submitVoice = useCallback(async (audio: Blob) => {
    if (audio.size > MAX_AUDIO_UPLOAD_BYTES) {
      setError(t('error.assistantAudioLimit'))
      return
    }
    const generation = ++requestGeneration.current
    setPending(true)
    setPendingQuestion(null)
    setError(null)
    const controller = new AbortController()
    activeRequest.current?.abort()
    activeRequest.current = controller
    try {
      const csrf = await getCsrfToken()
      if (generation !== requestGeneration.current) return
      const form = new FormData()
      const mediaType = audio.type || 'audio/webm'
      const extension = mediaType.startsWith('audio/mp4') ? 'm4a' : mediaType.startsWith('audio/wav') ? 'wav' : 'webm'
      form.append('audio', audio, `assistant-query.${extension}`)
      const timeZoneId = getTimeZoneId()
      if (timeZoneId) form.append('timeZoneId', timeZoneId)
      if (semanticContext) form.append('conversationContext', JSON.stringify(semanticContext))
      const response = await fetch('/api/v1/assistant/queries/voice', {
        method: 'POST', credentials: 'include', cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf }, body: form, signal: controller.signal,
      })
      if (!response.ok) {
        if (response.status === 401) clearConversation()
        throw new Error(await readFailure(response))
      }
      const result = await response.json() as AssistantQueryResponse
      if (generation !== requestGeneration.current) return
      const question = result.transcribedQueryText?.trim() || t('assistant.voiceQuestionFallback')
      const turnId = ++currentTurnId.current
      const localCapabilities = Boolean(result.transcribedQueryText && isCapabilityQuestion(result.transcribedQueryText))
      addTurn({ id: turnId, question, state: 'answered', answer: localCapabilities ? undefined : result, localCapabilities })
      if (!localCapabilities && result.status === 'ANSWER') setSemanticContext(result.conversationContext)
      if (result.transcribedQueryText) setQueryText(result.transcribedQueryText)
    } catch (caught) {
      if (generation === requestGeneration.current) setError(caught instanceof Error ? caught.message : t('error.assistantTranscriptionFailed'))
    } finally {
      if (generation === requestGeneration.current) { setPending(false); setPendingQuestion(null) }
    }
  }, [addTurn, clearConversation, getCsrfToken, readFailure, semanticContext, setSemanticContext, t])

  const stopSilenceDetection = useCallback(() => {
    if (silenceDetectionTimer.current !== null) window.clearInterval(silenceDetectionTimer.current)
    silenceDetectionTimer.current = null
    const context = audioContext.current
    audioContext.current = null
    if (context && context.state !== 'closed') void context.close().catch(() => undefined)
    speechDetected.current = false
    lastVoiceActivityAt.current = 0
  }, [])

  const stopRecording = useCallback(() => {
    if (recordingTimer.current !== null) window.clearTimeout(recordingTimer.current)
    recordingTimer.current = null
    stopSilenceDetection()
    if (mediaRecorder.current?.state === 'recording') mediaRecorder.current.stop()
  }, [stopSilenceDetection])

  const startSilenceDetection = useCallback((stream: MediaStream) => {
    const AudioContextConstructor = window.AudioContext
    if (!AudioContextConstructor) return

    try {
      const context = new AudioContextConstructor()
      audioContext.current = context
      const analyser = context.createAnalyser()
      analyser.fftSize = 1024
      context.createMediaStreamSource(stream).connect(analyser)
      const samples = new Uint8Array(analyser.fftSize)
      speechDetected.current = false
      lastVoiceActivityAt.current = 0
      silenceDetectionTimer.current = window.setInterval(() => {
        if (mediaRecorder.current?.state !== 'recording') return
        analyser.getByteTimeDomainData(samples)
        let sumOfSquares = 0
        for (const sample of samples) {
          const normalized = (sample - 128) / 128
          sumOfSquares += normalized * normalized
        }
        const rms = Math.sqrt(sumOfSquares / samples.length)
        const now = Date.now()
        if (rms >= VOICE_ACTIVITY_RMS_THRESHOLD) {
          speechDetected.current = true
          lastVoiceActivityAt.current = now
        } else if (speechDetected.current && now - lastVoiceActivityAt.current >= SILENCE_STOP_AFTER_MILLISECONDS) {
          stopRecording()
        }
      }, SILENCE_DETECTION_INTERVAL_MILLISECONDS)
      if (context.state === 'suspended') void context.resume().catch(() => stopSilenceDetection())
    } catch {
      stopSilenceDetection()
    }
  }, [stopRecording, stopSilenceDetection])

  const startRecording = useCallback(async () => {
    setError(null)
    if (typeof MediaRecorder === 'undefined' || !navigator.mediaDevices?.getUserMedia) {
      setError(t('error.assistantVoiceUnavailable'))
      return
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      recordingStream.current = stream
      audioChunks.current = []
      discardRecordingOnStop.current = false
      const mimeType = AUDIO_MIME_TYPES.find(candidate => MediaRecorder.isTypeSupported?.(candidate))
      const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream)
      mediaRecorder.current = recorder
      recorder.addEventListener('dataavailable', event => {
        const data = (event as BlobEvent).data
        if (data.size > 0) audioChunks.current.push(data)
      })
      recorder.addEventListener('stop', () => {
        stopSilenceDetection()
        const discard = discardRecordingOnStop.current
        discardRecordingOnStop.current = false
        const audio = new Blob(audioChunks.current, { type: recorder.mimeType || 'audio/webm' })
        audioChunks.current = []
        recordingStream.current?.getTracks().forEach(track => track.stop())
        recordingStream.current = null
        mediaRecorder.current = null
        if (discard) return
        setRecording(false)
        if (audio.size > MAX_AUDIO_UPLOAD_BYTES) setError(t('error.assistantAudioLimit'))
        else if (audio.size > 0) void submitVoice(audio)
        else setError(t('error.assistantAudioEmpty'))
      }, { once: true })
      recorder.start()
      setRecording(true)
      startSilenceDetection(stream)
      recordingTimer.current = window.setTimeout(stopRecording, MAX_RECORDING_MILLISECONDS)
    } catch {
      stopSilenceDetection()
      recordingStream.current?.getTracks().forEach(track => track.stop())
      recordingStream.current = null
      setError(t('error.assistantMicrophoneUnavailable'))
    }
  }, [startSilenceDetection, stopRecording, stopSilenceDetection, submitVoice, t])

  useEffect(() => () => {
    requestGeneration.current += 1
    activeRequest.current?.abort()
    setConversation(current => current.map(turn => turn.state === 'pending' ? { ...turn, state: 'error', error: t('assistant.queryInterrupted') } : turn))
    if (recordingTimer.current !== null) window.clearTimeout(recordingTimer.current)
    stopSilenceDetection()
    if (mediaRecorder.current?.state === 'recording') {
      discardRecordingOnStop.current = true
      mediaRecorder.current.stop()
    }
    recordingStream.current?.getTracks().forEach(track => track.stop())
  }, [setConversation, stopSilenceDetection, t])

  const handleSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const trimmed = queryText.trim()
    if (!trimmed || pending || recording) return
    void submitText(trimmed)
  }

  return (
    <section className="assistant-query-panel" aria-labelledby="assistant-query-title">
      <div className="assistant-query-heading">
        <div>
          <h2 id="assistant-query-title">{t('assistant.title')}</h2>
          <p>{t('assistant.suggestions')}</p>
        </div>
        <button type="button" className="assistant-query-reset" onClick={resetConversation} disabled={recording || (conversation.length === 0 && !pending)}>{t('assistant.conversationReset')}</button>
      </div>
      <form className="assistant-query-form" onSubmit={handleSubmit}>
        <label htmlFor="assistant-query-text">{t('assistant.question')}</label>
        <textarea ref={queryInput} id="assistant-query-text" value={queryText} maxLength={2000} rows={3}
          onChange={event => setQueryText(event.currentTarget.value)}
          onKeyDown={event => {
            if (event.key === 'Enter' && !event.shiftKey) {
              event.preventDefault()
              event.currentTarget.form?.requestSubmit()
            }
          }}
          placeholder={t('assistant.exampleQuestion')} disabled={pending || recording} />
        <div className="assistant-query-actions">
          <button type="submit" disabled={pending || recording || !queryText.trim()}>{pending ? t('assistant.processing') : t('assistant.ask')}</button>
          {recording
            ? <button type="button" className="assistant-query-secondary assistant-query-voice" onClick={stopRecording} disabled={pending} aria-label={t('assistant.stopRecording')} title={t('assistant.stopRecording')}><span className="assistant-query-wave" aria-hidden="true"><i /><i /><i /></span><span className="visually-hidden">{t('assistant.stopRecording')}</span></button>
            : <button type="button" className="assistant-query-secondary assistant-query-voice" onClick={() => void startRecording()} disabled={pending} aria-label={t('assistant.askByVoice')} title={t('assistant.askByVoice')}><span className="assistant-query-wave" aria-hidden="true"><i /><i /><i /></span><span className="visually-hidden">{t('assistant.askByVoice')}</span></button>}
          <button type="button" className="assistant-query-discovery" onClick={() => void submitText(t('assistant.capabilityQuestion'))} disabled={pending || recording}>{t('assistant.capabilityDiscovery')}</button>
        </div>
      </form>
      {recording && <p role="status" className="assistant-query-recording">{t('assistant.recordingHelp')}</p>}
      {error && <p role="alert" className="assistant-query-error">{error}</p>}
      {(conversation.length > 0 || pending) && <div className="assistant-query-conversation" role="log" aria-label={t('assistant.conversation')} aria-live="polite" aria-relevant="additions text">
        {conversation.map(turn => <article className="assistant-query-turn" key={turn.id}>
          <div className="assistant-query-message assistant-query-user-message"><span>{t('assistant.userMessage')}</span><p>{turn.question}</p></div>
          <div className="assistant-query-message assistant-query-reply-message"><span>{t('assistant.assistantMessage')}</span>
            {turn.state === 'pending' && <p role="status" className="assistant-query-pending">{t('assistant.pendingAnswer')}</p>}
            {turn.state === 'error' && <p role="alert" className="assistant-query-error">{turn.error}</p>}
            {turn.state === 'answered' && turn.localCapabilities && <>
              <p>{t('assistant.capabilitiesAnswer')}</p>
              <div className="assistant-query-examples" aria-label={t('assistant.examples')}>
                {(['assistant.example.commitments', 'assistant.example.visits', 'assistant.example.calls', 'assistant.example.lastCall'] as const).map(key => (
                  <button type="button" key={key} onClick={() => { const example = t(key); setQueryText(example); void submitText(example) }} disabled={pending || recording}>{t(key)}</button>
                ))}
              </div>
            </>}
            {turn.state === 'answered' && turn.answer && renderAnswer(turn.answer)}
          </div>
        </article>)}
        {pending && pendingQuestion === null && <div className="assistant-query-message assistant-query-reply-message" role="status"><span>{t('assistant.assistantMessage')}</span><p className="assistant-query-pending">{t('assistant.pendingAnswer')}</p></div>}
        <div ref={conversationEnd} />
      </div>}
    </section>
  )
}

export default AssistantQueryPanel

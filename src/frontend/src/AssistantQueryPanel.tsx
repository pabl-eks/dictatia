import { FormEvent, useCallback, useEffect, useRef, useState } from 'react'
import './AssistantQueryPanel.css'
import { useLocalization } from './localization'
import { useAssistantQuerySession, type AssistantConversationTurn, type AssistantQueryAppliedPeriod, type AssistantQueryItem, type AssistantQueryResponse } from './AssistantQuerySession'

type Problem = { code?: string; transcribedQueryText?: string }

class AssistantSessionExpiredError extends Error {}

const MAX_RECORDING_MILLISECONDS = 60_000
const MAX_AUDIO_UPLOAD_BYTES = 25_000_000
const AUDIO_MIME_TYPES = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
const SILENCE_DETECTION_INTERVAL_MILLISECONDS = 100
const SILENCE_STOP_AFTER_MILLISECONDS = 1_500
const VOICE_ACTIVITY_RMS_THRESHOLD = 0.018
const MAX_VISIBLE_TURNS = 40

function getTimeZoneId() {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined } catch { return undefined }
}

export function AssistantQueryPanel() {
  const { t, formatDate, formatNumber } = useLocalization()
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
  const followConversation = useRef(false)

  const addTurn = useCallback((turn: AssistantConversationTurn) => setConversation(current => [...current, turn].slice(-MAX_VISIBLE_TURNS)), [setConversation])
  const updateTurn = useCallback((id: number, update: Partial<AssistantConversationTurn>) => setConversation(current => current.map(turn => turn.id === id ? { ...turn, ...update } : turn)), [setConversation])
  const shouldFollowLatestMessage = () => window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 240

  useEffect(() => {
    if (!followConversation.current) return
    followConversation.current = false
    const reducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches
    conversationEnd.current?.scrollIntoView?.({ behavior: reducedMotion ? 'auto' : 'smooth', block: 'nearest' })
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

  const periodSummary = (period?: AssistantQueryAppliedPeriod | null) => {
    if (!period) return null
    const unitNames = {
      DAY: { singular: 'assistant.period.unit.day', plural: 'assistant.period.unit.days' },
      WEEK: { singular: 'assistant.period.unit.week', plural: 'assistant.period.unit.weeks' },
      MONTH: { singular: 'assistant.period.unit.month', plural: 'assistant.period.unit.months' },
      QUARTER: { singular: 'assistant.period.unit.quarter', plural: 'assistant.period.unit.quarters' },
      YEAR: { singular: 'assistant.period.unit.year', plural: 'assistant.period.unit.years' },
    } as const
    const calendarPeriods = {
      current: {
        DAY: 'assistant.period.calendar.current.day', WEEK: 'assistant.period.calendar.current.week',
        MONTH: 'assistant.period.calendar.current.month', QUARTER: 'assistant.period.calendar.current.quarter', YEAR: 'assistant.period.calendar.current.year',
      },
      previous: {
        DAY: 'assistant.period.calendar.previous.day', WEEK: 'assistant.period.calendar.previous.week',
        MONTH: 'assistant.period.calendar.previous.month', QUARTER: 'assistant.period.calendar.previous.quarter', YEAR: 'assistant.period.calendar.previous.year',
      },
      next: {
        DAY: 'assistant.period.calendar.next.day', WEEK: 'assistant.period.calendar.next.week',
        MONTH: 'assistant.period.calendar.next.month', QUARTER: 'assistant.period.calendar.next.quarter', YEAR: 'assistant.period.calendar.next.year',
      },
    } as const
    if (period.kind === 'CALENDAR_PERIOD' && period.unit) {
      const direction = period.direction === 'PAST' ? 'previous' : period.direction === 'FUTURE' ? 'next' : 'current'
      return t(calendarPeriods[direction][period.unit])
    }
    if (period.kind === 'ROLLING_WINDOW' && period.amount && period.unit) {
      const unit = t(period.amount === 1 ? unitNames[period.unit].singular : unitNames[period.unit].plural)
      return t(period.direction === 'FUTURE' ? 'assistant.period.futureWindow' : 'assistant.period.pastWindow', {
        count: formatNumber(period.amount), unit,
      })
    }
    if (period.fromDate && period.toDate) {
      const from = formatDate(new Date(`${period.fromDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })
      const to = formatDate(new Date(`${period.toDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })
      return period.fromDate === period.toDate
        ? t('assistant.period.singleDate', { date: from })
        : t('assistant.period.absoluteRange', { from, to })
    }
    if (period.fromDate) return t('assistant.period.fromDate', { date: formatDate(new Date(`${period.fromDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' }) })
    if (period.toDate) return t('assistant.period.throughDate', { date: formatDate(new Date(`${period.toDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' }) })
    return null
  }

  const assistantAnswerText = (value: AssistantQueryResponse) => {
    if (value.intent === 'CAPABILITY_DISCOVERY') return t('assistant.capabilitiesAnswer')
    let answer = ''
    if (value.status === 'PROPOSAL_REQUIRED' || value.clarificationCode === 'RECORD_REVIEW_REQUIRED')
      answer = t('assistant.answer.proposalRequired')
    else if (value.status === 'CLARIFICATION') {
      switch (value.clarificationCode) {
        case 'AMBIGUOUS_CUSTOMER': answer = t('assistant.answer.ambiguousCustomer'); break
        case 'TEMPORAL_REFERENCE_UNRESOLVED': answer = t('assistant.answer.temporalUnresolved'); break
        case 'AMBIGUOUS_INTENT': answer = t('assistant.answer.ambiguousIntent'); break
        case 'UNSUPPORTED_INTENT':
        case 'INVALID_INTENT_RESPONSE': answer = t('assistant.answer.unsupported'); break
        default: answer = t('assistant.answer.ambiguousIntent'); break
      }
    } else {
      switch (value.intent) {
        case 'PENDING_COMMITMENTS':
          answer = value.total === 0 ? t('assistant.answer.noCommitments')
            : t(value.scope === 'PERSONAL' ? 'assistant.answer.commitmentsPersonal' : 'assistant.answer.commitmentsTeam', { count: value.total })
          break
        case 'RECENT_VISITS':
          answer = value.total === 0 ? t('assistant.answer.noRecentVisits') : t('assistant.answer.recentVisits', { count: value.total }); break
        case 'RECENT_CALLS':
          answer = value.total === 0 ? t('assistant.answer.noRecentCalls') : t('assistant.answer.recentCalls', { count: value.total }); break
        case 'UPCOMING_ACTIVITIES':
          answer = value.total === 0 ? t('assistant.answer.noUpcomingActivities') : t('assistant.answer.upcomingActivities', { count: value.total }); break
        case 'CUSTOMER_LAST_VISIT': {
          const visit = value.items.find(item => item.recordType === 'ACTIVITY' && item.startsAtUtc)
          answer = visit?.startsAtUtc
            ? t('assistant.answer.customerLastVisit', { date: formatDate(visit.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })
            : t('assistant.answer.noCustomerLastVisit')
          break
        }
        case 'CUSTOMER_LAST_CALL': {
          const call = value.items.find(item => item.recordType === 'ACTIVITY' && item.startsAtUtc)
          answer = call?.startsAtUtc
            ? t('assistant.answer.customerLastCall', { date: formatDate(call.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })
            : t('assistant.answer.noCustomerLastCall')
          break
        }
        case 'CUSTOMER_ACTIVITY_GAPS':
          answer = value.total === 0 ? t('assistant.answer.noCustomerGaps') : t('assistant.answer.customerGaps', { count: value.total }); break
        default:
          answer = t('assistant.answer.generic', { count: value.total }); break
      }
    }
    const period = periodSummary(value.appliedPeriod)
    if (!period) return answer
    if (value.intent === 'PENDING_COMMITMENTS' && value.total === 0)
      return t('assistant.answer.noCommitmentsDuringPeriod', { period })
    return t('assistant.answer.withAppliedPeriod', { answer, period })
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
      const date = item.startsAtUtc ? formatDate(item.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) : 'ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â'
      return t('assistant.item.activityMeta', { status, date })
    }
    if (item.status) return t('assistant.item.customerMeta', { status: t(item.status === 'ACTIVE' ? 'common.active' : 'common.inactive') })
    return null
  }

  const renderAnswer = (value: AssistantQueryResponse) => <div className="assistant-query-answer">
    <p className="assistant-query-answer-text">{assistantAnswerText(value)}</p>
    {value.intent === 'CAPABILITY_DISCOVERY' && <div className="assistant-query-examples" aria-label={t('assistant.examples')}>
      {(['assistant.example.commitments', 'assistant.example.visits', 'assistant.example.calls', 'assistant.example.lastCall'] as const).map(key => (
        <button type="button" key={key} onClick={() => { const example = t(key); void submitText(example) }} disabled={pending || recording}>{t(key)}</button>
      ))}
    </div>}
    {value.items.length > 0 && <ul className="assistant-query-results">
      {value.items.map((item, index) => <li key={`${item.recordType}:${item.recordId}`}>
        <a href={item.href}>{item.title}</a>
        <p>{assistantItemMeta(item)}</p>
        {value.status === 'CLARIFICATION' && value.clarificationCode === 'AMBIGUOUS_CUSTOMER' && item.recordType === 'CUSTOMER' &&
          <button type="button" className="secondary-button" onClick={() => void submitText(t('assistant.customerOrdinalQuestion', { ordinal: formatNumber(index + 1) }))} disabled={pending || recording}>
            {t('assistant.selectCustomerCandidate', { customer: item.title })}
          </button>}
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
      if (response.status === 401) {
        clearConversation()
        throw new AssistantSessionExpiredError(t('auth.sessionUnverified'))
      }
      throw new Error(t('auth.sessionUnverified'))
    }
    const body = await response.json() as { token?: string }
    if (!body.token) throw new Error(t('auth.sessionUnverified'))
    return body.token
  }, [clearConversation, t])

  const readProblem = useCallback(async (response: Response): Promise<Problem> => {
    try { return await response.json() as Problem } catch { return {} }
  }, [])

  const failureMessage = useCallback((problem: Problem, voice = false) => {
    if (problem.code === 'csrf_validation_failed') return t('error.assistantCsrfFailed')
    if (problem.code === 'rate_limited') return t('error.assistantRateLimited')
    if (problem.code === 'forbidden') return t('error.assistantPermissionDenied')
    if (problem.code === 'assistant_query_unavailable' || problem.code === 'assistant_query_transcription_unavailable') return t('error.assistantUnavailable')
    if (problem.code === 'assistant_query_timeout' || problem.code === 'assistant_query_transcription_timeout') return t('error.assistantTimeout')
    if (problem.code === 'validation_error' || problem.code === 'invalid_json') return t('error.assistantQueryInvalid')
    if (problem.code === 'assistant_query_provider_failure' || problem.code === 'internal_error') return t('error.assistantFailed')
    if (problem.code === 'assistant_query_transcription_failure') return t('error.assistantTranscriptionFailed')
    return voice ? t('error.assistantTranscriptionFailed') : t('error.assistantFailed')
  }, [t])

  const runTextQuestion = useCallback(async (question: string, turnId: number,
    contextSnapshot: AssistantConversationTurn['retryContext']) => {
    const generation = ++requestGeneration.current
    setPending(true)
    setPendingQuestion(question)
    setError(null)
    updateTurn(turnId, { state: 'pending', error: undefined, retryable: false })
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
          ...(contextSnapshot ? { conversationContext: contextSnapshot } : {}),
        }),
        signal: controller.signal,
      })
      if (!response.ok) {
        const problem = await readProblem(response)
        if (response.status === 401) {
          clearConversation()
          throw new AssistantSessionExpiredError(t('auth.sessionUnverified'))
        }
        const retryable = [408, 429, 502, 503, 504].includes(response.status) || problem.code === 'csrf_validation_failed'
        throw Object.assign(new Error(failureMessage(problem)), { retryable })
      }
      const result = await response.json() as AssistantQueryResponse
      if (generation !== requestGeneration.current) return
      if (result.status === 'ANSWER') setSemanticContext(result.conversationContext)
      else if (result.status === 'CLARIFICATION' && result.conversationContext) setSemanticContext(result.conversationContext)
      updateTurn(turnId, { state: 'answered', answer: result, retryContext: undefined, retryable: false })
    } catch (caught) {
      if (generation === requestGeneration.current) {
        if (caught instanceof AssistantSessionExpiredError) {
          clearConversation()
          setError(caught.message)
          return
        }
        const failure = caught as Error & { retryable?: boolean }
        updateTurn(turnId, {
          state: 'error',
          error: failure instanceof Error ? failure.message : t('error.assistantFailed'),
          retryable: failure.retryable ?? true,
        })
      }
    } finally {
      if (generation === requestGeneration.current) { setPending(false); setPendingQuestion(null) }
    }
  }, [clearConversation, failureMessage, getCsrfToken, readProblem, setSemanticContext, t, updateTurn])

  const submitText = useCallback(async (text: string) => {
    const question = text.trim()
    if (!question || pending || recording) return
    const turnId = ++currentTurnId.current
    const contextSnapshot = semanticContext
    followConversation.current = shouldFollowLatestMessage()
    addTurn({ id: turnId, question, state: 'pending', retryContext: contextSnapshot })
    setQueryText('')
    if (queryInput.current) queryInput.current.style.height = 'auto'
    void runTextQuestion(question, turnId, contextSnapshot)
  }, [addTurn, pending, recording, runTextQuestion, semanticContext])

  const retryTextTurn = useCallback((turn: AssistantConversationTurn) => {
    if (pending || recording || !turn.retryable) return
    followConversation.current = shouldFollowLatestMessage()
    void runTextQuestion(turn.question, turn.id, turn.retryContext ?? null)
  }, [pending, recording, runTextQuestion])

  const submitVoice = useCallback(async (audio: Blob) => {
    if (audio.size > MAX_AUDIO_UPLOAD_BYTES) {
      setError(t('error.assistantAudioLimit'))
      return
    }
    const generation = ++requestGeneration.current
    const contextSnapshot = semanticContext
    setPending(true)
    setPendingQuestion(null)
    setError(null)
    followConversation.current = shouldFollowLatestMessage()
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
      if (contextSnapshot) form.append('conversationContext', JSON.stringify(contextSnapshot))
      const response = await fetch('/api/v1/assistant/queries/voice', {
        method: 'POST', credentials: 'include', cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf }, body: form, signal: controller.signal,
      })
      if (!response.ok) {
        const problem = await readProblem(response)
        if (response.status === 401) {
          clearConversation()
          setError(t('auth.sessionUnverified'))
          return
        }
        const message = failureMessage(problem, true)
        const transcript = response.status === 401 ? undefined : problem.transcribedQueryText?.trim()
        if (generation === requestGeneration.current && transcript) {
          const turnId = ++currentTurnId.current
          const retryable = [408, 429, 502, 503, 504].includes(response.status) || problem.code === 'csrf_validation_failed'
          addTurn({ id: turnId, question: transcript, state: 'error', error: message, retryable, retryContext: contextSnapshot })
        } else if (generation === requestGeneration.current) setError(message)
        return
      }
      const result = await response.json() as AssistantQueryResponse
      if (generation !== requestGeneration.current) return
      const question = result.transcribedQueryText?.trim()
      if (!question) {
        setError(t('error.assistantTranscriptionFailed'))
        return
      }
      const turnId = ++currentTurnId.current
      addTurn({ id: turnId, question, state: 'answered', answer: result })
      if (result.status === 'ANSWER') setSemanticContext(result.conversationContext)
      else if (result.status === 'CLARIFICATION' && result.conversationContext) setSemanticContext(result.conversationContext)
      setQueryText('')
      if (queryInput.current) queryInput.current.style.height = 'auto'
    } catch (caught) {
      if (generation === requestGeneration.current)
        setError(caught instanceof Error ? caught.message : t('error.assistantTranscriptionFailed'))
    } finally {
      if (generation === requestGeneration.current) { setPending(false); setPendingQuestion(null) }
    }
  }, [addTurn, clearConversation, failureMessage, getCsrfToken, readProblem, semanticContext, setSemanticContext, t])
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
      {recording && <p role="status" className="assistant-query-recording">{t('assistant.recordingHelp')}</p>}
      {error && <p role="alert" className="assistant-query-error">{error}</p>}
      {(conversation.length > 0 || pending) && <div className="assistant-query-conversation" role="log" aria-label={t('assistant.conversation')} aria-live="polite" aria-relevant="additions text">
        {conversation.map(turn => <article className="assistant-query-turn" key={turn.id}>
          <div className="assistant-query-message assistant-query-user-message"><span>{t('assistant.userMessage')}</span><p>{turn.question}</p></div>
          <div className="assistant-query-message assistant-query-reply-message"><span>{t('assistant.assistantMessage')}</span>
            {turn.state === 'pending' && <p role="status" className="assistant-query-pending">{t('assistant.pendingAnswer')}</p>}
            {turn.state === 'error' && <>
              <p role="alert" className="assistant-query-error">{turn.error}</p>
              {turn.retryable && <button type="button" className="assistant-query-retry" onClick={() => retryTextTurn(turn)} disabled={pending || recording}>{t('assistant.retry')}</button>}
            </>}
            {turn.state === 'answered' && turn.answer && renderAnswer(turn.answer)}
          </div>
        </article>)}
        {pending && pendingQuestion === null && <div className="assistant-query-message assistant-query-reply-message" role="status"><span>{t('assistant.assistantMessage')}</span><p className="assistant-query-pending">{t('assistant.voiceProcessing')}</p></div>}
        <div ref={conversationEnd} />
      </div>}
      <form className="assistant-query-form" onSubmit={handleSubmit}>
        <label htmlFor="assistant-query-text">{t('assistant.question')}</label>
        <textarea ref={queryInput} id="assistant-query-text" value={queryText} maxLength={2000} rows={1}
          onChange={event => {
            setQueryText(event.currentTarget.value)
            event.currentTarget.style.height = 'auto'
            event.currentTarget.style.height = `${Math.min(event.currentTarget.scrollHeight, 240)}px`
          }}
          onKeyDown={event => {
            if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing && event.nativeEvent.keyCode !== 229) {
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
    </section>
  )

}

export default AssistantQueryPanel

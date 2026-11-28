import { FormEvent, useCallback, useEffect, useLayoutEffect, useRef, useState, type MouseEvent } from 'react'
import './AssistantQueryPanel.css'
import { useLocalization } from './localization'
import { assistantResultPath } from './assistantNavigation'
import { MAX_ASSISTANT_AUDIO_UPLOAD_BYTES, useAssistantQuerySession, type AssistantConversationTurn, type AssistantQueryAppliedPeriod, type AssistantQueryItem, type AssistantQueryResponse } from './AssistantQuerySession'

const MAX_RECORDING_MILLISECONDS = 60_000
const AUDIO_MIME_TYPES = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
const SILENCE_DETECTION_INTERVAL_MILLISECONDS = 100
const SILENCE_STOP_AFTER_MILLISECONDS = 1_500
const VOICE_ACTIVITY_RMS_THRESHOLD = 0.018

export function AssistantQueryPanel({ navigate }: { navigate?: (path: string) => boolean } = {}) {
  const { t, formatDate, formatNumber } = useLocalization()
  const { conversation, semanticContext, clearConversation, queryText, setQueryText, error, setError,
    pending, pendingQuestion, scrollPosition, submitText: sendText, retryTextTurn: retry, submitVoice: sendVoice } = useAssistantQuerySession()
  const [recording, setRecording] = useState(false)
  const queryInput = useRef<HTMLTextAreaElement | null>(null)
  const conversationEnd = useRef<HTMLDivElement | null>(null)
  const followConversation = useRef(false)
  const shouldFollowLatestMessage = () => window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 240

  useLayoutEffect(() => {
    const position = scrollPosition.current
    const frame = position === null ? null : window.requestAnimationFrame(() => {
      if (window.scrollY !== position) window.scrollTo({ top: position, behavior: 'instant' })
    })
    return () => {
      if (frame !== null) window.cancelAnimationFrame(frame)
      scrollPosition.current = window.scrollY
    }
  }, [scrollPosition])

  useLayoutEffect(() => {
    const field = queryInput.current
    if (!field) return
    field.style.height = 'auto'
    if (queryText) field.style.height = `${Math.min(field.scrollHeight, 240)}px`
  }, [queryText])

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
  const captureGeneration = useRef(0)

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
        case 'RECENT_ACTIVITIES':
          answer = t('assistant.answer.completedActivities', { count: formatNumber(value.total) }); break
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
        case 'CUSTOMER_ACTIVITY_GAPS': {
          const type = value.conversationContext?.activityType
          answer = type === 'VISIT' ? t('assistant.answer.visitGaps', { count: formatNumber(value.total) })
            : type === 'CALL' ? t('assistant.answer.callGaps', { count: formatNumber(value.total) })
              : value.total === 0 ? t('assistant.answer.noCustomerGaps') : t('assistant.answer.customerGaps', { count: value.total })
          break
        }
        default:
          answer = t('assistant.answer.generic', { count: value.total }); break
      }
    }
    const period = value.status === 'ANSWER' && value.conversationContext?.unrestrictedPeriod
      ? t(value.intent === 'UPCOMING_ACTIVITIES' ? 'assistant.period.openFuture' : 'assistant.period.unrestricted')
      : periodSummary(value.appliedPeriod)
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

  const isCurrentCandidateList = (value: AssistantQueryResponse) => {
    if (!semanticContext?.pendingCustomerSelection && semanticContext?.recentExchanges?.length) return false
    const current = semanticContext?.pendingCustomerSelection ?? semanticContext
    return current?.intent === value.intent &&
      current.customerReferences.length === value.items.length &&
      current.customerReferences.every((reference, index) =>
        reference.ordinal === index + 1 && reference.customerId === value.items[index].recordId)
  }

  const renderAnswer = (value: AssistantQueryResponse) => <div className="assistant-query-answer">
    <p className="assistant-query-answer-text">{assistantAnswerText(value)}</p>
    {value.status === 'ANSWER' && value.conversationContext?.titleSearch &&
      <p>{t('assistant.titleFilter', { terms: value.conversationContext.titleSearch })}</p>}
    {value.intent === 'CAPABILITY_DISCOVERY' && <div className="assistant-query-examples" aria-label={t('assistant.examples')}>
      {(['assistant.example.commitments', 'assistant.example.visits', 'assistant.example.calls', 'assistant.example.lastCall'] as const).map(key => (
        <button type="button" key={key} onClick={() => { const example = t(key); void submitText(example) }} disabled={pending || recording}>{t(key)}</button>
      ))}
    </div>}
    {value.items.length > 0 && <ul className="assistant-query-results">
      {value.items.map((item, index) => <li key={`${item.recordType}:${item.recordId}`}>
        <a href={assistantResultPath(item)} onClick={navigateLink}>{item.title}</a>
        <p>{assistantItemMeta(item)}</p>
        {value.status === 'CLARIFICATION' && value.clarificationCode === 'AMBIGUOUS_CUSTOMER' && item.recordType === 'CUSTOMER' &&
          <button type="button" className="secondary-button" onClick={() => void submitText(t('assistant.customerOrdinalQuestion', { ordinal: formatNumber(index + 1) }))} disabled={pending || recording || !isCurrentCandidateList(value)}>
            {t('assistant.selectCustomerCandidate', { customer: item.title })}
          </button>}
      </li>)}
    </ul>}
    {value.hasMore && <p className="assistant-query-more">
      {value.conversationContext?.resultLimit && value.items.length < value.total
        ? t('assistant.showingResults', { shown: formatNumber(value.items.length), total: formatNumber(value.total) })
        : t('assistant.moreResults')}
    </p>}
    {value.status === 'PROPOSAL_REQUIRED' && <p><a href="/private-notes" onClick={navigateLink}>{t('assistant.openPrivateNotes')}</a></p>}
  </div>

  const resetConversation = () => {
    followConversation.current = false
    captureGeneration.current += 1
    clearConversation()
    if (window.scrollY) window.scrollTo({ top: 0, behavior: 'instant' })
  }

  const navigateLink = (event: MouseEvent<HTMLAnchorElement>) => {
    if (!navigate || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    const target = event.currentTarget.getAttribute('href')
    if (!target) return
    event.preventDefault()
    navigate(target)
  }

  const submitText = (text: string) => {
    if (pending || recording) return
    followConversation.current = shouldFollowLatestMessage()
    sendText(text)
  }

  const retryTextTurn = (turn: AssistantConversationTurn) => {
    if (pending || recording) return
    followConversation.current = shouldFollowLatestMessage()
    retry(turn)
  }

  const submitVoice = useCallback((audio: Blob) => {
    followConversation.current = shouldFollowLatestMessage()
    void sendVoice(audio)
  }, [sendVoice])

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
    const generation = ++captureGeneration.current
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      if (generation !== captureGeneration.current) {
        stream.getTracks().forEach(track => track.stop())
        return
      }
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
        if (audio.size > MAX_ASSISTANT_AUDIO_UPLOAD_BYTES) setError(t('error.assistantAudioLimit'))
        else if (audio.size > 0) void submitVoice(audio)
        else setError(t('error.assistantAudioEmpty'))
      }, { once: true })
      recorder.start()
      setRecording(true)
      startSilenceDetection(stream)
      recordingTimer.current = window.setTimeout(stopRecording, MAX_RECORDING_MILLISECONDS)
    } catch {
      if (generation !== captureGeneration.current) return
      stopSilenceDetection()
      recordingStream.current?.getTracks().forEach(track => track.stop())
      recordingStream.current = null
      setError(t('error.assistantMicrophoneUnavailable'))
    }
  }, [startSilenceDetection, stopRecording, stopSilenceDetection, submitVoice, t])

  useEffect(() => () => {
    captureGeneration.current += 1
    if (recordingTimer.current !== null) window.clearTimeout(recordingTimer.current)
    stopSilenceDetection()
    if (mediaRecorder.current?.state === 'recording') {
      discardRecordingOnStop.current = true
      mediaRecorder.current.stop()
    }
    recordingStream.current?.getTracks().forEach(track => track.stop())
  }, [stopSilenceDetection])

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
        <button type="button" className="assistant-query-reset" onClick={resetConversation} disabled={recording || (conversation.length === 0 && !pending && !queryText && !error)}>{t('assistant.conversationReset')}</button>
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

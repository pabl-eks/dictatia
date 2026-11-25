import { FormEvent, useCallback, useEffect, useRef, useState } from 'react'
import './AssistantQueryPanel.css'
import { Phrase, useLocalization } from './localization'

type AssistantQueryItem = {
  recordType: 'COMMITMENT' | 'ACTIVITY' | 'CUSTOMER'
  recordId: string
  title: string
  detail: string | null
  dueDate: string | null
  startsAtUtc: string | null
  status: string | null
  href: string
}

type AssistantQueryResponse = {
  status: 'ANSWER' | 'CLARIFICATION' | 'PROPOSAL_REQUIRED'
  intent: string
  scope: 'PERSONAL' | 'TEAM' | null
  answerText: string
  asOfUtc: string
  items: AssistantQueryItem[]
  total: number
  hasMore: boolean
  clarificationCode: string | null
  transcribedQueryText: string | null
}

type Problem = { code?: string }

const MAX_RECORDING_MILLISECONDS = 60_000
const MAX_AUDIO_UPLOAD_BYTES = 25_000_000
const AUDIO_MIME_TYPES = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
const SILENCE_DETECTION_INTERVAL_MILLISECONDS = 100
const SILENCE_STOP_AFTER_MILLISECONDS = 1_500
const VOICE_ACTIVITY_RMS_THRESHOLD = 0.018

function getTimeZoneId() {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined } catch { return undefined }
}

export function AssistantQueryPanel() {
  const { t, formatDate } = useLocalization()
  const [queryText, setQueryText] = useState('')
  const [answer, setAnswer] = useState<AssistantQueryResponse | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [pending, setPending] = useState(false)
  const [recording, setRecording] = useState(false)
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
      case 'UPCOMING_ACTIVITIES':
        return value.total === 0 ? t('assistant.answer.noUpcomingActivities') : t('assistant.answer.upcomingActivities', { count: value.total })
      case 'CUSTOMER_LAST_VISIT': {
        const visit = value.items.find(item => item.recordType === 'ACTIVITY' && item.startsAtUtc)
        return visit?.startsAtUtc
          ? t('assistant.answer.customerLastVisit', { date: formatDate(visit.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })
          : t('assistant.answer.noCustomerLastVisit')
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

  const getCsrfToken = useCallback(async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store' })
    if (!response.ok) throw new Error(t('auth.sessionUnverified'))
    const body = await response.json() as { token?: string }
    if (!body.token) throw new Error(t('auth.sessionUnverified'))
    return body.token
  }, [t])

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
    setPending(true)
    setError(null)
    setAnswer(null)
    try {
      const csrf = await getCsrfToken()
      const response = await fetch('/api/v1/assistant/queries', {
        method: 'POST',
        credentials: 'include',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({ queryText: text, timeZoneId: getTimeZoneId() }),
      })
      if (!response.ok) throw new Error(await readFailure(response))
      setAnswer(await response.json() as AssistantQueryResponse)
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : t('error.assistantFailed'))
    } finally {
      setPending(false)
    }
  }, [getCsrfToken, readFailure, t])

  const submitVoice = useCallback(async (audio: Blob) => {
    if (audio.size > MAX_AUDIO_UPLOAD_BYTES) {
      setError(t('error.assistantAudioLimit'))
      return
    }
    setPending(true)
    setError(null)
    setAnswer(null)
    try {
      const csrf = await getCsrfToken()
      const form = new FormData()
      const mediaType = audio.type || 'audio/webm'
      const extension = mediaType.startsWith('audio/mp4') ? 'm4a' : mediaType.startsWith('audio/wav') ? 'wav' : 'webm'
      form.append('audio', audio, `assistant-query.${extension}`)
      const timeZoneId = getTimeZoneId()
      if (timeZoneId) form.append('timeZoneId', timeZoneId)
      const response = await fetch('/api/v1/assistant/queries/voice', {
        method: 'POST', credentials: 'include', cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf }, body: form,
      })
      if (!response.ok) throw new Error(await readFailure(response))
      const result = await response.json() as AssistantQueryResponse
      setAnswer(result)
      if (result.transcribedQueryText) setQueryText(result.transcribedQueryText)
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : t('error.assistantTranscriptionFailed'))
    } finally {
      setPending(false)
    }
  }, [getCsrfToken, readFailure, t])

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
          <h2 id="assistant-query-title"><Phrase source={"Ask the CRM"} /></h2>
          <p>{t('assistant.suggestions')}</p>
        </div>
      </div>
      <form className="assistant-query-form" onSubmit={handleSubmit}>
        <label htmlFor="assistant-query-text"><Phrase source={"Your question"} /></label>
        <textarea id="assistant-query-text" value={queryText} maxLength={2000} rows={3}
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
            ? <button type="button" className="assistant-query-secondary" onClick={stopRecording} disabled={pending}><Phrase source={"Stop recording"} /></button>
            : <button type="button" className="assistant-query-secondary" onClick={() => void startRecording()} disabled={pending}><Phrase source={"Ask by voice"} /></button>}
        </div>
      </form>
      {recording && <p role="status" className="assistant-query-recording"><Phrase source={"Recording a question. It will be sent for transcription when you stop, and is not saved."} /></p>}
      {pending && <p role="status" className="assistant-query-pending"><Phrase source={"Processing your question…"} /></p>}
      {error && <p role="alert" className="assistant-query-error">{error}</p>}
      {answer && <div className="assistant-query-answer" aria-live="polite">
        <p className="assistant-query-answer-text">{assistantAnswerText(answer)}</p>
        {answer.transcribedQueryText && <p className="assistant-query-transcript"><span><Phrase source={"Recognized question:"} /></span> {answer.transcribedQueryText}</p>}
        {answer.items.length > 0 && <ul className="assistant-query-results">
          {answer.items.map(item => <li key={`${item.recordType}:${item.recordId}`}>
            <a href={item.href}>{item.title}</a>
            <p>{assistantItemMeta(item)}</p>
          </li>)}
        </ul>}
        {answer.hasMore && <p className="assistant-query-more"><Phrase source={"There are more results. Narrow the question to see a smaller set."} /></p>}
        {answer.status === 'PROPOSAL_REQUIRED' && <p><a href="/private-notes"><Phrase source={"Open Private Notes to start the human review flow."} /></a></p>}
      </div>}
    </section>
  )
}

export default AssistantQueryPanel

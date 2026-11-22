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

function getTimeZoneId() {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined } catch { return undefined }
}

async function getCsrfToken() {
  const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store' })
  if (!response.ok) throw new Error(t('auth.sessionUnverified'))
  const body = await response.json() as { token?: string }
  if (!body.token) throw new Error(t('auth.sessionUnverified'))
  return body.token
}

async function readFailure(response: Response) {
  let problem: Problem = {}
  try { problem = await response.json() as Problem } catch { /* Use the safe status message below. */ }
  if (problem.code === 'rate_limited') return 'The assistant is temporarily rate limited. Please try again shortly.'
  if (problem.code === 'forbidden') return 'Your account does not have permission to read the requested CRM information.'
  if (problem.code === 'assistant_query_unavailable' || problem.code === 'assistant_query_transcription_unavailable') return 'The assistant is temporarily unavailable.'
  if (problem.code === 'assistant_query_timeout' || problem.code === 'assistant_query_transcription_timeout') return 'The assistant took too long to respond. Please try again.'
  if (problem.code === 'validation_error' || problem.code === 'invalid_json') return 'The question or recording was not accepted. Check it and try again.'
  if (problem.code === 'assistant_query_transcription_failure') return 'The recording could not be transcribed. Try a shorter recording or type the question.'
  return 'The assistant could not answer that request. Please try again.'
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
  const discardRecordingOnStop = useRef(false)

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
      setError(caught instanceof Error ? caught.message : 'The assistant could not answer that request.')
    } finally {
      setPending(false)
    }
  }, [])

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
      setError(caught instanceof Error ? caught.message : 'The recording could not be processed.')
    } finally {
      setPending(false)
    }
  }, [])

  const stopRecording = useCallback(() => {
    if (recordingTimer.current !== null) window.clearTimeout(recordingTimer.current)
    recordingTimer.current = null
    if (mediaRecorder.current?.state === 'recording') mediaRecorder.current.stop()
  }, [])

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
      recordingTimer.current = window.setTimeout(stopRecording, MAX_RECORDING_MILLISECONDS)
    } catch {
      recordingStream.current?.getTracks().forEach(track => track.stop())
      recordingStream.current = null
      setError(t('error.assistantMicrophoneUnavailable'))
    }
  }, [stopRecording, submitVoice])

  useEffect(() => () => {
    if (recordingTimer.current !== null) window.clearTimeout(recordingTimer.current)
    if (mediaRecorder.current?.state === 'recording') {
      discardRecordingOnStop.current = true
      mediaRecorder.current.stop()
    }
    recordingStream.current?.getTracks().forEach(track => track.stop())
  }, [])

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
          <p><Phrase source={"Ask about pending commitments, recent visits, or customers without recent activity."} /></p>
        </div>
      </div>
      <form className="assistant-query-form" onSubmit={handleSubmit}>
        <label htmlFor="assistant-query-text"><Phrase source={"Your question"} /></label>
        <textarea id="assistant-query-text" value={queryText} maxLength={2000} rows={3}
          onChange={event => setQueryText(event.currentTarget.value)} placeholder={t('assistant.exampleQuestion')} disabled={pending || recording} />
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
        <p className="assistant-query-answer-text">{answer.answerText}</p>
        {answer.transcribedQueryText && <p className="assistant-query-transcript"><span><Phrase source={"Recognized question:"} /></span> {answer.transcribedQueryText}</p>}
        {answer.items.length > 0 && <ul className="assistant-query-results">
          {answer.items.map(item => <li key={`${item.recordType}:${item.recordId}`}>
            <a href={item.href}>{item.title}</a>
            {item.detail && <p>{item.detail}</p>}
            {item.dueDate && <p>{t('calendar.due')} {formatDate(new Date(`${item.dueDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })}</p>}
            {item.startsAtUtc && <p>{formatDate(item.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' })}</p>}
          </li>)}
        </ul>}
        {answer.hasMore && <p className="assistant-query-more"><Phrase source={"There are more results. Narrow the question to see a smaller set."} /></p>}
        {answer.status === 'PROPOSAL_REQUIRED' && <p><a href="/private-notes"><Phrase source={"Open Private Notes to start the human review flow."} /></a></p>}
      </div>}
    </section>
  )
}

export default AssistantQueryPanel

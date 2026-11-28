import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { useLocalization } from './localization'

export type AssistantQueryItem = {
  recordType: 'COMMITMENT' | 'ACTIVITY' | 'CUSTOMER'
  recordId: string
  title: string
  detail: string | null
  dueDate: string | null
  startsAtUtc: string | null
  status: string | null
  href: string
  customerId: string | null
}

export type AssistantQueryConversationContext = {
  intent: string
  scope: 'PERSONAL' | 'TEAM'
  fromDate: string | null
  toDate: string | null
  activityType: 'VISIT' | 'CALL' | null
  customerReferences: { ordinal: number; customerId: string }[]
  overdueOnly: boolean
  customerFilterId: string | null
  rangeKind: 'NONE' | 'CALENDAR_PERIOD' | 'ROLLING_WINDOW' | 'ABSOLUTE_RANGE' | 'RELATIVE_POINT' | 'MODIFIED_RANGE'
  rangeDirection: 'CURRENT' | 'PAST' | 'FUTURE' | null
  rangeUnit: 'DAY' | 'WEEK' | 'MONTH' | 'QUARTER' | 'YEAR' | null
  rangeAmount: number | null
  recentExchanges?: { intent: string; scope: 'PERSONAL' | 'TEAM'; total: number; hasMore: boolean; overdueOnly: boolean }[] | null
  pendingCustomerSelection?: AssistantQueryConversationContext | null
  unrestrictedPeriod?: boolean
  titleSearch?: string | null
  resultLimit?: number | null
  sortOrder?: 'ASC' | 'DESC' | null
}

export type AssistantQueryAppliedPeriod = {
  kind: 'CALENDAR_PERIOD' | 'ROLLING_WINDOW' | 'ABSOLUTE_RANGE' | 'RELATIVE_POINT' | 'MODIFIED_RANGE'
  direction: 'CURRENT' | 'PAST' | 'FUTURE' | null
  unit: 'DAY' | 'WEEK' | 'MONTH' | 'QUARTER' | 'YEAR' | null
  amount: number | null
  fromDate: string | null
  toDate: string | null
}

export type AssistantQueryResponse = {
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
  conversationContext: AssistantQueryConversationContext | null
  appliedPeriod?: AssistantQueryAppliedPeriod | null
}

export type AssistantConversationTurn = {
  id: number
  question: string
  answer?: AssistantQueryResponse
  state: 'pending' | 'answered' | 'error'
  error?: string
  retryable?: boolean
  retryContext?: AssistantQueryConversationContext | null
}

type Problem = { code?: string; transcribedQueryText?: string }

class AssistantSessionExpiredError extends Error {}

export const MAX_ASSISTANT_AUDIO_UPLOAD_BYTES = 25_000_000
const MAX_VISIBLE_TURNS = 40

function getTimeZoneId() {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || undefined } catch { return undefined }
}

function useConversation(onSessionExpired?: () => void) {
  const { t } = useLocalization()
  const [conversation, setConversation] = useState<AssistantConversationTurn[]>([])
  const [semanticContext, setSemanticContext] = useState<AssistantQueryConversationContext | null>(null)
  const [queryText, setQueryText] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [pending, setPending] = useState(false)
  const [pendingQuestion, setPendingQuestion] = useState<string | null>(null)
  const scrollPosition = useRef<number | null>(null)
  const currentTurnId = useRef(0)
  const requestGeneration = useRef(0)
  const activeRequest = useRef<AbortController | null>(null)

  const addTurn = useCallback((turn: AssistantConversationTurn) => setConversation(current => [...current, turn].slice(-MAX_VISIBLE_TURNS)), [])
  const updateTurn = useCallback((id: number, update: Partial<AssistantConversationTurn>) => setConversation(current => current.map(turn => turn.id === id ? { ...turn, ...update } : turn)), [])
  const cancelRequest = useCallback(() => {
    requestGeneration.current += 1
    activeRequest.current?.abort()
    activeRequest.current = null
  }, [])
  useEffect(() => cancelRequest, [cancelRequest])

  const clearConversation = useCallback(() => {
    cancelRequest()
    currentTurnId.current = 0
    scrollPosition.current = null
    setConversation([])
    setSemanticContext(null)
    setQueryText('')
    setError(null)
    setPending(false)
    setPendingQuestion(null)
  }, [cancelRequest])

  const getCsrfToken = useCallback(async (signal: AbortSignal) => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store', signal })
    if (!response.ok) {
      if (response.status === 401) {
        throw new AssistantSessionExpiredError(t('auth.sessionUnverified'))
      }
      throw new Error(t('auth.sessionUnverified'))
    }
    const body = await response.json() as { token?: string }
    if (!body.token) throw new Error(t('auth.sessionUnverified'))
    return body.token
  }, [t])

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
      const csrf = await getCsrfToken(controller.signal)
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
      if (generation !== requestGeneration.current) return
      if (!response.ok) {
        const problem = await readProblem(response)
        if (response.status === 401) throw new AssistantSessionExpiredError(t('auth.sessionUnverified'))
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
          onSessionExpired?.()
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
      if (generation === requestGeneration.current) { activeRequest.current = null; setPending(false); setPendingQuestion(null) }
    }
  }, [clearConversation, failureMessage, getCsrfToken, onSessionExpired, readProblem, t, updateTurn])

  const submitText = useCallback((text: string) => {
    const question = text.trim()
    if (!question || activeRequest.current) return
    const turnId = ++currentTurnId.current
    const contextSnapshot = semanticContext
    addTurn({ id: turnId, question, state: 'pending', retryContext: contextSnapshot })
    setQueryText('')
    void runTextQuestion(question, turnId, contextSnapshot)
  }, [addTurn, runTextQuestion, semanticContext])

  const retryTextTurn = useCallback((turn: AssistantConversationTurn) => {
    if (activeRequest.current || !turn.retryable) return
    void runTextQuestion(turn.question, turn.id, turn.retryContext ?? null)
  }, [runTextQuestion])

  const submitVoice = useCallback(async (audio: Blob) => {
    if (activeRequest.current) return
    if (audio.size > MAX_ASSISTANT_AUDIO_UPLOAD_BYTES) {
      setError(t('error.assistantAudioLimit'))
      return
    }
    const generation = ++requestGeneration.current
    const contextSnapshot = semanticContext
    setPending(true)
    setPendingQuestion(null)
    setError(null)
    const controller = new AbortController()
    activeRequest.current = controller
    try {
      const csrf = await getCsrfToken(controller.signal)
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
      if (generation !== requestGeneration.current) return
      if (!response.ok) {
        const problem = await readProblem(response)
        if (response.status === 401) throw new AssistantSessionExpiredError(t('auth.sessionUnverified'))
        const message = failureMessage(problem, true)
        const transcript = problem.transcribedQueryText?.trim()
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
    } catch (caught) {
      if (generation !== requestGeneration.current) return
      if (caught instanceof AssistantSessionExpiredError) {
        clearConversation()
        setError(caught.message)
        onSessionExpired?.()
      } else setError(caught instanceof Error ? caught.message : t('error.assistantTranscriptionFailed'))
    } finally {
      if (generation === requestGeneration.current) { activeRequest.current = null; setPending(false); setPendingQuestion(null) }
    }
  }, [addTurn, clearConversation, failureMessage, getCsrfToken, onSessionExpired, readProblem, semanticContext, t])
  return { conversation, semanticContext, queryText, setQueryText, error, setError, pending, pendingQuestion,
    scrollPosition, clearConversation, submitText, retryTextTurn, submitVoice }
}

const AssistantQuerySession = createContext<ReturnType<typeof useConversation> | null>(null)

export function AssistantQuerySessionProvider({ children, onSessionExpired }: { children: ReactNode; onSessionExpired?: () => void }) {
  const value = useConversation(onSessionExpired)
  return <AssistantQuerySession.Provider value={value}>{children}</AssistantQuerySession.Provider>
}

export function useAssistantQuerySession() {
  const value = useContext(AssistantQuerySession)
  if (!value) throw new Error('AssistantQuerySessionProvider is required.')
  return value
}

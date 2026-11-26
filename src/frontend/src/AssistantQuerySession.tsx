import { createContext, useContext, useMemo, useState } from 'react'
import type { Dispatch, ReactNode, SetStateAction } from 'react'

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
}

export type AssistantConversationTurn = {
  id: number
  question: string
  answer?: AssistantQueryResponse
  state: 'pending' | 'answered' | 'error'
  error?: string
  localCapabilities?: boolean
}

type AssistantQuerySessionValue = {
  conversation: AssistantConversationTurn[]
  setConversation: Dispatch<SetStateAction<AssistantConversationTurn[]>>
  semanticContext: AssistantQueryConversationContext | null
  setSemanticContext: Dispatch<SetStateAction<AssistantQueryConversationContext | null>>
  clearConversation: () => void
}

const AssistantQuerySession = createContext<AssistantQuerySessionValue | null>(null)

export function AssistantQuerySessionProvider({ children }: { children: ReactNode }) {
  const [conversation, setConversation] = useState<AssistantConversationTurn[]>([])
  const [semanticContext, setSemanticContext] = useState<AssistantQueryConversationContext | null>(null)
  const value = useMemo(() => ({
    conversation,
    setConversation,
    semanticContext,
    setSemanticContext,
    clearConversation: () => { setConversation([]); setSemanticContext(null) },
  }), [conversation, semanticContext])

  return <AssistantQuerySession.Provider value={value}>{children}</AssistantQuerySession.Provider>
}

export function useAssistantQuerySession() {
  const value = useContext(AssistantQuerySession)
  if (!value) throw new Error('AssistantQuerySessionProvider is required.')
  return value
}

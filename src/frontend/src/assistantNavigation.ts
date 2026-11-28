import { useEffect, useRef } from 'react'
import { activityDetailPath, isRecordId } from './activityNavigation'
import type { AssistantQueryItem } from './AssistantQuerySession'

export function assistantResultPath(item: AssistantQueryItem): string {
  if (item.recordType === 'ACTIVITY')
    return item.customerId && isRecordId(item.customerId) && isRecordId(item.recordId)
      ? activityDetailPath(item.customerId, item.recordId) + '&from=assistant' : '/activities'
  if (item.recordType === 'COMMITMENT')
    return isRecordId(item.recordId) ? '/commitments?commitmentId=' + item.recordId + '&from=assistant' : '/commitments'
  return isRecordId(item.recordId) ? '/customers/' + item.recordId + '?from=assistant' : '/customers'
}

export function isFromAssistant(path: string) {
  return new URLSearchParams(path.split('?')[1]).get('from') === 'assistant'
}

export function useSelectedRecordFocus(key?: string | null) {
  const heading = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    const element = heading.current
    if (!key || !element || document.querySelector('[role="dialog"], [aria-modal="true"]')) return
    element.focus({ preventScroll: true })
    const { top, bottom } = element.getBoundingClientRect()
    if (top < 0 || bottom > window.innerHeight)
      element.scrollIntoView?.({ block: 'nearest', behavior: 'instant' })
  }, [key])
  return heading
}

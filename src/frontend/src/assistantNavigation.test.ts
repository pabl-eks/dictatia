import { describe, expect, it } from 'vitest'
import { assistantResultPath } from './assistantNavigation'
import { parseActivityRoute } from './activityNavigation'
import type { AssistantQueryItem } from './AssistantQuerySession'

const recordId = '00000000-0000-0000-0000-000000000711'
const customerId = '00000000-0000-0000-0000-000000000712'
const item = { recordId, customerId, href: 'https://example.test/external' } as AssistantQueryItem

describe('assistant result navigation', () => {
  it('uses the current record routes regardless of the payload link', () => {
    const path = assistantResultPath({ ...item, recordType: 'ACTIVITY' })
    expect(path.split('?')[0]).toBe('/activities')
    expect(parseActivityRoute(path.split('?')[1]).activity).toEqual({ activityId: recordId, customerId })
    expect(assistantResultPath({ ...item, recordType: 'CUSTOMER' })).toBe('/customers/' + recordId + '?from=assistant')
    expect(assistantResultPath({ ...item, recordType: 'COMMITMENT' })).toBe('/commitments?commitmentId=' + recordId + '&from=assistant')
  })

  it('falls back to a safe module when an identifier is missing or malformed', () => {
    expect(assistantResultPath({ ...item, recordType: 'ACTIVITY', customerId: null })).toBe('/activities')
    expect(assistantResultPath({ ...item, recordType: 'CUSTOMER', recordId: '../admin/users' })).toBe('/customers')
  })
})

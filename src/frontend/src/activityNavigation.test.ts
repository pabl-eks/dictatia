import { describe, expect, it } from 'vitest'
import { activityCreationPath, activityDetailPath, parseActivityRoute } from './activityNavigation'

const customerId = '00000000-0000-0000-0000-000000000911'
const activityId = '00000000-0000-0000-0000-000000000912'

describe('Activity navigation', () => {
  it('builds and parses an exact nested Activity deep link', () => {
    const path = activityDetailPath(customerId, activityId)
    const route = parseActivityRoute(path.split('?')[1] ?? '')

    expect(route.activity).toEqual({ customerId, activityId })
    expect(route.creation).toBeNull()
    expect(route.error).toBeNull()
  })

  it('keeps a month-view date seed distinct from a selected time slot', () => {
    const dateOnly = parseActivityRoute(new URLSearchParams({ newActivityDate: '2026-11-18' }).toString())
    const timed = parseActivityRoute(new URLSearchParams({ newActivityDate: '2026-11-18', newActivityTime: '10:30' }).toString())

    expect(dateOnly.creation).toEqual({ localDate: '2026-11-18', localTime: undefined })
    expect(timed.creation).toEqual({ localDate: '2026-11-18', localTime: '10:30' })
    expect(parseActivityRoute(activityCreationPath('2026-11-18').split('?')[1] ?? '').creation).toEqual(dateOnly.creation)
  })

  it('preserves both distinct Europe/Madrid instants in the repeated autumn 02:30 hour', () => {
    const environment = (globalThis as typeof globalThis & { process?: { env: Record<string, string | undefined> } }).process?.env
    const previousTimeZone = environment?.TZ
    if (environment) environment.TZ = 'Europe/Madrid'
    try {
      const firstInstant = '2026-10-25T00:30:00.000Z'
      const secondInstant = '2026-10-25T01:30:00.000Z'
      const first = parseActivityRoute(activityCreationPath('2026-10-25', '02:30', firstInstant).split('?')[1] ?? '')
      const second = parseActivityRoute(activityCreationPath('2026-10-25', '02:30', secondInstant).split('?')[1] ?? '')

      expect(first.error).toBeNull()
      expect(second.error).toBeNull()
      expect(first.creation?.startAtUtc).toBe(firstInstant)
      expect(second.creation?.startAtUtc).toBe(secondInstant)
      expect(first.creation?.localTime).toBe(second.creation?.localTime)
      expect(first.creation?.startAtUtc).not.toBe(second.creation?.startAtUtc)
    } finally {
      if (environment) {
        if (previousTimeZone === undefined) delete environment.TZ
        else environment.TZ = previousTimeZone
      }
    }
  })

  it.each([
    ['activity without its Customer', 'activityId=' + activityId],
    ['malformed Activity identifiers', 'customerId=bad&activityId=bad'],
    ['impossible calendar date', 'newActivityDate=2026-02-30'],
    ['invalid local time', 'newActivityDate=2026-11-18&newActivityTime=25%3A00'],
    ['time without date', 'newActivityTime=10%3A30'],
    ['conflicting direct Activity and creation routes', 'customerId=' + customerId + '&activityId=' + activityId + '&newActivityDate=2026-11-18'],
  ])('rejects %s before navigation', (_description, search) => {
    expect(parseActivityRoute(search).error).toBeTruthy()
    expect(parseActivityRoute(search).activity).toBeNull()
    expect(parseActivityRoute(search).creation).toBeNull()
  })
})

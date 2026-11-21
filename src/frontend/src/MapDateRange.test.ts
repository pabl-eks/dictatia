import { afterEach, describe, expect, it, vi } from 'vitest'
import { localDateRange } from './MapWorkspace'

describe('visit map local date range', () => {
  afterEach(() => vi.unstubAllEnvs())

  it('converts local calendar boundaries across the spring DST change', () => {
    vi.stubEnv('TZ', 'Europe/Madrid')
    const range = localDateRange('2026-03-28', '2026-03-29')
    expect(range.error).toBeNull()
    expect(Date.parse(range.toUtc) - Date.parse(range.fromUtc)).toBe(47 * 60 * 60 * 1000)
  })

  it('converts local calendar boundaries across the autumn DST change', () => {
    vi.stubEnv('TZ', 'Europe/Madrid')
    const range = localDateRange('2026-10-24', '2026-10-25')
    expect(range.error).toBeNull()
    expect(Date.parse(range.toUtc) - Date.parse(range.fromUtc)).toBe(49 * 60 * 60 * 1000)
  })

  it('uses an exclusive end boundary and rejects an invalid or too-long range', () => {
    const oneDay = localDateRange('2026-11-16', '2026-11-16')
    expect(Date.parse(oneDay.toUtc) - Date.parse(oneDay.fromUtc)).toBeGreaterThan(0)
    expect(localDateRange('2026-11-17', '2026-11-16').error).toContain('end date')
    expect(localDateRange('2026-01-01', '2026-04-10').error).toContain('93 elapsed days')
  })
})

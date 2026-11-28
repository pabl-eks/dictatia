import { afterEach, describe, expect, it, vi } from 'vitest'
import { leafletTileAttribution, loadMapTileConfiguration, resolveMapTileConfiguration } from './mapTileConfiguration'

describe('map tile configuration', () => {
  it('keeps tiles disabled by default', () => {
    expect(resolveMapTileConfiguration(undefined, undefined)).toEqual({ tileLayerUrl: null, tileAttribution: null, problem: null })
  })

  it('accepts an explicitly enabled HTTPS template without credentials or query strings', () => {
    expect(resolveMapTileConfiguration('https://tile.example.test/{z}/{x}/{y}.png', '© Map contributors')).toEqual({
      tileLayerUrl: 'https://tile.example.test/{z}/{x}/{y}.png',
      tileAttribution: '© Map contributors',
      problem: null
    })
  })

  it.each([
    ['query credentials', 'https://tiles.example.test/{z}/{x}/{y}.png?key=secret', 'Tiles'],
    ['HTTP tiles', 'http://tiles.example.test/{z}/{x}/{y}.png', 'Tiles'],
    ['credentials in URL authority', 'https://user:secret@tiles.example.test/{z}/{x}/{y}.png', 'Tiles'],
    ['missing tile coordinates', 'https://tiles.example.test/tiles.png', 'Tiles'],
    ['missing visible attribution', 'https://tiles.example.test/{z}/{x}/{y}.png', ''],
    ['HTML attribution', 'https://tiles.example.test/{z}/{x}/{y}.png', '<img src=x onerror=alert(1)>'],
  ])('disables %s', (_description, url, attribution) => {
    const result = resolveMapTileConfiguration(url, attribution)
    expect(result.tileLayerUrl).toBeNull()
    expect(result.tileAttribution).toBeNull()
    expect(result.problem).toContain('disabled')
  })
})

describe('public runtime map settings', () => {
  afterEach(() => {
    vi.unstubAllEnvs()
    vi.unstubAllGlobals()
  })

  it('loads fresh settings from the deployment and honors changed and disabled providers', async () => {
    vi.stubEnv('DEV', false)
    const first = 'https://tiles.example.test/{z}/{x}/{y}.png'
    const second = 'https://other.example.test:8443/{z}/{x}/{y}.png'
    const fetch = vi.fn()
      .mockResolvedValueOnce(Response.json({ tileUrl: first, attribution: 'Map & terrain', invalid: false }))
      .mockResolvedValueOnce(Response.json({ tileUrl: second, attribution: 'Other tiles', invalid: false }))
      .mockResolvedValueOnce(Response.json({ tileUrl: '', attribution: '', invalid: false }))
    vi.stubGlobal('fetch', fetch)

    expect(await loadMapTileConfiguration()).toMatchObject({ tileLayerUrl: first, tileAttribution: 'Map & terrain' })
    expect(await loadMapTileConfiguration()).toMatchObject({ tileLayerUrl: second, tileAttribution: 'Other tiles' })
    expect(await loadMapTileConfiguration()).toEqual({ tileLayerUrl: null, tileAttribution: null, problem: null })
    expect(fetch).toHaveBeenCalledTimes(3)
    expect(fetch).toHaveBeenCalledWith('/map-tiles.json', expect.objectContaining({ cache: 'no-store' }))
  })

  it.each([
    () => new Response('<html></html>', { headers: { 'Content-Type': 'text/html' } }),
    () => Response.json({ tileUrl: 'https://tiles.example.test/{z}/{x}/{y}.png', attribution: 'Tiles', invalid: true }),
    () => Response.json({ tileUrl: 1, attribution: 'Tiles', invalid: false }),
    () => Response.json({ tileUrl: 'https://tiles.example.test/{z}/{x}/{y}.png?token=invalid', attribution: 'Tiles', invalid: false }),
  ])('retains the list fallback for unavailable or invalid runtime settings', async (response) => {
    vi.stubEnv('DEV', false)
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response()))
    expect(await loadMapTileConfiguration()).toMatchObject({ tileLayerUrl: null, tileAttribution: null, problem: expect.any(String) })
  })

  it('escapes plain-text credits and links the official OpenStreetMap attribution', () => {
    expect(leafletTileAttribution('https://tiles.example.test/tiles', 'Maps & < Terrain')).toBe('Maps &amp; &lt; Terrain')
    expect(leafletTileAttribution('https://tile.openstreetmap.org/{z}/{x}/{y}.png', 'Map')).toContain('href="https://www.openstreetmap.org/copyright"')
  })
})

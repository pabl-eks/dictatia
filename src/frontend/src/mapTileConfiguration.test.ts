import { describe, expect, it } from 'vitest'
import { resolveMapTileConfiguration } from './mapTileConfiguration'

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

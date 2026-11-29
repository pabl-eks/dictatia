import { createContext, useContext } from 'react'

export type MapTileConfiguration = {
  tileLayerUrl: string | null
  tileAttribution: string | null
  problem: string | null
}

const disabledTiles = { tileLayerUrl: null, tileAttribution: null, problem: null }
const invalidTiles = { ...disabledTiles, problem: 'Map tiles are disabled because the public tile configuration is incomplete or invalid.' }

export function resolveMapTileConfiguration(tileUrl: string | undefined, attribution: string | undefined): MapTileConfiguration {
  const url = tileUrl?.trim() ?? ''
  const credit = attribution?.trim() ?? ''
  if (!url && !credit) return disabledTiles
  if (!url || !credit || credit.length > 200 || /[<>\u0000-\u001f]/.test(credit)) {
    return invalidTiles
  }

  try {
    if (!url.includes('{z}') || !url.includes('{x}') || !url.includes('{y}')) throw new Error('Missing tile coordinate placeholders.')
    const parsed = new URL(url.replaceAll('{z}', '1').replaceAll('{x}', '1').replaceAll('{y}', '1'))
    if (parsed.protocol !== 'https:' || parsed.username || parsed.password || parsed.search || parsed.hash) throw new Error('Tile URL must use HTTPS and must not include credentials or query parameters.')
    return { tileLayerUrl: url, tileAttribution: credit, problem: null }
  } catch {
    return invalidTiles
  }
}

const developmentMapTiles = import.meta.env.DEV
  ? resolveMapTileConfiguration(import.meta.env.VITE_MAP_TILE_URL, import.meta.env.VITE_MAP_TILE_ATTRIBUTION)
  : disabledTiles

export const MapTileConfigurationContext = createContext(developmentMapTiles)

export function useMapTileConfiguration() {
  return useContext(MapTileConfigurationContext)
}

export async function loadMapTileConfiguration(): Promise<MapTileConfiguration> {
  if (import.meta.env.DEV) return developmentMapTiles

  try {
    const response = await fetch('/map-tiles.json', {
      cache: 'no-store',
      signal: AbortSignal.timeout(3000),
    })
    if (!response.ok || !response.headers.get('Content-Type')?.startsWith('application/json')) return invalidTiles
    const settings: unknown = await response.json()
    if (!settings || typeof settings !== 'object' ||
      !('tileUrl' in settings) || typeof settings.tileUrl !== 'string' ||
      !('attribution' in settings) || typeof settings.attribution !== 'string' ||
      !('invalid' in settings) || settings.invalid !== false) return invalidTiles
    return resolveMapTileConfiguration(settings.tileUrl, settings.attribution)
  } catch {
    return invalidTiles
  }
}

export function leafletTileAttribution(url: string, attribution: string | null) {
  // Leaflet renders attribution as HTML. Only the fixed OpenStreetMap link is markup.
  const text = (attribution ?? '').replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
  return url.startsWith('https://tile.openstreetmap.org/')
    ? '<a href="https://www.openstreetmap.org/copyright">© OpenStreetMap contributors</a>'
    : text
}

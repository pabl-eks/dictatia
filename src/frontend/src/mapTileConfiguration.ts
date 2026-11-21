export type MapTileConfiguration = {
  tileLayerUrl: string | null
  tileAttribution: string | null
  problem: string | null
}

export function resolveMapTileConfiguration(tileUrl: string | undefined, attribution: string | undefined): MapTileConfiguration {
  const url = tileUrl?.trim() ?? ''
  const credit = attribution?.trim() ?? ''
  if (!url && !credit) return { tileLayerUrl: null, tileAttribution: null, problem: null }
  if (!url || !credit || credit.length > 200 || /[<>\u0000-\u001f]/.test(credit)) {
    return { tileLayerUrl: null, tileAttribution: null, problem: 'Map tiles are disabled because the public tile configuration is incomplete or invalid.' }
  }

  try {
    if (!url.includes('{z}') || !url.includes('{x}') || !url.includes('{y}')) throw new Error('Missing tile coordinate placeholders.')
    const parsed = new URL(url.replaceAll('{z}', '1').replaceAll('{x}', '1').replaceAll('{y}', '1'))
    if (parsed.protocol !== 'https:' || parsed.username || parsed.password || parsed.search || parsed.hash) throw new Error('Tile URL must use HTTPS and must not include credentials or query parameters.')
    return { tileLayerUrl: url, tileAttribution: credit, problem: null }
  } catch {
    return { tileLayerUrl: null, tileAttribution: null, problem: 'Map tiles are disabled because the public tile configuration is incomplete or invalid.' }
  }
}

import { useEffect, useRef, useState } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import type { MapCoordinateBounds, MapMarker, MapViewport } from './MapWorkspace'
import { useLocalization } from './localization'
import { leafletTileAttribution } from './mapTileConfiguration'

type MapCanvasProps = {
  tileLayerUrl: string | null
  tileAttribution: string | null
  markers: MapMarker[]
  customerExtent: MapCoordinateBounds | null
  customerFitVersion: number
  onBoundsChange: (viewport: MapViewport) => void
  onOpenActivity: (customerId: string, activityId: string) => void
  onOpenCustomer: (customerId: string) => void
}

export function MapCanvas({ tileLayerUrl, tileAttribution, markers, customerExtent, customerFitVersion, onBoundsChange, onOpenActivity, onOpenCustomer }: MapCanvasProps) {
  const { phrase, t } = useLocalization()
  const hostRef = useRef<HTMLDivElement>(null)
  const mapRef = useRef<L.Map | null>(null)
  const zoomControlRef = useRef<L.Control.Zoom | null>(null)
  const zoomLabelsRef = useRef({ zoomIn: t('maps.zoomIn'), zoomOut: t('maps.zoomOut') })
  zoomLabelsRef.current = { zoomIn: t('maps.zoomIn'), zoomOut: t('maps.zoomOut') }
  const markerLayerRef = useRef<L.LayerGroup | null>(null)
  const markerLayersRef = useRef(new Map<string, L.CircleMarker>())
  const markerValuesRef = useRef(new Map<string, MapMarker>())
  const callbacksRef = useRef({ onBoundsChange, onOpenActivity, onOpenCustomer })
  const [tileFailure, setTileFailure] = useState(false)
  callbacksRef.current = { onBoundsChange, onOpenActivity, onOpenCustomer }

  useEffect(() => {
    if (!hostRef.current || mapRef.current) return
    const map = L.map(hostRef.current, { zoomControl: false, attributionControl: true, worldCopyJump: true })
      .setView([40, -3.7], 5)
    mapRef.current = map
    zoomControlRef.current = L.control.zoom({
      zoomInTitle: zoomLabelsRef.current.zoomIn,
      zoomOutTitle: zoomLabelsRef.current.zoomOut,
    }).addTo(map)
    markerLayerRef.current = L.layerGroup().addTo(map)
    const updateBounds = () => callbacksRef.current.onBoundsChange(getViewport(map.getBounds()))
    let timer: number | undefined
    const queueBounds = () => {
      window.clearTimeout(timer)
      timer = window.setTimeout(updateBounds, 300)
    }
    map.on('moveend zoomend', queueBounds)

    if (tileLayerUrl) {
      const tiles = L.tileLayer(tileLayerUrl, { maxZoom: 19, crossOrigin: true, attribution: leafletTileAttribution(tileLayerUrl, tileAttribution) }).addTo(map)
      tiles.on('tileerror', () => setTileFailure(true))
      tiles.on('tileload', () => setTileFailure(false))
    }
    updateBounds()
    return () => {
      window.clearTimeout(timer)
      markerLayersRef.current.clear()
      markerValuesRef.current.clear()
      markerLayerRef.current = null
      zoomControlRef.current = null
      mapRef.current = null
      map.remove()
    }
  }, [tileLayerUrl, tileAttribution])

  useEffect(() => {
    const container = zoomControlRef.current?.getContainer()
    const zoomIn = container?.querySelector<HTMLAnchorElement>('.leaflet-control-zoom-in')
    const zoomOut = container?.querySelector<HTMLAnchorElement>('.leaflet-control-zoom-out')
    if (zoomIn) {
      zoomIn.title = t('maps.zoomIn')
      zoomIn.setAttribute('aria-label', t('maps.zoomIn'))
    }
    if (zoomOut) {
      zoomOut.title = t('maps.zoomOut')
      zoomOut.setAttribute('aria-label', t('maps.zoomOut'))
    }
  }, [t])

  useEffect(() => {
    const map = mapRef.current
    if (!map || customerFitVersion === 0) return
    if (!customerExtent) {
      map.setView([40, -3.7], 5)
      return
    }

    const southWest: L.LatLngExpression = [customerExtent.southWest.latitude, customerExtent.southWest.longitude]
    const northEast: L.LatLngExpression = [customerExtent.northEast.latitude, customerExtent.northEast.longitude]
    const bounds = L.latLngBounds(southWest, northEast)
    const latitudeSpan = Math.abs(customerExtent.northEast.latitude - customerExtent.southWest.latitude)
    const longitudeSpan = Math.abs(customerExtent.northEast.longitude - customerExtent.southWest.longitude)
    if (latitudeSpan < 0.001 && longitudeSpan < 0.001) {
      map.setView([customerExtent.southWest.latitude, customerExtent.southWest.longitude], 13)
    } else {
      map.fitBounds(bounds, { padding: [24, 24], maxZoom: 12 })
    }
  }, [customerExtent, customerFitVersion])

  useEffect(() => {
    const layer = markerLayerRef.current
    if (!layer) return

    const visibleKeys = new Set(markers.map(markerKey))
    for (const [key, point] of markerLayersRef.current) {
      if (visibleKeys.has(key)) continue
      layer.removeLayer(point)
      markerLayersRef.current.delete(key)
      markerValuesRef.current.delete(key)
    }

    markers.forEach(marker => {
      const key = markerKey(marker)
      const existing = markerLayersRef.current.get(key)
      const previous = markerValuesRef.current.get(key)
      if (existing) {
        if (previous?.coordinates.latitude !== marker.coordinates.latitude ||
            previous.coordinates.longitude !== marker.coordinates.longitude) {
          existing.setLatLng([marker.coordinates.latitude, marker.coordinates.longitude])
        }
        markerValuesRef.current.set(key, marker)
        return
      }

      const point = L.circleMarker([marker.coordinates.latitude, marker.coordinates.longitude], {
        radius: marker.kind === 'visit' ? 7 : 9,
        color: marker.kind === 'visit' ? '#f1b866' : '#78d5c5',
        fillOpacity: 0.85,
        weight: 2,
      })
      point.on('click', () => {
        const current = markerValuesRef.current.get(key)
        if (current?.kind === 'visit') callbacksRef.current.onOpenActivity(current.customerId, current.activityId)
        else if (current?.kind === 'customer') callbacksRef.current.onOpenCustomer(current.customerId)
      })
      point.addTo(layer)
      markerLayersRef.current.set(key, point)
      markerValuesRef.current.set(key, marker)
    })
  }, [markers])

  return <section className="map-canvas-section" aria-label={phrase('Map view')}>
    <div className="map-canvas" ref={hostRef} />
    {!tileLayerUrl && <p role="status" className="map-canvas-status">{phrase('Map tiles are disabled. Use the accessible record list below; saved coordinates are still available.')}</p>}
    {tileLayerUrl && tileFailure && <p role="status" className="map-canvas-status">{phrase('Map tiles are unavailable. The record list remains available.')}</p>}
  </section>
}

function markerKey(marker: MapMarker) {
  return marker.kind === 'visit' ? `visit:${marker.activityId}` : `customer:${marker.addressId}`
}

function getViewport(bounds: L.LatLngBounds): MapViewport {
  const westRaw = bounds.getWest()
  const eastRaw = bounds.getEast()
  const spansWorld = eastRaw - westRaw >= 360
  return {
    west: spansWorld ? -180 : normalizeLongitude(westRaw),
    south: Math.max(-90, bounds.getSouth()),
    east: spansWorld ? 180 : normalizeLongitude(eastRaw),
    north: Math.min(90, bounds.getNorth()),
  }
}

function normalizeLongitude(value: number) {
  const normalized = ((value + 180) % 360 + 360) % 360 - 180
  return normalized === -180 && value > 0 ? 180 : normalized
}

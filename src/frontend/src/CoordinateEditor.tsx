import { useEffect, useRef, useState } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import './MapWorkspace.css'
import { useLocalization } from './localization'

export type CoordinatePair = { latitude: number; longitude: number }

type CoordinateEditorProps = {
  value: CoordinatePair | null
  onChange: (value: CoordinatePair | null) => void
  onValidityChange?: (valid: boolean) => void
  tileLayerUrl?: string | null
  tileAttribution?: string | null
  idPrefix?: string
}

/** Numeric coordinates always work; optional Leaflet point selection is only an editing aid. */
export function CoordinateEditor({ value, onChange, onValidityChange, tileLayerUrl = null, tileAttribution = null, idPrefix = 'coordinates' }: CoordinateEditorProps) {
  const { t, phrase } = useLocalization()
  const [latitude, setLatitude] = useState(value ? String(value.latitude) : '')
  const [longitude, setLongitude] = useState(value ? String(value.longitude) : '')
  const [validationMessage, setValidationMessage] = useState<string | null>(null)
  const [tileFailure, setTileFailure] = useState(false)
  const mapHostRef = useRef<HTMLDivElement>(null)
  const mapRef = useRef<L.Map | null>(null)
  const markerRef = useRef<L.CircleMarker | null>(null)
  const valueRef = useRef(value)
  const onChangeRef = useRef(onChange)
  const onValidityChangeRef = useRef(onValidityChange)
  valueRef.current = value
  onChangeRef.current = onChange
  onValidityChangeRef.current = onValidityChange

  useEffect(() => {
    setLatitude(value ? String(value.latitude) : '')
    setLongitude(value ? String(value.longitude) : '')
    onValidityChangeRef.current?.(true)
  }, [value?.latitude, value?.longitude])

  useEffect(() => {
    if (!tileLayerUrl || !mapHostRef.current || mapRef.current) return
    const map = L.map(mapHostRef.current, { zoomControl: true, attributionControl: true })
      .setView(valueRef.current ? [valueRef.current.latitude, valueRef.current.longitude] : [40, -3.7], valueRef.current ? 14 : 5)
    mapRef.current = map
    if (valueRef.current) markerRef.current = L.circleMarker([valueRef.current.latitude, valueRef.current.longitude], { radius: 8 }).addTo(map)

    const tiles = L.tileLayer(tileLayerUrl, { maxZoom: 19, crossOrigin: true, attribution: tileAttribution ?? '' }).addTo(map)
    tiles.on('tileerror', () => setTileFailure(true))
    tiles.on('tileload', () => setTileFailure(false))
    map.on('click', event => {
      const next = normalizePair(event.latlng.lat, event.latlng.lng)
      if (!next) return
      setLatitude(String(next.latitude))
      setLongitude(String(next.longitude))
      setValidationMessage(null)
      onChangeRef.current(next)
    })
    return () => {
      markerRef.current = null
      mapRef.current = null
      map.remove()
    }
  }, [tileLayerUrl, tileAttribution])

  useEffect(() => {
    const map = mapRef.current
    if (!map) return
    if (!value) {
      markerRef.current?.remove()
      markerRef.current = null
      return
    }
    if (!markerRef.current) markerRef.current = L.circleMarker([value.latitude, value.longitude], { radius: 8 }).addTo(map)
    else markerRef.current.setLatLng([value.latitude, value.longitude])
    map.panTo([value.latitude, value.longitude])
  }, [value?.latitude, value?.longitude])

  const update = (nextLatitude: string, nextLongitude: string) => {
    setLatitude(nextLatitude)
    setLongitude(nextLongitude)
    if (!nextLatitude.trim() && !nextLongitude.trim()) {
      setValidationMessage(null)
      onValidityChangeRef.current?.(true)
      onChange(null)
      return
    }
    const parsed = nextLatitude.trim() && nextLongitude.trim()
      ? normalizePair(Number(nextLatitude), Number(nextLongitude))
      : null
    if (parsed) {
      setValidationMessage(null)
      onValidityChangeRef.current?.(true)
      onChange(parsed)
    } else {
      onValidityChangeRef.current?.(false)
      setValidationMessage(t('error.coordinatesInvalid'))
    }
  }

  return <fieldset className="coordinate-editor" aria-describedby={`${idPrefix}-help`}>
    <legend>{phrase('Location coordinates (optional)')}</legend>
    <p id={`${idPrefix}-help`} className="coordinate-editor-help">{phrase('Coordinates are stored separately from the address text. Values are saved only with the containing record.')}</p>
    <div className="coordinate-editor-fields">
      <label htmlFor={`${idPrefix}-latitude`}>{phrase('Latitude')}
        <input id={`${idPrefix}-latitude`} type="number" min="-90" max="90" step="0.000001" inputMode="decimal" value={latitude}
          name="coordinatesLatitude" onChange={event => update(event.target.value, longitude)} aria-invalid={validationMessage ? true : undefined} />
      </label>
      <label htmlFor={`${idPrefix}-longitude`}>{phrase('Longitude')}
        <input id={`${idPrefix}-longitude`} type="number" min="-180" max="180" step="0.000001" inputMode="decimal" value={longitude}
          name="coordinatesLongitude" onChange={event => update(latitude, event.target.value)} aria-invalid={validationMessage ? true : undefined} />
      </label>
    </div>
    {validationMessage && <p className="coordinate-editor-error" role="alert">{validationMessage}</p>}
    {tileLayerUrl ? <>
      <div className="coordinate-editor-map" ref={mapHostRef} aria-label={phrase('Select a point on the map')} />
      <p className="coordinate-editor-help">{phrase('Select a point on the map, or enter coordinates above.')}</p>
      {tileFailure && <p role="status" className="coordinate-editor-help">{phrase('Map tiles are unavailable. Coordinate fields remain available.')}</p>}
    </> : <p role="status" className="coordinate-editor-help">{phrase('Map tiles are disabled. Enter coordinates manually.')}</p>}
    {value && <button type="button" className="link-button coordinate-editor-clear" onClick={() => {
      setLatitude('')
      setLongitude('')
      setValidationMessage(null)
      onChange(null)
    }}>{phrase('Clear location')}</button>}
  </fieldset>
}

function normalizePair(latitude: number, longitude: number): CoordinatePair | null {
  if (!Number.isFinite(latitude) || !Number.isFinite(longitude) || latitude < -90 || latitude > 90 || longitude < -180 || longitude > 180) return null
  return { latitude: Math.round(latitude * 1_000_000) / 1_000_000, longitude: Math.round(longitude * 1_000_000) / 1_000_000 }
}

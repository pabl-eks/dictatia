import { cleanup, render } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { MapCanvas } from './MapCanvas'
import type { MapMarker } from './MapWorkspace'
import { LocalizationProvider } from './localization'

const leaflet = vi.hoisted(() => {
  const markerInstances: Array<{
    position: [number, number]
    setLatLng: ReturnType<typeof vi.fn>
    on: ReturnType<typeof vi.fn>
    addTo: ReturnType<typeof vi.fn>
  }> = []
  const map = {
    setView: vi.fn(),
    fitBounds: vi.fn(),
    getBounds: vi.fn(() => ({ getWest: () => -10, getSouth: () => 35, getEast: () => 5, getNorth: () => 45 })),
    on: vi.fn(),
    remove: vi.fn(),
  }
  const zoomControl = { addTo: vi.fn(), getContainer: vi.fn() }
  zoomControl.addTo.mockReturnValue(zoomControl)
  const zoom = vi.fn(() => zoomControl)
  map.setView.mockReturnValue(map)
  const layer = { addTo: vi.fn(), removeLayer: vi.fn(), clearLayers: vi.fn() }
  layer.addTo.mockReturnValue(layer)
  const circleMarker = vi.fn((position: [number, number]) => {
    const marker = {
      position,
      setLatLng: vi.fn((next: [number, number]) => { marker.position = next }),
      on: vi.fn(),
      addTo: vi.fn(),
    }
    marker.addTo.mockReturnValue(marker)
    markerInstances.push(marker)
    return marker
  })
  return { map, layer, circleMarker, markerInstances, zoomControl, zoom }
})

vi.mock('leaflet', () => ({
  default: {
    map: vi.fn(() => leaflet.map),
    control: { zoom: leaflet.zoom },
    layerGroup: vi.fn(() => leaflet.layer),
    circleMarker: leaflet.circleMarker,
    latLngBounds: vi.fn((southWest, northEast) => ({ southWest, northEast })),
  },
}))

describe('MapCanvas', () => {
  afterEach(() => {
    cleanup()
    leaflet.markerInstances.length = 0
    leaflet.circleMarker.mockClear()
    leaflet.layer.clearLayers.mockClear()
    leaflet.layer.removeLayer.mockClear()
    leaflet.zoom.mockClear()
    leaflet.zoomControl.addTo.mockClear()
    leaflet.zoomControl.getContainer.mockReset()
    window.localStorage.clear()
  })

  it('reconciles changed map data without clearing and rebuilding unchanged markers', () => {
    const customer = (addressId: string, latitude: number): MapMarker => ({
      kind: 'customer',
      addressId,
      customerId: `customer-${addressId}`,
      legalName: `Customer ${addressId}`,
      tradeName: null,
      coordinates: { latitude, longitude: -3.7 },
    })
    const props = {
      tileLayerUrl: null,
      tileAttribution: null,
      customerExtent: null,
      customerFitVersion: 0,
      onBoundsChange: vi.fn(),
      onOpenActivity: vi.fn(),
      onOpenCustomer: vi.fn(),
    }
    const { rerender } = render(<MapCanvas {...props} markers={[customer('a', 40)]} />)
    const firstMarker = leaflet.markerInstances[0]

    rerender(<MapCanvas {...props} markers={[customer('a', 40), customer('b', 41)]} />)
    expect(leaflet.circleMarker).toHaveBeenCalledTimes(2)
    expect(leaflet.layer.clearLayers).not.toHaveBeenCalled()
    expect(leaflet.layer.removeLayer).not.toHaveBeenCalled()

    rerender(<MapCanvas {...props} markers={[customer('a', 42), customer('b', 41)]} />)
    expect(firstMarker.setLatLng).toHaveBeenCalledWith([42, -3.7])
    expect(leaflet.circleMarker).toHaveBeenCalledTimes(2)

    rerender(<MapCanvas {...props} markers={[customer('b', 41)]} />)
    expect(leaflet.layer.removeLayer).toHaveBeenCalledWith(firstMarker)
    expect(leaflet.layer.clearLayers).not.toHaveBeenCalled()
    expect(leaflet.circleMarker).toHaveBeenCalledTimes(2)
  })

  it('fits all matching primary-address bounds only when the extent version changes', () => {
    const props = {
      tileLayerUrl: null,
      tileAttribution: null,
      markers: [],
      onBoundsChange: vi.fn(),
      onOpenActivity: vi.fn(),
      onOpenCustomer: vi.fn(),
    }
    const extent = {
      southWest: { latitude: 40.3, longitude: -3.9 },
      northEast: { latitude: 40.5, longitude: -3.6 },
    }
    const { rerender } = render(<MapCanvas {...props} customerExtent={extent} customerFitVersion={1} />)

    expect(leaflet.map.fitBounds).toHaveBeenCalledWith(
      { southWest: [40.3, -3.9], northEast: [40.5, -3.6] },
      { padding: [24, 24], maxZoom: 12 },
    )
    leaflet.map.fitBounds.mockClear()
    rerender(<MapCanvas {...props} customerExtent={extent} customerFitVersion={1} />)
    expect(leaflet.map.fitBounds).not.toHaveBeenCalled()

    rerender(<MapCanvas {...props} customerExtent={null} customerFitVersion={2} />)
    expect(leaflet.map.setView).toHaveBeenLastCalledWith([40, -3.7], 5)
  })

  it('uses a close zoom when all primary locations resolve to one point', () => {
    const extent = {
      southWest: { latitude: 40.4, longitude: -3.7 },
      northEast: { latitude: 40.4, longitude: -3.7 },
    }
    render(<MapCanvas tileLayerUrl={null} tileAttribution={null} markers={[]} customerExtent={extent} customerFitVersion={1}
      onBoundsChange={vi.fn()} onOpenActivity={vi.fn()} onOpenCustomer={vi.fn()} />)
    expect(leaflet.map.setView).toHaveBeenLastCalledWith([40.4, -3.7], 13)
  })

  it('localizes map zoom labels when the selected interface language is Spanish', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    const controls = document.createElement('div')
    const zoomIn = document.createElement('a')
    zoomIn.className = 'leaflet-control-zoom-in'
    const zoomOut = document.createElement('a')
    zoomOut.className = 'leaflet-control-zoom-out'
    controls.append(zoomIn, zoomOut)
    leaflet.zoomControl.getContainer.mockReturnValue(controls)

    render(<LocalizationProvider><MapCanvas tileLayerUrl={null} tileAttribution={null} markers={[]} customerExtent={null} customerFitVersion={0}
      onBoundsChange={vi.fn()} onOpenActivity={vi.fn()} onOpenCustomer={vi.fn()} /></LocalizationProvider>)

    expect(leaflet.zoom).toHaveBeenCalledWith({ zoomInTitle: 'Acercar', zoomOutTitle: 'Alejar' })
    expect(zoomIn).toHaveAttribute('aria-label', 'Acercar')
    expect(zoomIn).toHaveAttribute('title', 'Acercar')
    expect(zoomOut).toHaveAttribute('aria-label', 'Alejar')
    expect(zoomOut).toHaveAttribute('title', 'Alejar')
  })
})

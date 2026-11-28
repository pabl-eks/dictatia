import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { CoordinateEditor } from './CoordinateEditor'
import { LanguageSelector, LocalizationProvider } from './localization'

describe('CoordinateEditor', () => {
  afterEach(() => {
    cleanup()
    window.localStorage.removeItem('dictatia.preferredLanguage')
  })
  it('keeps both coordinate fields editable when map tiles are disabled', () => {
    const onChange = vi.fn()
    render(<CoordinateEditor value={null} onChange={onChange} />)

    fireEvent.change(screen.getByLabelText('Latitude'), { target: { value: '40.4168' } })
    expect(onChange).not.toHaveBeenCalled()
    fireEvent.change(screen.getByLabelText('Longitude'), { target: { value: '-3.7038' } })

    expect(onChange).toHaveBeenLastCalledWith({ latitude: 40.4168, longitude: -3.7038 })
    expect(screen.getByRole('status')).toHaveTextContent('Map tiles are disabled')
  })

  it('rejects out-of-range pairs and allows an explicit clear', () => {
    const onChange = vi.fn()
    render(<CoordinateEditor value={null} onChange={onChange} />)

    fireEvent.change(screen.getByLabelText('Latitude'), { target: { value: '91' } })
    fireEvent.change(screen.getByLabelText('Longitude'), { target: { value: '0' } })
    expect(onChange).not.toHaveBeenCalled()
    expect(screen.getByRole('alert')).toHaveTextContent('within WGS84 ranges')

    fireEvent.change(screen.getByLabelText('Latitude'), { target: { value: '' } })
    fireEvent.change(screen.getByLabelText('Longitude'), { target: { value: '' } })
    expect(onChange).toHaveBeenLastCalledWith(null)
  })

  it('treats the zero coordinate pair as valid', () => {
    const onChange = vi.fn()
    render(<CoordinateEditor value={null} onChange={onChange} />)
    fireEvent.change(screen.getByLabelText('Latitude'), { target: { value: '0' } })
    fireEvent.change(screen.getByLabelText('Longitude'), { target: { value: '0' } })
    expect(onChange).toHaveBeenLastCalledWith({ latitude: 0, longitude: 0 })
  })

  it('reports incomplete pairs to the containing form and names values for address requests', () => {
    const onChange = vi.fn()
    const onValidityChange = vi.fn()
    render(<CoordinateEditor value={null} onChange={onChange} onValidityChange={onValidityChange} />)

    const latitude = screen.getByLabelText('Latitude') as HTMLInputElement
    const longitude = screen.getByLabelText('Longitude') as HTMLInputElement
    expect(latitude.name).toBe('coordinatesLatitude')
    expect(longitude.name).toBe('coordinatesLongitude')
    fireEvent.change(latitude, { target: { value: '40.4' } })
    expect(onValidityChange).toHaveBeenLastCalledWith(false)
    fireEvent.change(longitude, { target: { value: '-3.7' } })
    expect(onValidityChange).toHaveBeenLastCalledWith(true)
  })

  it('localizes Leaflet zoom controls when the user changes language with the map open', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    render(<LocalizationProvider><LanguageSelector /><CoordinateEditor value={null} onChange={vi.fn()} tileLayerUrl="https://tiles.example.test/{z}/{x}/{y}.png" /></LocalizationProvider>)

    expect(screen.getByRole('button', { name: 'Zoom in' })).toHaveAttribute('title', 'Zoom in')
    expect(screen.getByRole('button', { name: 'Zoom out' })).toHaveAttribute('title', 'Zoom out')
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(screen.getByRole('button', { name: 'Acercar' })).toHaveAttribute('title', 'Acercar')
    expect(screen.getByRole('button', { name: 'Alejar' })).toHaveAttribute('title', 'Alejar')
  })
})

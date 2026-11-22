import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { LanguageSelector, LocalizationProvider, Phrase, useLocalization } from './localization'

const originalLanguages = navigator.languages

function LocalizationProbe() {
  const { locale, t, phrase, formatNumber, formatCountryName, getSelectionRevision, reconcileUserPreference } = useLocalization()
  return <>
    <output data-testid="locale">{locale}</output>
    <output data-testid="number">{formatNumber(1234.5)}</output>
    <output data-testid="country">{formatCountryName('ES', 'Spain')}</output>
    <output data-testid="phrase">{phrase('Create invitation')}</output>
    <output data-testid="count">{t('home.commitmentsCount', { shown: 2, total: 5 })}</output>
    <button type="button" onClick={() => {
      const revision = getSelectionRevision()
      reconcileUserPreference('es-ES', revision)
    }}>Apply saved preference</button>
    <Phrase source={'Private Notes'} />
  </>
}

function renderLocalization() {
  return render(<LocalizationProvider><LanguageSelector /><LocalizationProbe /></LocalizationProvider>)
}

describe('localization', () => {
  afterEach(() => {
    cleanup()
    window.localStorage.clear()
    window.sessionStorage.clear()
    Object.defineProperty(navigator, 'languages', { configurable: true, value: originalLanguages })
  })

  it('uses a supported Spanish browser locale initially and formats numbers in that locale', () => {
    window.localStorage.removeItem('dictatia.preferredLanguage')
    Object.defineProperty(navigator, 'languages', { configurable: true, value: ['es-MX', 'en-US'] })

    renderLocalization()

    expect(screen.getByTestId('locale')).toHaveTextContent('es-ES')
    expect(screen.getByTestId('number')).toHaveTextContent('1234,5')
    expect(screen.getByTestId('country')).toHaveTextContent('España')
    expect(screen.getByTestId('phrase')).toHaveTextContent('Crear invitación')
    expect(screen.getByText('Notas privadas')).toBeInTheDocument()
  })

  it('gives the saved browser choice precedence over the browser language', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    Object.defineProperty(navigator, 'languages', { configurable: true, value: ['es-ES'] })

    renderLocalization()

    expect(screen.getByTestId('locale')).toHaveTextContent('en')
    expect(screen.getByTestId('phrase')).toHaveTextContent('Create invitation')
  })

  it('lets the authenticated server preference replace the initial browser preference', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    renderLocalization()

    fireEvent.click(screen.getByRole('button', { name: 'Apply saved preference' }))

    expect(screen.getByTestId('locale')).toHaveTextContent('es-ES')
    expect(window.localStorage.getItem('dictatia.preferredLanguage')).toBe('es-ES')
    expect(screen.getByTestId('count')).toHaveTextContent('Se muestran 2 de 5 compromisos abiertos.')
  })

  it('keeps a recent manual selection when an older authentication response arrives', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')
    function StalePreferenceProbe() {
      const { locale, setLocale, getSelectionRevision, reconcileUserPreference } = useLocalization()
      let requestRevision = 0
      return <>
        <output data-testid="locale">{locale}</output>
        <button type="button" onClick={() => { requestRevision = getSelectionRevision() }}>Start request</button>
        <button type="button" onClick={() => setLocale('en')}>Choose English</button>
        <button type="button" onClick={() => {
          const result = reconcileUserPreference('es-ES', requestRevision)
          window.sessionStorage.setItem('should-persist', String(result.shouldPersist))
        }}>Apply old response</button>
      </>
    }
    render(<LocalizationProvider><StalePreferenceProbe /></LocalizationProvider>)

    fireEvent.click(screen.getByRole('button', { name: 'Start request' }))
    fireEvent.click(screen.getByRole('button', { name: 'Choose English' }))
    fireEvent.click(screen.getByRole('button', { name: 'Apply old response' }))

    expect(screen.getByTestId('locale')).toHaveTextContent('en')
    expect(window.sessionStorage.getItem('should-persist')).toBe('true')
  })
})

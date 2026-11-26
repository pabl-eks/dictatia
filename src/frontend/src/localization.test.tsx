import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { LanguageSelector, LocalizationProvider, localizationCatalogs, localizedFailureMessage, Phrase, useLocalization } from './localization'

const originalLanguages = navigator.languages
const originalDocumentLanguage = document.documentElement.lang

function LocalizationProbe() {
  const { locale, t, phrase, formatDate, formatNumber, formatCountryName, getSelectionRevision, reconcileUserPreference } = useLocalization()
  return <>
    <output data-testid="locale">{locale}</output>
    <output data-testid="number">{formatNumber(1234.5)}</output>
    <output data-testid="date">{formatDate('2026-11-25T12:00:00.000Z', { dateStyle: 'long', timeZone: 'UTC' })}</output>
    <output data-testid="country">{formatCountryName('ES', 'Spain')}</output>
    <output data-testid="phrase">{phrase('Create invitation')}</output>
    <output data-testid="count">{t('home.commitmentsCount', { shown: 2, total: 5 })}</output>
    <output data-testid="notes-recording">{t('notes.recordingElapsed', { seconds: formatNumber(1) })}</output>
    <output data-testid="password-recovery-completed">{t('auth.passwordRecoveryCompleted')}</output>
    <output data-testid="integration-created">{t('admin.integrationCreated')}</output>
    <output data-testid="device-audio-uploaded">{t('notes.deviceAudioUploadSaved')}</output>
    <output data-testid="duplicate-title">{t('customer.duplicateWarningTitle', { customer: 'Cliente Demo' })}</output>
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

function FailureMessageProbe() {
  const { t } = useLocalization()
  return <>
    <output data-testid="network-failure">{localizedFailureMessage(new TypeError('Failed to fetch'), t)}</output>
    <output data-testid="parse-failure">{localizedFailureMessage(new SyntaxError('Unexpected token'), t)}</output>
    <output data-testid="localized-failure">{localizedFailureMessage(new Error('Mensaje localizado'), t)}</output>
  </>
}

describe('localization', () => {
  afterEach(() => {
    cleanup()
    window.localStorage.clear()
    window.sessionStorage.clear()
    document.querySelector('meta[data-localization-test]')?.remove()
    document.documentElement.lang = originalDocumentLanguage
    Object.defineProperty(navigator, 'languages', { configurable: true, value: originalLanguages })
  })

  it('uses a supported Spanish browser locale initially and formats numbers in that locale', () => {
    window.localStorage.removeItem('dictatia.preferredLanguage')
    Object.defineProperty(navigator, 'languages', { configurable: true, value: ['es-MX', 'en-US'] })

    renderLocalization()

    expect(screen.getByTestId('locale')).toHaveTextContent('es-ES')
    expect(document.documentElement.lang).toBe('es-ES')
    expect(screen.getByTestId('number')).toHaveTextContent('1234,5')
    expect(screen.getByTestId('date')).toHaveTextContent('25 de noviembre de 2026')
    expect(screen.getByTestId('country')).toHaveTextContent('España')
    expect(screen.getByTestId('phrase')).toHaveTextContent('Crear invitación')
    expect(screen.getByTestId('notes-recording')).toHaveTextContent('Grabación: 1 s transcurridos')
    expect(screen.getByTestId('password-recovery-completed')).toHaveTextContent('Se ha cambiado tu contraseña. Inicia sesión con la nueva contraseña.')
    expect(screen.getByTestId('integration-created')).toHaveTextContent('Se ha creado la integración. Copia ahora el secreto; no se podrá recuperar más tarde.')
    expect(screen.getByTestId('device-audio-uploaded')).toHaveTextContent('El audio se ha subido y guardado como nota privada.')
    expect(screen.getByText('Notas privadas')).toBeInTheDocument()
  })

  it('gives the saved browser choice precedence over the browser language', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    Object.defineProperty(navigator, 'languages', { configurable: true, value: ['es-ES'] })

    renderLocalization()

    expect(screen.getByTestId('locale')).toHaveTextContent('en')
    expect(document.documentElement.lang).toBe('en')
    expect(screen.getByTestId('phrase')).toHaveTextContent('Create invitation')
    expect(screen.getByTestId('notes-recording')).toHaveTextContent('Recording: 1 s elapsed')
    expect(screen.getByTestId('password-recovery-completed')).toHaveTextContent('Your password was changed. Sign in with your new password.')
    expect(screen.getByTestId('integration-created')).toHaveTextContent('The integration was created. Copy the secret now; it cannot be recovered later.')
    expect(screen.getByTestId('device-audio-uploaded')).toHaveTextContent('Recording uploaded and saved as a private note.')
  })

  it('lets the authenticated server preference replace the initial browser preference', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    const metaDescription = document.createElement('meta')
    metaDescription.name = 'description'
    metaDescription.dataset.localizationTest = 'true'
    document.head.append(metaDescription)
    renderLocalization()

    fireEvent.click(screen.getByRole('button', { name: 'Apply saved preference' }))

    expect(screen.getByTestId('locale')).toHaveTextContent('es-ES')
    expect(document.documentElement.lang).toBe('es-ES')
    expect(metaDescription.content).toBe(localizationCatalogs['es-ES']['app.metaDescription'])
    expect(window.localStorage.getItem('dictatia.preferredLanguage')).toBe('es-ES')
    expect(screen.getByTestId('count')).toHaveTextContent('Se muestran 2 de 5 compromisos abiertos.')
    expect(screen.getByTestId('duplicate-title')).toHaveTextContent('Posible cliente duplicado: Cliente Demo. ¿Quieres continuar?')
  })

  it('keeps catalog keys and interpolation placeholders aligned across locales', () => {
    const englishKeys = Object.keys(localizationCatalogs.en).sort()
    const spanishKeys = Object.keys(localizationCatalogs['es-ES']).sort()
    expect(spanishKeys).toEqual(englishKeys)

    const placeholders = (template: string) => [...template.matchAll(/\{([A-Za-z0-9_]+)\}/g)].map(match => match[1]).sort()
    for (const key of englishKeys as Array<keyof typeof localizationCatalogs.en>) {
      expect(localizationCatalogs.en[key].trim()).not.toBe('')
      expect(localizationCatalogs['es-ES'][key].trim()).not.toBe('')
      expect(placeholders(localizationCatalogs['es-ES'][key])).toEqual(placeholders(localizationCatalogs.en[key]))
    }
  })

  it('updates the document language and localized metadata when the user switches language', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    const metaDescription = document.createElement('meta')
    metaDescription.name = 'description'
    metaDescription.dataset.localizationTest = 'true'
    document.head.append(metaDescription)
    renderLocalization()

    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })

    expect(screen.getByTestId('locale')).toHaveTextContent('es-ES')
    expect(document.documentElement.lang).toBe('es-ES')
    expect(metaDescription.content).toBe(localizationCatalogs['es-ES']['app.metaDescription'])
  })

  it('localizes native network and parse failures without losing already localized application messages', () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'es-ES')

    render(<LocalizationProvider><FailureMessageProbe /></LocalizationProvider>)

    expect(screen.getByTestId('network-failure')).toHaveTextContent('La solicitud ha fallado.')
    expect(screen.getByTestId('parse-failure')).toHaveTextContent('La solicitud ha fallado.')
    expect(screen.getByTestId('localized-failure')).toHaveTextContent('Mensaje localizado')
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

import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import type { ComponentProps, FormEvent } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { LoginExperience } from './LoginExperience'
import { LocalizationProvider } from './localization'

const languageStorageKey = 'dictatia.preferredLanguage'

function renderLogin(language: 'en' | 'es-ES' = 'en', overrides: Partial<ComponentProps<typeof LoginExperience>> = {}) {
  window.localStorage.setItem(languageStorageKey, language)
  const props: ComponentProps<typeof LoginExperience> = {
    onSubmit: event => event.preventDefault(),
    onForgotPassword: vi.fn(),
    onCompleteInvitation: vi.fn(),
    error: null,
    message: null,
    loginRetryAfterSeconds: 0,
    ...overrides,
  }
  return render(<LocalizationProvider><LoginExperience {...props} /></LocalizationProvider>)
}

describe('LoginExperience', () => {
  afterEach(() => {
    cleanup()
    window.localStorage.removeItem(languageStorageKey)
    vi.restoreAllMocks()
  })

  it('shows the exact English brand copy and an accessible, keyboard-usable login form', () => {
    renderLogin()

    expect(screen.getByRole('heading', { level: 1, name: 'Every conversation matters.' })).toBeInTheDocument()
    expect(screen.getByText('Turn commercial conversations into meaningful knowledge.')).toBeInTheDocument()
    expect(screen.getByRole('main', { name: 'Every conversation matters.' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'Sign in to Dictatia' })).toBeInTheDocument()
    expect(screen.getByRole('textbox', { name: 'Email' })).toHaveAttribute('autocomplete', 'email')
    expect(screen.getByLabelText('Password')).toHaveAttribute('autocomplete', 'current-password')
    expect(screen.getByRole('combobox', { name: 'Language' })).toHaveValue('en')
    expect(screen.getByRole('navigation', { name: 'Account actions' })).toBeInTheDocument()

    const password = screen.getByLabelText('Password')
    expect(password).toHaveAttribute('maxlength', '128')
    expect(password).toBeRequired()
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeEnabled()
  })

  it('shows the required Spanish copy and updates the accessible language selector', () => {
    renderLogin('es-ES')

    expect(screen.getByRole('heading', { level: 1, name: 'Cada conversación cuenta.' })).toBeInTheDocument()
    expect(screen.getByText('Transforma tus conversaciones comerciales en conocimiento útil.')).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Idioma' })).toHaveValue('es-ES')
    expect(screen.getByRole('heading', { level: 2, name: 'Iniciar sesión en Dictatia' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Iniciar sesión' })).toBeInTheDocument()

    fireEvent.change(screen.getByRole('combobox', { name: 'Idioma' }), { target: { value: 'en' } })
    expect(screen.getByRole('heading', { level: 1, name: 'Every conversation matters.' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Language' })).toHaveValue('en')
  })

  it('preserves submit and navigation callbacks and exposes rate-limit guidance accessibly', () => {
    const onSubmit = vi.fn((event: FormEvent<HTMLFormElement>) => event.preventDefault())
    const onForgotPassword = vi.fn()
    const onCompleteInvitation = vi.fn()
    renderLogin('en', {
      onSubmit,
      onForgotPassword,
      onCompleteInvitation,
      error: 'Too many login attempts. Please try again in 2 minutes.',
      loginRetryAfterSeconds: 90,
    })

    const form = screen.getByRole('button', { name: 'Sign in' }).closest('form')!
    expect(form).toHaveAttribute('aria-describedby', 'login-rate-limit-error login-rate-limit-countdown')
    expect(screen.getByRole('alert')).toHaveTextContent('Too many login attempts. Please try again in 2 minutes.')
    expect(screen.getByText('01:30').parentElement).toHaveTextContent('Try again in 01:30.')
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled()

    fireEvent.click(screen.getByRole('button', { name: 'Forgot password' }))
    fireEvent.click(screen.getByRole('button', { name: 'Complete registration by invitation' }))
    expect(onForgotPassword).toHaveBeenCalledOnce()
    expect(onCompleteInvitation).toHaveBeenCalledOnce()

    act(() => fireEvent.submit(form))
    expect(onSubmit).toHaveBeenCalledOnce()
  })

  it('keeps form, language selection and navigation in accessible responsive landmarks', () => {
    const { container } = renderLogin()
    const layout = container.querySelector('.login-experience-layout')

    expect(layout?.querySelector('.login-experience-brand')).toBeInTheDocument()
    expect(layout?.querySelector('.login-experience-form-panel')).toBeInTheDocument()
    expect(layout?.querySelector('.login-experience-language .language-selector select')).toBeInTheDocument()
    expect(layout?.querySelector('.login-experience-links')).toBeInTheDocument()
    expect(document.querySelector('.login-experience-art')).toHaveAttribute('aria-hidden', 'true')
    expect(document.querySelector('.login-experience-art')).toHaveAttribute('focusable', 'false')
    expect(container.querySelector('video')).not.toBeInTheDocument()
  })
})

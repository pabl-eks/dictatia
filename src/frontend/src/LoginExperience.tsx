import type { FormEvent, KeyboardEvent } from 'react'
import { LanguageSelector, useLocalization } from './localization'
import './LoginExperience.css'

type LoginExperienceProps = {
  onSubmit: (event: FormEvent<HTMLFormElement>) => void
  onForgotPassword: () => void
  onCompleteInvitation: () => void
  error: string | null
  message?: string | null
  loginRetryAfterSeconds: number
}

function formatCountdown(seconds: number) {
  const minutes = Math.floor(seconds / 60).toString().padStart(2, '0')
  const remainingSeconds = (seconds % 60).toString().padStart(2, '0')
  return `${minutes}:${remainingSeconds}`
}

export function LoginExperience({ onSubmit, onForgotPassword, onCompleteInvitation, error, message, loginRetryAfterSeconds }: LoginExperienceProps) {
  const { t } = useLocalization()
  const loginRateLimited = loginRetryAfterSeconds > 0
  const submitOnEnter = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') return
    event.preventDefault()
    event.currentTarget.form?.requestSubmit()
  }

  return (
    <main className="login-experience" aria-labelledby="login-brand-title">
      <div className="login-experience-layout">
        <section className="login-experience-brand" aria-label={t('auth.loginExperience.kicker')}>
          <p className="login-experience-kicker">{t('auth.loginExperience.kicker')}</p>
          <div className="login-experience-story">
            <svg className="login-experience-art" viewBox="0 0 560 390" aria-hidden="true" focusable="false">
              <defs>
                <linearGradient id="login-line-gradient" x1="0" x2="1" y1="0" y2="1">
                  <stop offset="0" stopColor="#78d5c5" stopOpacity=".12" />
                  <stop offset=".56" stopColor="#78d5c5" stopOpacity=".85" />
                  <stop offset="1" stopColor="#f1b866" stopOpacity=".9" />
                </linearGradient>
                <radialGradient id="login-glow-gradient">
                  <stop stopColor="#78d5c5" stopOpacity=".5" />
                  <stop offset="1" stopColor="#78d5c5" stopOpacity="0" />
                </radialGradient>
              </defs>
              <circle className="login-art-glow" cx="282" cy="186" r="155" fill="url(#login-glow-gradient)" />
              <g className="login-art-orbit">
                <ellipse cx="280" cy="190" rx="205" ry="84" transform="rotate(-25 280 190)" fill="none" stroke="url(#login-line-gradient)" strokeWidth="1.5" />
                <ellipse cx="280" cy="190" rx="152" ry="126" transform="rotate(32 280 190)" fill="none" stroke="#78d5c5" strokeOpacity=".22" strokeWidth="1" />
              </g>
              <path d="M96 262c44-3 54-59 99-61 42-2 57 48 101 43 42-5 48-61 95-65 34-3 49 25 73 31" fill="none" stroke="url(#login-line-gradient)" strokeWidth="3" strokeLinecap="round" />
              <path d="M105 278h320" fill="none" stroke="#78d5c5" strokeOpacity=".15" strokeWidth="1" />
              <circle cx="195" cy="201" r="7" fill="#78d5c5" />
              <circle cx="296" cy="244" r="8" fill="#f1b866" />
              <circle cx="391" cy="179" r="6" fill="#78d5c5" />
              <circle cx="463" cy="210" r="4" fill="#f1b866" />
              <path d="M134 116h88M134 133h54M354 304h74M354 321h48" stroke="#b4c4d0" strokeOpacity=".35" strokeWidth="3" strokeLinecap="round" />
              <circle cx="135" cy="116" r="4" fill="#78d5c5" />
              <circle cx="428" cy="304" r="4" fill="#f1b866" />
            </svg>
            <div className="login-experience-copy">
              <h1 id="login-brand-title">{t('auth.loginExperience.headline')}</h1>
              <p>{t('auth.loginExperience.description')}</p>
            </div>
          </div>
          <p className="login-experience-brand-mark" aria-hidden="true">Dictatia</p>
        </section>

        <section className="login-experience-form-panel" aria-labelledby="login-form-title">
          <div className="login-experience-language"><LanguageSelector /></div>
          <div className="login-experience-form-content">
            <p className="eyebrow">{t('nav.sharedWorkspace')}</p>
            <h2 id="login-form-title">{t('auth.signInTitle')}</h2>
            <p className="login-experience-form-description">{t('auth.loginExperience.formDescription')}</p>
            {message && <p className="login-experience-message" role="status">{message}</p>}
            <form className="auth-form login-experience-form" onSubmit={onSubmit} aria-describedby={loginRateLimited ? 'login-rate-limit-error login-rate-limit-countdown' : undefined}>
              <label htmlFor="login-email">{t('auth.email')}
                <input id="login-email" name="email" type="email" required maxLength={320} autoComplete="email" />
              </label>
              <label htmlFor="login-password">{t('auth.password')}
                <input id="login-password" name="password" type="password" required maxLength={128} autoComplete="current-password" onKeyDown={submitOnEnter} />
              </label>
              <button className="login-experience-submit" type="submit" disabled={loginRateLimited}>{t('auth.signIn')}</button>
            </form>
            {error && <p id={loginRateLimited ? 'login-rate-limit-error' : undefined} role="alert" className="login-experience-error">{error}</p>}
            {loginRateLimited && <p id="login-rate-limit-countdown" className="login-experience-countdown">{t('auth.retryCountdownBefore')} <span aria-live="off">{formatCountdown(loginRetryAfterSeconds)}</span>{t('auth.retryCountdownAfter')}</p>}
            <nav className="login-experience-links" aria-label={t('nav.accountActions')}>
              <button className="link-button" type="button" onClick={onForgotPassword}>{t('auth.forgotPassword')}</button>
              <button className="link-button" type="button" onClick={onCompleteInvitation}>{t('auth.completeInvitation')}</button>
            </nav>
          </div>
          <p className="login-experience-footnote">{t('auth.loginExperience.privateWorkspace')}</p>
        </section>
      </div>
    </main>
  )
}

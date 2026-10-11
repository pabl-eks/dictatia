import { FormEvent, KeyboardEvent, ReactNode, useCallback, useEffect, useState } from 'react'

type Screen = 'checking' | 'unavailable' | 'bootstrap' | 'login' | 'invite-request' | 'invite-accept' | 'password-recovery-request' | 'password-recovery-confirm' | 'change-password' | 'authenticated'
type User = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER' }
type Problem = { code?: string; title?: string }
type Invitation = { id: string; email: string; status: string; createdAtUtc: string; expiresAtUtc: string; lastOtpDeliveryStatus?: string | null; lastInvitationEmailAttemptAtUtc?: string | null; lastInvitationEmailDeliveryStatus?: 'PENDING' | 'SENT' | 'FAILED' | null }
type AdminUser = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER'; isActive: boolean }

const genericOtpMessage = 'If the address has a valid invitation, a verification code has been sent.'

export default function App() {
  const [screen, setScreen] = useState<Screen>('checking')
  const [statusCode, setStatusCode] = useState<number | null>(null)
  const [user, setUser] = useState<User | null>(null)
  const [invitationEmail, setInvitationEmail] = useState('')
  const [recoveryEmail, setRecoveryEmail] = useState('')
  const [invitations, setInvitations] = useState<Invitation[]>([])
  const [users, setUsers] = useState<AdminUser[]>([])
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [emailSendingMessage, setEmailSendingMessage] = useState<string | null>(null)

  const runEmailAction = async (label: string, action: () => Promise<Response>) => {
    setEmailSendingMessage(label)
    try { return await action() } finally { setEmailSendingMessage(null) }
  }

  const initialize = useCallback(async () => {
    setScreen('checking')
    setError(null)
    try {
      const readiness = await fetch('/health/ready', { headers: { Accept: 'application/json' } })
      setStatusCode(readiness.status)
      if (!readiness.ok) { setScreen('unavailable'); return }
      const statusResponse = await fetch('/api/v1/auth/bootstrap/status', { credentials: 'include' })
      if (!statusResponse.ok) { setScreen('unavailable'); return }
      const status = await statusResponse.json() as { available: boolean }
      if (status.available) { setScreen('bootstrap'); return }
      const meResponse = await fetch('/api/v1/auth/me', { credentials: 'include' })
      if (meResponse.ok) {
        setUser(await meResponse.json() as User)
        setScreen('authenticated')
      } else {
        const query = new URLSearchParams(window.location.search)
        if (query.get('flow') === 'invitation-registration') {
          const fragment = new URLSearchParams(window.location.hash.replace(/^#/, ''))
          setInvitationEmail(fragment.get('email') ?? '')
          setScreen('invite-request')
        } else {
          setScreen('login')
        }
      }
    } catch {
      setStatusCode(null)
      setScreen('unavailable')
    }
  }, [])

  useEffect(() => { void initialize() }, [initialize])

  useEffect(() => {
    if (screen !== 'authenticated' || user?.role !== 'ADMIN') return
    void loadAdministration()
  }, [screen, user?.role])

  const postWithCsrf = async (path: string, body?: unknown, headers: Record<string, string> = {}) => {
    const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!csrfResponse.ok) throw new Error('Unable to obtain a CSRF token.')
    const csrf = await csrfResponse.json() as { token: string }
    return fetch(path, {
      method: 'POST', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token, ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  }

  const patchWithCsrf = async (path: string, body: unknown) => {
    const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!csrfResponse.ok) throw new Error('Unable to obtain a CSRF token.')
    const csrf = await csrfResponse.json() as { token: string }
    return fetch(path, {
      method: 'PATCH', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token },
      body: JSON.stringify(body),
    })
  }

  const readProblem = async (response: Response) => {
    try {
      const problem = await response.json() as Problem
      return problem.title ?? problem.code ?? `Request failed (${response.status}).`
    } catch { return `Request failed (${response.status}).` }
  }

  const submitBootstrap = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    await submitAuth('/api/v1/auth/bootstrap', { email: form.get('email'), displayName: form.get('displayName'), password: form.get('password') }, true)
  }

  const submitLogin = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/login', { email: form.get('email'), password: form.get('password') })
      if (!response.ok) { setError(await readProblem(response)); return }
      const meResponse = await fetch('/api/v1/auth/me', { credentials: 'include' })
      if (!meResponse.ok) { setError('The session could not be verified.'); return }
      setUser(await meResponse.json() as User)
      setScreen('authenticated')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitAuth = async (path: string, body: unknown, created: boolean) => {
    setError(null)
    try {
      const response = await postWithCsrf(path, body)
      if (!response.ok) { setError(await readProblem(response)); return }
      const nextUser = created ? await response.json() as User : await (await fetch('/api/v1/auth/me', { credentials: 'include' })).json() as User
      setUser(nextUser)
      setScreen('authenticated')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitOtpRequest = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const email = String(form.get('email') ?? '')
    setError(null); setMessage(null)
    try {
      const response = await runEmailAction('Sending invitation verification email...', () => postWithCsrf('/api/v1/auth/invitations/otp/request', { email }))
      if (!response.ok) { setError(await readProblem(response)); return }
      setInvitationEmail(email)
      setMessage(genericOtpMessage)
      setScreen('invite-accept')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitInvitation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    if (form.get('password') !== form.get('retypePassword')) {
      setError('New passwords do not match.')
      return
    }
    try {
      const response = await postWithCsrf('/api/v1/auth/invitations/accept', {
        email: form.get('email'), code: form.get('code'), displayName: form.get('displayName'), password: form.get('password'),
      })
      if (!response.ok) { setError(await readProblem(response)); return }
      setUser(await response.json() as User)
      setMessage(null)
      setScreen('authenticated')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitPasswordRecoveryRequest = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const email = String(form.get('email') ?? '')
    setError(null); setMessage(null)
    try {
      const response = await runEmailAction('Sending password recovery email...', () => postWithCsrf('/api/v1/auth/password-recovery/request', { email }))
      if (!response.ok) { setError(await readProblem(response)); return }
      setRecoveryEmail(email)
      setMessage('If the address is eligible, recovery instructions have been sent.')
      setScreen('password-recovery-confirm')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitPasswordRecoveryConfirmation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/password-recovery/confirm', {
        email: form.get('email'), code: form.get('code'), newPassword: form.get('newPassword'),
      })
      if (!response.ok) { setError(await readProblem(response)); return }
      setUser(null)
      setMessage('Your password was changed. Sign in with your new password.')
      setScreen('login')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const submitPasswordChange = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    if (form.get('newPassword') !== form.get('confirmNewPassword')) {
      setError('New passwords do not match.')
      return
    }
    try {
      const response = await postWithCsrf('/api/v1/auth/password/change', {
        currentPassword: form.get('currentPassword'), newPassword: form.get('newPassword'),
      })
      if (!response.ok) {
        if (response.status === 401) { setUser(null); setScreen('login') }
        setError(await readProblem(response)); return
      }
      setUser(null)
      setMessage('Your password was changed. Sign in again.')
      setScreen('login')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const logout = async () => {
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/logout')
      if (!response.ok) { setError(await readProblem(response)); return }
      setUser(null); setScreen('login')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const loadAdministration = async () => {
    try {
      const [invitationResponse, usersResponse] = await Promise.all([
        fetch('/api/v1/admin/invitations?page=1&pageSize=25', { credentials: 'include' }),
        fetch('/api/v1/admin/users?page=1&pageSize=25', { credentials: 'include' }),
      ])
      if (invitationResponse.ok) setInvitations((await invitationResponse.json() as { items: Invitation[] }).items)
      if (usersResponse.ok) setUsers((await usersResponse.json() as { items: AdminUser[] }).items)
    } catch { setError('Administration data could not be loaded.') }
  }

  const createInvitation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setError(null); setMessage(null)
    try {
      const response = await runEmailAction('Sending invitation email...', () => postWithCsrf('/api/v1/admin/invitations', { email: form.get('email') }, { 'Idempotency-Key': crypto.randomUUID() }))
      if (!response.ok) { setError(await readProblem(response)); return }
      const invitation = await response.json() as Invitation
      setMessage(invitation.lastInvitationEmailDeliveryStatus === 'FAILED'
        ? 'The invitation was created, but the notification email failed. The recipient can still open Dictatia and request an OTP, and you can resend the email.'
        : 'The invitation was created. An email delivery attempt was made; the recipient can open the email link and request an OTP.')
      formElement.reset()
      await loadAdministration()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const revokeInvitation = async (invitation: Invitation) => {
    setError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/invitations/${invitation.id}/revoke`)
      if (!response.ok) { setError(await readProblem(response)); return }
      await loadAdministration()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const resendInvitation = async (invitation: Invitation) => {
    setError(null)
    try {
      const response = await runEmailAction('Resending invitation email...', () => postWithCsrf(`/api/v1/admin/invitations/${invitation.id}/resend`, undefined, { 'Idempotency-Key': crypto.randomUUID() }))
      if (!response.ok) { setError(await readProblem(response)); return }
      const result = await response.json() as { status: 'PENDING' | 'SENT' | 'FAILED' }
      setMessage(result.status === 'FAILED'
        ? 'The invitation email delivery failed. The invitation remains usable.'
        : result.status === 'PENDING'
          ? 'The notification result is unknown. Resending may produce a duplicate email.'
          : 'The invitation email was accepted by the configured SMTP server.')
      await loadAdministration()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const updateUserStatus = async (member: AdminUser) => {
    setError(null)
    try {
      const response = await patchWithCsrf(`/api/v1/admin/users/${member.id}`, { isActive: !member.isActive })
      if (!response.ok) { setError(await readProblem(response)); return }
      await loadAdministration()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const renderContent = () => {
    if (screen === 'checking') return <StatusCard message="Checking API readiness…" statusCode={statusCode} />
  if (screen === 'unavailable') return <StatusCard message="The API is not ready yet." statusCode={statusCode} onRetry={() => void initialize()} />
  if (screen === 'bootstrap') return <AuthForm title="Initialize Dictatia" submitLabel="Create administrator" onSubmit={submitBootstrap} fields={['displayName', 'email', 'password']} error={error} />
  if (screen === 'login') return <AuthForm title="Sign in to Dictatia" submitLabel="Sign in" onSubmit={submitLogin} fields={['email', 'password']} error={error} message={message} footer={<nav className="auth-links" aria-label="Account actions"><button className="link-button" type="button" onClick={() => { setError(null); setMessage(null); setScreen('password-recovery-request') }}>Forgot password</button><button className="link-button" type="button" onClick={() => { setError(null); setScreen('invite-request') }}>Complete registration by invitation</button></nav>} />
  if (screen === 'invite-request') return <AuthForm title="Request invitation code" submitLabel="Send verification code" onSubmit={submitOtpRequest} fields={['email']} initialEmail={invitationEmail} error={error} message={message} footer={<button className="link-button" type="button" onClick={() => { setError(null); setMessage(null); setScreen('login') }}>Back to sign in</button>} />
  if (screen === 'invite-accept') return <InvitationForm email={invitationEmail} onSubmit={submitInvitation} error={error} message={message} onBack={() => setScreen('invite-request')} />
  if (screen === 'password-recovery-request') return <AuthForm title="Recover your password" submitLabel="Send recovery code" onSubmit={submitPasswordRecoveryRequest} fields={['email']} error={error} message={message} footer={<button className="link-button" type="button" onClick={() => { setError(null); setMessage(null); setScreen('login') }}>Back to sign in</button>} />
  if (screen === 'password-recovery-confirm') return <PasswordRecoveryForm email={recoveryEmail} onSubmit={submitPasswordRecoveryConfirmation} error={error} message={message} onBack={() => setScreen('password-recovery-request')} />

    if (screen === 'change-password') return <ChangePasswordForm onSubmit={submitPasswordChange} error={error} onBack={() => setScreen('authenticated')} />

    return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Welcome, {user?.displayName}</h1><p className="lead">You are signed in as {user?.role}.</p>{message && <p role="status">{message}</p>}{error && <p role="alert">{error}</p>}{user?.role === 'ADMIN' && <AdminPanel invitations={invitations} users={users} onCreate={createInvitation} onRevokeInvitation={revokeInvitation} onResendInvitation={resendInvitation} onToggleUser={updateUserStatus} />}<div className="session-actions"><button type="button" onClick={() => setScreen('change-password')}>Change password</button><button type="button" onClick={() => void logout()}>Sign out</button></div></section></main>
  }

  return <>{renderContent()}{emailSendingMessage && <EmailSendingOverlay message={emailSendingMessage} />}</>
}

function EmailSendingOverlay({ message }: { message: string }) {
  return <div className="email-send-overlay" role="status" aria-live="polite" aria-busy="true" aria-label={message}>
    <div className="email-send-dialog">
      <span className="email-spinner" aria-hidden="true" />
      <p className="email-send-message">{message}</p>
      <p className="email-send-hint">Please keep this window open while the email is being sent.</p>
    </div>
  </div>
}

function StatusCard({ message, statusCode, onRetry }: { message: string; statusCode: number | null; onRetry?: () => void }) {
  return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Dictatia</h1><div className="status" role="status" aria-live="polite"><span className="status-dot" aria-hidden="true" />{message}</div>{statusCode !== null && <p className="status-code">HTTP {statusCode}</p>}{onRetry && <button type="button" onClick={onRetry}>Check again</button>}</section></main>
}

function AuthForm({ title, submitLabel, onSubmit, fields, initialEmail, error, message, footer }: { title: string; submitLabel: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; fields: string[]; initialEmail?: string; error: string | null; message?: string | null; footer?: ReactNode }) {
  const submitOnEnter = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') return
    event.preventDefault()
    event.currentTarget.form?.requestSubmit()
  }

  return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">{title}</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit}>{fields.includes('displayName') && <label>Display name<input name="displayName" required maxLength={120} autoComplete="name" /></label>}<label>Email<input name="email" type="email" required maxLength={320} defaultValue={initialEmail} autoComplete="email" /></label>{fields.includes('password') && <label>Password<input name="password" type="password" required minLength={12} maxLength={128} autoComplete="current-password" onKeyDown={submitOnEnter} /></label>}<button type="submit">{submitLabel}</button></form>{error && <p role="alert">{error}</p>}{footer && <div className="auth-footer">{footer}</div>}</section></main>
}

function InvitationForm({ email, onSubmit, error, message, onBack }: { email: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; message: string | null; onBack: () => void }) {
  return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Complete your registration</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit}><label>Email<input name="email" type="email" required maxLength={320} defaultValue={email} autoComplete="email" /></label><label>Verification code<input name="code" required minLength={6} maxLength={6} pattern="[0-9]{6}" inputMode="numeric" autoComplete="one-time-code" /></label><label>Display name<input name="displayName" required maxLength={120} autoComplete="name" /></label><label>Password<input name="password" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label><label>Retype password<input name="retypePassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label><button type="submit">Create member account</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>Request another code</button></section></main>
}

function PasswordRecoveryForm({ email, onSubmit, error, message, onBack }: { email: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; message: string | null; onBack: () => void }) {
  return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Reset your password</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit}><label>Email<input name="email" type="email" required maxLength={320} defaultValue={email} autoComplete="email" /></label><label>Recovery code<input name="code" required minLength={6} maxLength={6} pattern="[0-9]{6}" inputMode="numeric" autoComplete="one-time-code" /></label><label>New password<input name="newPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label><button type="submit">Reset password</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>Request another code</button></section></main>
}

function ChangePasswordForm({ onSubmit, error, onBack }: { onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; onBack: () => void }) {
  return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Change your password</h1><form className="auth-form" onSubmit={onSubmit}><label>Current password<input name="currentPassword" type="password" required minLength={1} maxLength={128} autoComplete="current-password" /></label><label>New password<input name="newPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label><label>Retype new password<input name="confirmNewPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label><button type="submit">Change password</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>Back</button></section></main>
}

function AdminPanel({ invitations, users, onCreate, onRevokeInvitation, onResendInvitation, onToggleUser }: { invitations: Invitation[]; users: AdminUser[]; onCreate: (event: FormEvent<HTMLFormElement>) => void; onRevokeInvitation: (invitation: Invitation) => void; onResendInvitation: (invitation: Invitation) => void; onToggleUser: (user: AdminUser) => void }) {
  const [now, setNow] = useState(Date.now())
  useEffect(() => { const timer = window.setInterval(() => setNow(Date.now()), 1_000); return () => window.clearInterval(timer) }, [])
  return <div className="admin-panel"><h2>Administration</h2><form className="auth-form" onSubmit={onCreate}><label>Invite email<input name="email" type="email" required maxLength={320} autoComplete="email" /></label><button type="submit">Create invitation</button></form><h3>Invitations</h3><ul className="admin-list">{invitations.map(invitation => <li className="admin-list-item" key={invitation.id}><span className="admin-list-content">{invitation.email} - {invitation.status} - invitation email: {invitation.lastInvitationEmailDeliveryStatus ?? 'NOT_ATTEMPTED'}{isStalePending(invitation, now) && <><br /><small role="note">The result is unknown; resending may produce a duplicate email.</small></>}</span>{canResend(invitation, now) && <button className="admin-list-action" type="button" onClick={() => onResendInvitation(invitation)}>Resend invitation email</button>}{invitation.status === 'PENDING' && <button className="admin-list-action" type="button" onClick={() => onRevokeInvitation(invitation)}>Revoke</button>}</li>)}</ul><h3>Users</h3><ul className="admin-list">{users.map(member => <li className="admin-list-item" key={member.id}><span className="admin-list-content">{member.email} - {member.role}</span><button className="admin-list-action" type="button" onClick={() => onToggleUser(member)}>{member.isActive ? 'Deactivate' : 'Reactivate'}</button></li>)}</ul></div>
}

function isStalePending(invitation: Invitation, now: number) {
  return invitation.lastInvitationEmailDeliveryStatus === 'PENDING' && invitation.lastInvitationEmailAttemptAtUtc != null && now - Date.parse(invitation.lastInvitationEmailAttemptAtUtc) >= 60_000
}

function canResend(invitation: Invitation, now: number) {
  return invitation.status === 'PENDING' && (invitation.lastInvitationEmailDeliveryStatus === 'FAILED' || isStalePending(invitation, now))
}

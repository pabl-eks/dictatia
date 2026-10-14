import { FormEvent, KeyboardEvent, ReactNode, useCallback, useEffect, useRef, useState } from 'react'

type Screen = 'checking' | 'unavailable' | 'bootstrap' | 'login' | 'invite-request' | 'invite-accept' | 'password-recovery-request' | 'password-recovery-confirm' | 'change-password' | 'authenticated'
type User = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER' }
type Problem = { code?: string; title?: string; detail?: string }
type Invitation = { id: string; email: string; status: string; createdAtUtc: string; expiresAtUtc: string; lastOtpDeliveryStatus?: string | null; lastInvitationEmailAttemptAtUtc?: string | null; lastInvitationEmailDeliveryStatus?: 'PENDING' | 'SENT' | 'FAILED' | null }
type AdminUser = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER'; isActive: boolean }
type IntegrationStatus = 'ACTIVE' | 'DEACTIVATED'
type CredentialStatus = 'ACTIVE' | 'EXPIRED' | 'REVOKED'
type Integration = { id: string; identifier: string; name: string; status: IntegrationStatus; createdAtUtc: string; deactivatedAtUtc: string | null }
type IntegrationCredential = { id: string; integrationId: string; keyId: string; name: string; permissions: string[]; status: CredentialStatus; createdAtUtc: string; expiresAtUtc: string; revokedAtUtc: string | null }
type IntegrationSecretResponse = { integration: Integration; credential: IntegrationCredential; secret: string | null; replayed: boolean }
type PagedResponse<T> = { items: T[]; page: number; pageSize: number; totalCount: number }
type Customer = { id: string; legalName: string; tradeName: string | null; taxIdentifier: string | null; taxCountryCode: string; email: string | null; phone: string | null; website: string | null; notes: string | null; isActive: boolean; addresses: CustomerAddress[] }
type CustomerAddress = { id: string; customerId: string; label: string | null; addressLine1: string | null; addressLine2: string | null; addressLine3: string | null; postalCode: string | null; locality: string | null; province: string | null; countryCode: string; isPrimary: boolean }
type CustomerListItem = Pick<Customer, 'id' | 'legalName' | 'tradeName' | 'taxIdentifier' | 'taxCountryCode' | 'email' | 'phone' | 'isActive'> & { updatedAtUtc: string }

const genericOtpMessage = 'If the address has a valid invitation, a verification code has been sent.'

export default function App() {
  const [screen, setScreen] = useState<Screen>('checking')
  const [statusCode, setStatusCode] = useState<number | null>(null)
  const [user, setUser] = useState<User | null>(null)
  const [invitationEmail, setInvitationEmail] = useState('')
  const [recoveryEmail, setRecoveryEmail] = useState('')
  const [invitations, setInvitations] = useState<Invitation[]>([])
  const [users, setUsers] = useState<AdminUser[]>([])
  const [integrations, setIntegrations] = useState<Integration[]>([])
  const [integrationsLoaded, setIntegrationsLoaded] = useState(false)
  const [integrationPage, setIntegrationPage] = useState(1)
  const [integrationTotalCount, setIntegrationTotalCount] = useState(0)
  const [credentialsByIntegration, setCredentialsByIntegration] = useState<Record<string, IntegrationCredential[]>>({})
  const [credentialPages, setCredentialPages] = useState<Record<string, number>>({})
  const [credentialTotals, setCredentialTotals] = useState<Record<string, number>>({})
  const [secretResponse, setSecretResponse] = useState<IntegrationSecretResponse | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [emailSendingMessage, setEmailSendingMessage] = useState<string | null>(null)
  const adminLoadStarted = useRef(false)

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
    if (adminLoadStarted.current) return
    adminLoadStarted.current = true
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
      cache: 'no-store',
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
      return problem.detail ?? problem.title ?? problem.code ?? `Request failed (${response.status}).`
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
      setUser(null); adminLoadStarted.current = false; setScreen('login')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const loadIntegrationCredentials = async (integration: Integration, page = credentialPages[integration.id] ?? 1) => {
    try {
      const response = await fetch(`/api/v1/admin/integrations/${integration.id}/credentials?page=${page}&pageSize=25`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) return
      const result = await response.json() as PagedResponse<IntegrationCredential>
      setCredentialsByIntegration(previous => ({ ...previous, [integration.id]: result.items }))
      setCredentialPages(previous => ({ ...previous, [integration.id]: result.page }))
      setCredentialTotals(previous => ({ ...previous, [integration.id]: result.totalCount }))
    } catch { setError('Integration credentials could not be loaded.') }
  }

  const loadIntegrations = async (page = integrationPage) => {
    try {
      const response = await fetch(`/api/v1/admin/integrations?page=${page}&pageSize=10`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setIntegrationsLoaded(true); return }
      const result = await response.json() as PagedResponse<Integration>
      setIntegrations(result.items)
      setIntegrationsLoaded(true)
      setIntegrationPage(result.page)
      setIntegrationTotalCount(result.totalCount)
      setCredentialsByIntegration({})
      setCredentialPages({})
      setCredentialTotals({})
      await Promise.all(result.items.map(integration => loadIntegrationCredentials(integration, 1)))
    } catch { setError('Integration data could not be loaded.') }
  }

  const loadAdministration = async (page = integrationPage) => {
    try {
      const [invitationResponse, usersResponse] = await Promise.all([
        fetch('/api/v1/admin/invitations?page=1&pageSize=25', { credentials: 'include', cache: 'no-store' }),
        fetch('/api/v1/admin/users?page=1&pageSize=25', { credentials: 'include', cache: 'no-store' }),
      ])
      if (invitationResponse.ok) {
        const invitationResult = await invitationResponse.json() as { items: Invitation[] }
        setInvitations(invitationResult.items)
      }
      if (usersResponse.ok) setUsers((await usersResponse.json() as { items: AdminUser[] }).items)
    } catch { setError('Administration data could not be loaded.') }
  }

  const createIntegration = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setError(null); setMessage(null)
    try {
      const response = await postWithCsrf('/api/v1/admin/integrations', {
        identifier: form.get('identifier'),
        name: form.get('name'),
        credentialName: form.get('credentialName'),
        permissions: ['integration.self.read'],
        expiresInDays: Number(form.get('expiresInDays') || 365),
      }, { 'Idempotency-Key': crypto.randomUUID() })
      if (!response.ok) { setError(await readProblem(response)); return }
      const result = await response.json() as IntegrationSecretResponse
      if (result.secret) setSecretResponse(result)
      setMessage(result.replayed ? 'The integration already exists. Its secret cannot be shown again.' : 'The integration was created. Copy the secret now; it cannot be recovered later.')
      formElement.reset()
      await loadIntegrations()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const createIntegrationCredential = async (integration: Integration, event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setError(null); setMessage(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/credentials`, {
        credentialName: form.get('credentialName'),
        permissions: ['integration.self.read'],
        expiresInDays: Number(form.get('expiresInDays') || 365),
      }, { 'Idempotency-Key': crypto.randomUUID() })
      if (!response.ok) { setError(await readProblem(response)); return }
      const result = await response.json() as IntegrationSecretResponse
      if (result.secret) setSecretResponse(result)
      setMessage(result.replayed ? 'The credential already exists. Its secret cannot be shown again.' : 'The credential was created. Copy the secret now; it cannot be recovered later.')
      formElement.reset()
      await loadIntegrationCredentials(integration, credentialPages[integration.id] ?? 1)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const revokeIntegrationCredential = async (integration: Integration, credential: IntegrationCredential) => {
    setError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/credentials/${credential.id}/revoke`)
      if (!response.ok) { setError(await readProblem(response)); return }
      await loadIntegrationCredentials(integration)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  const deactivateIntegration = async (integration: Integration) => {
    setError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/deactivate`)
      if (!response.ok) { setError(await readProblem(response)); return }
      await loadIntegrations()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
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

    return <main className="shell"><section className="card" aria-labelledby="title"><p className="eyebrow">Shared workspace</p><h1 id="title">Welcome, {user?.displayName}</h1><p className="lead">You are signed in as {user?.role}.</p>{message && <p role="status">{message}</p>}{error && <p role="alert">{error}</p>}<CustomerArea readProblem={readProblem} /><div className="session-actions"><button type="button" onClick={() => setScreen('change-password')}>Change password</button><button type="button" onClick={() => void logout()}>Sign out</button></div>{user?.role === 'ADMIN' && <AdminPanel invitations={invitations} users={users} integrations={integrations} integrationsLoaded={integrationsLoaded} integrationPage={integrationPage} integrationTotalCount={integrationTotalCount} credentialsByIntegration={credentialsByIntegration} credentialPages={credentialPages} credentialTotals={credentialTotals} onCreate={createInvitation} onRevokeInvitation={revokeInvitation} onResendInvitation={resendInvitation} onToggleUser={updateUserStatus} onCreateIntegration={createIntegration} onCreateCredential={createIntegrationCredential} onRevokeCredential={revokeIntegrationCredential} onDeactivateIntegration={deactivateIntegration} onLoadIntegrations={loadIntegrations} onLoadCredentials={loadIntegrationCredentials} />}</section></main>
  }

  return <>{renderContent()}{emailSendingMessage && <EmailSendingOverlay message={emailSendingMessage} />}{secretResponse && <IntegrationSecretModal result={secretResponse} onClose={() => setSecretResponse(null)} />}</>
}

function CustomerArea({ readProblem }: { readProblem: (response: Response) => Promise<string> }) {
  const [open, setOpen] = useState(false)
  const [items, setItems] = useState<CustomerListItem[]>([])
  const [total, setTotal] = useState(0)
  const [query, setQuery] = useState('')
  const [locality, setLocality] = useState('')
  const [countryCode, setCountryCode] = useState('')
  const [activeFilter, setActiveFilter] = useState('')
  const [page, setPage] = useState(1)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [selected, setSelected] = useState<Customer | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [countries, setCountries] = useState<{ code: string; name: string }[]>([])
  const [showCreate, setShowCreate] = useState(false)

  const csrf = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error('Unable to obtain a CSRF token.')
    return (await response.json() as { token: string }).token
  }

  const load = async (search = query, targetPage = page) => {
    setLoading(true); setError(null)
    try {
      const params = new URLSearchParams({ page: String(targetPage), pageSize: '25', sort: 'legalName', direction: 'asc' })
      if (search.trim()) params.set('q', search.trim())
      if (locality.trim()) params.set('locality', locality.trim())
      if (countryCode) params.set('countryCode', countryCode)
      if (activeFilter) params.set('isActive', activeFilter)
      const response = await fetch(`/api/v1/customers?${params.toString()}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setError(await readProblem(response)); return }
      const result = await response.json() as { items: CustomerListItem[]; total: number }
      setItems(result.items); setTotal(result.total)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Customers could not be loaded.') }
    finally { setLoading(false) }
  }

  useEffect(() => {
    if (!open) return
    void fetch('/api/v1/reference/countries', { credentials: 'include', cache: 'no-store' }).then(async response => response.ok ? setCountries(await response.json() as { code: string; name: string }[]) : undefined).catch(() => undefined)
  }, [open])

  useEffect(() => {
    if (!open) return
    const timer = window.setTimeout(() => void load(query, page), 300)
    return () => window.clearTimeout(timer)
  }, [open, query, locality, countryCode, activeFilter, page])

  const openCustomer = async (id: string) => {
    setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${id}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setError(await readProblem(response)); return }
      setSelected(await response.json() as Customer); setEtag(response.headers.get('ETag'))
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Customer could not be loaded.') }
  }

  const confirmPossibleDuplicate = async (legalName: string, tradeName: string | null, excludeCustomerId?: string) => {
    const params = new URLSearchParams({ legalName })
    if (tradeName) params.set('tradeName', tradeName)
    if (excludeCustomerId) params.set('excludeCustomerId', excludeCustomerId)
    try {
      const response = await fetch(`/api/v1/customers/duplicate-check?${params.toString()}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) return true
      const candidates = await response.json() as { legalName: string }[]
      return candidates.length === 0 || window.confirm(`Possible duplicate customer: ${candidates[0].legalName}. Continue?`)
    } catch { return true }
  }

  const createCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); const form = new FormData(event.currentTarget); setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '')
      if (!await confirmPossibleDuplicate(legalName, null)) return
      const addressLine1 = String(form.get('addressLine1') ?? '').trim()
      const response = await fetch('/api/v1/customers', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrf(), 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ legalName, taxIdentifier: form.get('taxIdentifier') || null, taxCountryCode: form.get('taxCountryCode') || 'ES', addresses: addressLine1 ? [{ addressLine1, countryCode: form.get('addressCountryCode') || 'ES', isPrimary: true }] : [] }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      const created = await response.json() as Customer; setSelected(created); setEtag(response.headers.get('ETag')); setShowCreate(false); setPage(1); await load(query, 1)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Customer could not be created.') }
  }

  const updateCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '').trim()
      const tradeName = String(form.get('tradeName') ?? '').trim() || null
      if ((legalName !== selected.legalName || tradeName !== selected.tradeName) && !await confirmPossibleDuplicate(legalName, tradeName, selected.id)) return
      const response = await fetch(`/api/v1/customers/${selected.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag }, body: JSON.stringify({ legalName: form.get('legalName'), tradeName: form.get('tradeName') || null, email: form.get('email') || null, phone: form.get('phone') || null, notes: form.get('notes') || null }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      setSelected(await response.json() as Customer); setEtag(response.headers.get('ETag')); await load()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Customer could not be updated.') }
  }

  const addAddress = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag, 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ label: form.get('label') || null, addressLine1: form.get('addressLine1') || null, locality: form.get('locality') || null, countryCode: form.get('countryCode') || 'ES', isPrimary: form.get('isPrimary') === 'on' }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id); event.currentTarget.reset()
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Address could not be added.') }
  }

  const updateAddress = async (address: CustomerAddress, event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses/${address.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag }, body: JSON.stringify({ addressLine1: form.get('addressLine1'), isPrimary: form.get('isPrimary') === 'on' }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Address could not be updated.') }
  }

  const deleteAddress = async (address: CustomerAddress) => {
    if (!selected || !etag || !window.confirm('Delete this address?')) return
    setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses/${address.id}`, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag } })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Address could not be deleted.') }
  }

  const pageCount = Math.max(1, Math.ceil(total / 25))
  if (!open) return <button type="button" onClick={() => { setPage(1); setOpen(true) }}>Customers</button>
  return <div className="customer-panel" aria-label="Customers">
    <div className="customer-panel-header"><h2>Customers</h2><button type="button" onClick={() => setOpen(false)}>Hide customers</button><button type="button" onClick={() => setShowCreate(value => !value)}>New customer</button></div>
    {showCreate && <form className="auth-form" onSubmit={createCustomer}><label>Legal name<input name="legalName" required maxLength={100} /></label><label>Tax identifier<input name="taxIdentifier" maxLength={20} /></label><label>Tax country<select name="taxCountryCode" defaultValue="ES"><option value="ES">Spain (ES)</option>{countries.filter(country => country.code !== 'ES').map(country => <option key={country.code} value={country.code}>{country.name} ({country.code})</option>)}</select></label><label>Initial address<input name="addressLine1" maxLength={50} /></label><label>Address country<select name="addressCountryCode" defaultValue="ES">{countries.map(country => <option key={country.code} value={country.code}>{country.name} ({country.code})</option>)}</select></label><button type="submit">Create customer</button></form>}
    <div className="customer-filters"><label>Search customers<input aria-label="Search customers" value={query} maxLength={100} onChange={event => { setPage(1); setQuery(event.target.value) }} /></label><label>Locality<input aria-label="Filter by locality" value={locality} maxLength={50} onChange={event => { setPage(1); setLocality(event.target.value) }} /></label><label>Status<select aria-label="Filter by status" value={activeFilter} onChange={event => { setPage(1); setActiveFilter(event.target.value) }}><option value="">All statuses</option><option value="true">Active</option><option value="false">Inactive</option></select></label><label>Country<select aria-label="Filter by country" value={countryCode} onChange={event => { setPage(1); setCountryCode(event.target.value) }}><option value="">All countries</option>{countries.map(country => <option key={country.code} value={country.code}>{country.name} ({country.code})</option>)}</select></label></div>
    {loading && <p role="status">Loading customers…</p>}{error && <p role="alert">{error}</p>}{!loading && items.length === 0 && <p role="status">No customers found.</p>}
    {items.length > 0 && <ul className="admin-list customer-list">{items.map(item => <li className="admin-list-item" key={item.id}><button type="button" className="admin-list-content customer-link" onClick={() => void openCustomer(item.id)}><strong>{item.legalName}</strong><br /><small>{item.tradeName ?? item.taxIdentifier ?? 'No additional identification'} · {item.isActive ? 'Active' : 'Inactive'}</small></button></li>)}</ul>}
    <p>{total} customer{total === 1 ? '' : 's'}</p><nav aria-label="Customer pagination" className="customer-pagination"><button type="button" disabled={page <= 1} onClick={() => setPage(value => Math.max(1, value - 1))}>Previous</button><span>Page {page} of {pageCount}</span><button type="button" disabled={page >= pageCount} onClick={() => setPage(value => Math.min(pageCount, value + 1))}>Next</button></nav>
    {selected && <section className="customer-detail" aria-labelledby="customer-detail-title"><div className="customer-panel-header"><h3 id="customer-detail-title">Customer detail</h3><button type="button" onClick={() => setSelected(null)}>Close</button></div><form className="auth-form" onSubmit={updateCustomer}><label>Legal name<input name="legalName" required maxLength={100} defaultValue={selected.legalName} /></label><label>Trade name<input name="tradeName" maxLength={100} defaultValue={selected.tradeName ?? ''} /></label><label>Email<input name="email" type="email" defaultValue={selected.email ?? ''} /></label><label>Phone<input name="phone" defaultValue={selected.phone ?? ''} /></label><label>Notes<textarea name="notes" defaultValue={selected.notes ?? ''} maxLength={4000} /></label><button type="submit">Save customer</button></form><h4>Addresses</h4><ul className="admin-list">{selected.addresses.map(address => <li className="admin-list-item" key={address.id}><form className="address-edit-form" onSubmit={event => void updateAddress(address, event)}><label>Address line<input name="addressLine1" maxLength={50} defaultValue={address.addressLine1 ?? ''} /></label><label className="checkbox-label"><input name="isPrimary" type="checkbox" defaultChecked={address.isPrimary} /> Primary</label><button type="submit">Save address</button><button type="button" onClick={() => void deleteAddress(address)}>Delete address</button></form></li>)}</ul><form className="auth-form" onSubmit={addAddress}><label>Label<input name="label" maxLength={50} /></label><label>Address line<input name="addressLine1" maxLength={50} /></label><label>Locality<input name="locality" maxLength={50} /></label><label>Country<select name="countryCode" defaultValue="ES">{countries.map(country => <option key={country.code} value={country.code}>{country.name} ({country.code})</option>)}</select></label><label className="checkbox-label"><input name="isPrimary" type="checkbox" /> Primary</label><button type="submit">Add address</button></form></section>}
  </div>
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

function AdminPanel({ invitations, users, integrations, integrationsLoaded, integrationPage, integrationTotalCount, credentialsByIntegration, credentialPages, credentialTotals, onCreate, onRevokeInvitation, onResendInvitation, onToggleUser, onCreateIntegration, onCreateCredential, onRevokeCredential, onDeactivateIntegration, onLoadIntegrations, onLoadCredentials }: {
  invitations: Invitation[]
  users: AdminUser[]
  integrations: Integration[]
  integrationsLoaded: boolean
  integrationPage: number
  integrationTotalCount: number
  credentialsByIntegration: Record<string, IntegrationCredential[]>
  credentialPages: Record<string, number>
  credentialTotals: Record<string, number>
  onCreate: (event: FormEvent<HTMLFormElement>) => void
  onRevokeInvitation: (invitation: Invitation) => void
  onResendInvitation: (invitation: Invitation) => void
  onToggleUser: (user: AdminUser) => void
  onCreateIntegration: (event: FormEvent<HTMLFormElement>) => void
  onCreateCredential: (integration: Integration, event: FormEvent<HTMLFormElement>) => void
  onRevokeCredential: (integration: Integration, credential: IntegrationCredential) => void
  onDeactivateIntegration: (integration: Integration) => void
  onLoadIntegrations: (page: number) => void
  onLoadCredentials: (integration: Integration, page: number) => void
}) {
  const [now, setNow] = useState(Date.now())
  const [expandedIntegrationId, setExpandedIntegrationId] = useState<string | null>(null)
  useEffect(() => { const timer = window.setInterval(() => setNow(Date.now()), 1_000); return () => window.clearInterval(timer) }, [])
  const integrationPageCount = Math.max(1, Math.ceil(integrationTotalCount / 10))
  return <div className="admin-panel"><h2>Administration</h2><form className="auth-form" onSubmit={onCreate}><label>Invite email<input name="email" type="email" required maxLength={320} autoComplete="email" /></label><button type="submit">Create invitation</button></form><h3>Invitations</h3><ul className="admin-list">{invitations.map(invitation => <li className="admin-list-item" key={invitation.id}><span className="admin-list-content">{invitation.email} - {invitation.status} - invitation email: {invitation.lastInvitationEmailDeliveryStatus ?? 'NOT_ATTEMPTED'}{isStalePending(invitation, now) && <><br /><small role="note">The result is unknown; resending may produce a duplicate email.</small></>}</span>{canResend(invitation, now) && <button className="admin-list-action" type="button" onClick={() => onResendInvitation(invitation)}>Resend invitation email</button>}{invitation.status === 'PENDING' && <button className="admin-list-action" type="button" onClick={() => onRevokeInvitation(invitation)}>Revoke</button>}</li>)}</ul>

    <h3>Integrations</h3>
    <form className="auth-form integration-form" onSubmit={onCreateIntegration}>
      <label>Integration identifier<input name="identifier" required minLength={1} maxLength={100} pattern="[a-z0-9][a-z0-9._-]*" placeholder="erp-production" /></label>
      <label>Integration name<input name="name" required minLength={1} maxLength={120} placeholder="ERP production" /></label>
      <label>First credential name<input name="credentialName" required minLength={1} maxLength={120} placeholder="ERP API key" /></label>
      <label>Expires in days<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label>
      <label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span>integration.self.read</span></label>
      <button type="submit">Create integration</button>
    </form>
    {!integrationsLoaded ? <button type="button" className="admin-list-action load-integrations" onClick={() => onLoadIntegrations(1)}>Load integrations</button> : integrations.length === 0 ? <p className="admin-empty">No integrations registered.</p> : <ul className="admin-list integration-list">{integrations.map(integration => {
      const credentials = credentialsByIntegration[integration.id] ?? []
      const credentialPage = credentialPages[integration.id] ?? 1
      const credentialPageCount = Math.max(1, Math.ceil((credentialTotals[integration.id] ?? credentials.length) / 25))
      const expanded = expandedIntegrationId === integration.id
      return <li className="admin-list-item integration-item" key={integration.id}>
        <div className="admin-list-content"><strong>{integration.name}</strong><br /><small>{integration.identifier} · {integration.status}</small><br /><small>Created {formatDate(integration.createdAtUtc)}</small>{integration.deactivatedAtUtc && <><br /><small>Deactivated {formatDate(integration.deactivatedAtUtc)}</small></>}</div>
        <div className="integration-actions">
          <button className="admin-list-action" type="button" onClick={() => setExpandedIntegrationId(expanded ? null : integration.id)}>{expanded ? 'Hide credentials' : 'View credentials'}</button>
          {integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onDeactivateIntegration(integration)}>Deactivate integration</button>}
        </div>
        {expanded && <div className="integration-details"><h4>Credentials</h4><form className="auth-form credential-form" onSubmit={event => onCreateCredential(integration, event)}><label>Credential name<input name="credentialName" required minLength={1} maxLength={120} /></label><label>Expires in days<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label><label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span>integration.self.read</span></label><button type="submit" disabled={integration.status !== 'ACTIVE'}>Create credential</button></form>{credentials.length === 0 ? <p className="admin-empty">No credentials found.</p> : <ul className="admin-list">{credentials.map(credential => <li className="admin-list-item" key={credential.id}><span className="admin-list-content"><strong>{credential.name}</strong><br /><small>{credential.keyId} · {credential.status} · expires {formatDate(credential.expiresAtUtc)}</small><br /><small>{credential.permissions.join(', ')}</small></span>{credential.status === 'ACTIVE' && integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onRevokeCredential(integration, credential)}>Revoke credential</button>}</li>)}</ul>}{credentialPageCount > 1 && <Pagination page={credentialPage} pageCount={credentialPageCount} onPageChange={page => onLoadCredentials(integration, page)} />}</div>}
      </li>
    })}</ul>}
    {integrationPageCount > 1 && <Pagination page={integrationPage} pageCount={integrationPageCount} onPageChange={onLoadIntegrations} />}

    <h3>Users</h3><ul className="admin-list">{users.map(member => <li className="admin-list-item" key={member.id}><span className="admin-list-content">{member.email} - {member.role}</span><button className="admin-list-action" type="button" onClick={() => onToggleUser(member)}>{member.isActive ? 'Deactivate' : 'Reactivate'}</button></li>)}</ul></div>
}

function Pagination({ page, pageCount, onPageChange }: { page: number; pageCount: number; onPageChange: (page: number) => void }) {
  return <nav className="pagination" aria-label="Pagination"><button type="button" disabled={page <= 1} onClick={() => onPageChange(page - 1)}>Previous</button><span>Page {page} of {pageCount}</span><button type="button" disabled={page >= pageCount} onClick={() => onPageChange(page + 1)}>Next</button></nav>
}

function IntegrationSecretModal({ result, onClose }: { result: IntegrationSecretResponse; onClose: () => void }) {
  const [copied, setCopied] = useState(false)
  if (!result.secret) return null
  const copySecret = async () => {
    try {
      await navigator.clipboard.writeText(result.secret as string)
      setCopied(true)
    } catch { setCopied(false) }
  }
  return <div className="secret-overlay" role="dialog" aria-modal="true" aria-labelledby="secret-title"><div className="secret-dialog"><h2 id="secret-title">Credential secret — copy it now</h2><p>This secret is shown only once. It cannot be recovered after closing this window.</p><output className="secret-value" aria-label="Generated API key">{result.secret}</output><div className="secret-actions"><button type="button" onClick={() => void copySecret()}>Copy secret</button><button type="button" onClick={onClose}>Close</button></div>{copied && <p role="status">Secret copied to the clipboard.</p>}</div></div>
}

function formatDate(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.valueOf()) ? value : date.toLocaleString()
}

function isStalePending(invitation: Invitation, now: number) {
  return invitation.lastInvitationEmailDeliveryStatus === 'PENDING' && invitation.lastInvitationEmailAttemptAtUtc != null && now - Date.parse(invitation.lastInvitationEmailAttemptAtUtc) >= 60_000
}

function canResend(invitation: Invitation, now: number) {
  return invitation.status === 'PENDING' && (invitation.lastInvitationEmailDeliveryStatus === 'FAILED' || isStalePending(invitation, now))
}

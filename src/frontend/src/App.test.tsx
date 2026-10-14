import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

describe('App', () => {
  afterEach(() => {
    cleanup()
    window.history.replaceState({}, '', '/')
    vi.restoreAllMocks()
  })

  it('shows the first-user bootstrap form when the instance is uninitialized', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: true }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Initialize Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Create administrator' })).toBeInTheDocument()
  })

  it('reports an unavailable API response', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Unhealthy' }), { status: 503 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('The API is not ready yet.'))
    expect(screen.getByText('HTTP 503')).toBeInTheDocument()
  })

  it('renders the login fields in a vertical form', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    const form = screen.getByRole('heading', { name: 'Sign in to Dictatia' }).closest('section')?.querySelector('form')
    expect(form).toHaveClass('auth-form')
    expect(screen.getByLabelText('Email')).toBeInTheDocument()
    expect(screen.getByLabelText('Password')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Complete registration by invitation' })).toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Account actions' })).toHaveClass('auth-links')
  })

  it('opens the invitation OTP request form from the login screen', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    expect(screen.getByRole('heading', { name: 'Request invitation code' })).toBeInTheDocument()
    expect(screen.getByLabelText('Email')).toBeInTheDocument()
  })

  it('opens the invitation form from an invitation email link with the email pre-filled', async () => {
    window.history.replaceState({}, '', '/?flow=invitation-registration#email=member%40example.com')
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Request invitation code' })).toBeInTheDocument())
    expect(screen.getByLabelText('Email')).toHaveValue('member@example.com')
  })

  it('shows an email spinner while requesting an invitation code', async () => {
    let resolveOtpRequest!: (response: Response) => void
    const otpRequest = new Promise<Response>(resolve => { resolveOtpRequest = resolve })
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-otp' }), { status: 200 }))
      .mockReturnValueOnce(otpRequest)

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send verification code' }).closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending invitation verification email...' })).toBeInTheDocument()
    resolveOtpRequest(new Response(JSON.stringify({ message: 'If the address has a valid invitation, a verification code has been sent.' }), { status: 202 }))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Complete your registration' })).toBeInTheDocument())
    expect(screen.getByLabelText('Retype password')).toBeInTheDocument()
  })

  it('rejects mismatched invitation passwords before submitting registration', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-otp' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ message: 'If the address has a valid invitation, a verification code has been sent.' }), { status: 202 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Complete registration by invitation' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send verification code' }).closest('form')!)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Complete your registration' })).toBeInTheDocument())

    fireEvent.change(screen.getByLabelText('Verification code'), { target: { value: '123456' } })
    fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Member User' } })
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('Retype password'), { target: { value: 'DifferentPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Create member account' }).closest('form')!)

    expect(await screen.findByRole('alert')).toHaveTextContent('New passwords do not match.')
    expect(vi.mocked(fetch).mock.calls.some(([input]) => input === '/api/v1/auth/invitations/accept')).toBe(false)
  })

  it('completes password recovery from the login screen and returns to login', async () => {
    let resolveRecoveryRequest!: (response: Response) => void
    const recoveryRequest = new Promise<Response>(resolve => { resolveRecoveryRequest = resolve })
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-request' }), { status: 200 }))
      .mockReturnValueOnce(recoveryRequest)
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-confirm' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Forgot password' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send recovery code' }).closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending password recovery email...' })).toBeInTheDocument()
    resolveRecoveryRequest(new Response(JSON.stringify({ message: 'If the address is eligible, recovery instructions have been sent.' }), { status: 202 }))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Reset your password' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Recovery code'), { target: { value: '123456' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Reset password' }).closest('form')!)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('status')).toHaveTextContent('Your password was changed')
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password-recovery/request')).toBe(true)
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password-recovery/confirm')).toBe(true)
  })

  it('opens the authenticated password change form and returns to login after success', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-change' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Member' })).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Change password' }).parentElement).toHaveClass('session-actions')
    await screen.getByRole('button', { name: 'Change password' }).click()
    fireEvent.change(screen.getByLabelText('Current password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.change(screen.getByLabelText('Retype new password'), { target: { value: 'NewPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Change password' }).closest('form')!)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    expect(screen.getByRole('status')).toHaveTextContent('Your password was changed')
  })

  it('rejects mismatched new passwords before submitting the change request', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Member' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Change password' }).click()
    fireEvent.change(screen.getByLabelText('Current password'), { target: { value: 'Password123!' } })
    fireEvent.change(screen.getByLabelText('New password'), { target: { value: 'NewPassword123!' } })
    fireEvent.change(screen.getByLabelText('Retype new password'), { target: { value: 'DifferentPassword123!' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Change password' }).closest('form')!)

    expect(await screen.findByRole('alert')).toHaveTextContent('New passwords do not match.')
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/password/change')).toBe(false)
  })

  it('submits login when Enter is pressed in the password field', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    const password = screen.getByLabelText('Password')
    fireEvent.change(password, { target: { value: 'Password123!' } })
    fireEvent.keyDown(password, { key: 'Enter', code: 'Enter' })

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Member' })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input]) => input === '/api/v1/auth/login')).toBe(true)
  })

  it('lists and opens customer detail for an authenticated member', async () => {
    const customerId = '00000000-0000-0000-0000-000000000010'
    const customer = {
      id: customerId, legalName: 'Acme Services', tradeName: null, taxIdentifier: null, taxCountryCode: 'ES',
      email: null, phone: null, website: null, notes: null, isActive: true, addresses: [],
    }
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 })
      if (path === '/api/v1/auth/bootstrap/status') return new Response(JSON.stringify({ available: false }), { status: 200 })
      if (path === '/api/v1/auth/me') return new Response(JSON.stringify({ id: 'member', email: 'member@example.com', displayName: 'Member', role: 'MEMBER' }), { status: 200 })
      if (path.startsWith('/api/v1/customers?')) return new Response(JSON.stringify({ items: [{ ...customer, updatedAtUtc: '2026-01-01T00:00:00Z' }], page: 1, pageSize: 25, total: 1 }), { status: 200 })
      if (path === '/api/v1/reference/countries') return new Response(JSON.stringify([{ code: 'ES', name: 'Spain' }]), { status: 200 })
      if (path === `/api/v1/customers/${customerId}`) return new Response(JSON.stringify(customer), { status: 200, headers: { ETag: '"customer-etag"' } })
      throw new Error(`Unexpected request: ${path}`)
    })

    render(<App />)
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Member' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Customers' }).click()
    await waitFor(() => expect(screen.getByRole('button', { name: /Acme Services/ })).toBeInTheDocument())
    expect(fetchMock.mock.calls.some(([input]) => String(input).startsWith('/api/v1/customers?'))).toBe(true)
    await screen.getByRole('button', { name: /Acme Services/ }).click()
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Customer detail' })).toBeInTheDocument())
    expect(screen.getByDisplayValue('Acme Services')).toBeInTheDocument()
  })

  it('allows an administrator to revoke a pending invitation', async () => {
    const invitationId = '00000000-0000-0000-0000-000000000001'
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument());
    (await screen.findByRole('button', { name: 'Revoke' })).click()

    await waitFor(() => expect(screen.queryByRole('button', { name: 'Revoke' })).not.toBeInTheDocument())
    const revokeCall = fetchMock.mock.calls.find(([input]) => input === `/api/v1/admin/invitations/${invitationId}/revoke`)
    expect(revokeCall).toBeDefined()
  })

  it('shows the failed invitation notification and allows an administrator to resend it', async () => {
    const invitationId = '00000000-0000-0000-0000-000000000003'
    let resolveResend!: (response: Response) => void
    const resend = new Promise<Response>(resolve => { resolveResend = resolve })
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z', lastInvitationEmailAttemptAtUtc: '2026-01-01T00:00:00Z', lastInvitationEmailDeliveryStatus: 'FAILED' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockReturnValueOnce(resend)
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument())
    const resendButton = await screen.findByRole('button', { name: 'Resend invitation email' })
    expect(resendButton).toBeInTheDocument()
    await resendButton.click()

    expect(await screen.findByRole('status', { name: 'Resending invitation email...' })).toBeInTheDocument()
    resolveResend(new Response(JSON.stringify({ invitationId, status: 'SENT', lastAttemptAtUtc: '2026-01-01T00:01:00Z' }), { status: 200 }))
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('accepted by the configured SMTP server'))
    expect(fetchMock.mock.calls.some(([input]) => input === `/api/v1/admin/invitations/${invitationId}/resend`)).toBe(true)
  })

  it('warns when a pending invitation notification is stale and may be duplicated', async () => {
    const invitationId = '00000000-0000-0000-0000-000000000004'
    const staleAttempt = new Date(Date.now() - 61_000).toISOString()
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z', lastInvitationEmailAttemptAtUtc: staleAttempt, lastInvitationEmailDeliveryStatus: 'PENDING' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('note')).toHaveTextContent('resending may produce a duplicate email'))
    expect(screen.getByRole('button', { name: 'Resend invitation email' })).toBeInTheDocument()
  })

  it('clears the invitation form after a successful creation without showing an error', async () => {
    const invitationId = '00000000-0000-0000-0000-000000000002'
    let resolveInvitationCreation!: (response: Response) => void
    const invitationCreation = new Promise<Response>(resolve => { resolveInvitationCreation = resolve })
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockReturnValueOnce(invitationCreation)
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument())
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Invitations' })).toBeInTheDocument())
    const emailInput = screen.getByLabelText('Invite email')
    fireEvent.change(emailInput, { target: { value: 'member@example.com' } })
    fireEvent.submit(emailInput.closest('form')!)

    expect(await screen.findByRole('status', { name: 'Sending invitation email...' })).toBeInTheDocument()
    resolveInvitationCreation(new Response(JSON.stringify({ id: invitationId }), { status: 201 }))
    await waitFor(() => expect(screen.getByText('The invitation was created. An email delivery attempt was made; the recipient can open the email link and request an OTP.')).toBeInTheDocument())
    expect(emailInput).toHaveValue('')
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('keeps administrator user actions in a wrapping row', async () => {
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: 'member', email: 'long-member@example.com', displayName: 'Member', role: 'MEMBER', isActive: true }] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument())
    const action = await screen.findByRole('button', { name: 'Deactivate' })
    expect(action).toHaveClass('admin-list-action')
    expect(action.closest('li')).toHaveClass('admin-list-item')
  })
})

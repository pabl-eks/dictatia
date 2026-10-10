import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

describe('App', () => {
  afterEach(() => {
    cleanup()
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

  it('completes password recovery from the login screen and returns to login', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 401 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-request' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ message: 'If the address is eligible, recovery instructions have been sent.' }), { status: 202 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-confirm' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Sign in to Dictatia' })).toBeInTheDocument())
    await screen.getByRole('button', { name: 'Forgot password' }).click()
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'member@example.com' } })
    fireEvent.submit(screen.getByRole('button', { name: 'Send recovery code' }).closest('form')!)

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

  it('clears the invitation form after a successful creation without showing an error', async () => {
    const invitationId = '00000000-0000-0000-0000-000000000002'
    vi.spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ available: false }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: 'admin', email: 'admin@example.com', displayName: 'Admin', role: 'ADMIN' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ token: 'csrf-token' }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ id: invitationId }), { status: 201 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [{ id: invitationId, email: 'member@example.com', status: 'PENDING', createdAtUtc: '2026-01-01T00:00:00Z', expiresAtUtc: '2026-01-31T00:00:00Z' }] }), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ items: [] }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('heading', { name: 'Welcome, Admin' })).toBeInTheDocument())
    const emailInput = screen.getByLabelText('Invite email')
    fireEvent.change(emailInput, { target: { value: 'member@example.com' } })
    fireEvent.submit(emailInput.closest('form')!)

    await waitFor(() => expect(screen.getByText('The invitation was created. The recipient can request an OTP from the normal sign-in page.')).toBeInTheDocument())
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

import { cleanup, render, screen, waitFor } from '@testing-library/react'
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
  })
})

import { cleanup, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

describe('App', () => {
  afterEach(() => {
    cleanup()
    vi.restoreAllMocks()
  })

  it('reports a ready API response', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify({ status: 'Healthy' }), { status: 200 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('API and PostgreSQL are ready.'))
    expect(screen.getByText('HTTP 200')).toBeInTheDocument()
  })

  it('reports an unavailable API response', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(JSON.stringify({ status: 'Unhealthy' }), { status: 503 }))

    render(<App />)

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('The API is not ready yet.'))
    expect(screen.getByText('HTTP 503')).toBeInTheDocument()
  })
})

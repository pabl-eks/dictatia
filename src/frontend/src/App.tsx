import { useCallback, useEffect, useState } from 'react'

type ReadinessState = 'checking' | 'ready' | 'unavailable'

export default function App() {
  const [state, setState] = useState<ReadinessState>('checking')
  const [statusCode, setStatusCode] = useState<number | null>(null)

  const checkReadiness = useCallback(async () => {
    setState('checking')
    try {
      const response = await fetch('/health/ready', { headers: { Accept: 'application/json' } })
      setStatusCode(response.status)
      setState(response.ok ? 'ready' : 'unavailable')
    } catch {
      setStatusCode(null)
      setState('unavailable')
    }
  }, [])

  useEffect(() => {
    void checkReadiness()
  }, [checkReadiness])

  const message = state === 'ready'
    ? 'API and PostgreSQL are ready.'
    : state === 'unavailable'
      ? 'The API is not ready yet.'
      : 'Checking API readiness…'

  return (
    <main className="shell">
      <section className="card" aria-labelledby="title">
        <p className="eyebrow">Shared workspace</p>
        <h1 id="title">Dictatia</h1>
        <p className="lead">A calm starting point for collaborative customer visits.</p>
        <div className={`status status-${state}`} role="status" aria-live="polite">
          <span className="status-dot" aria-hidden="true" />
          <span>{message}</span>
        </div>
        {statusCode !== null && <p className="status-code">HTTP {statusCode}</p>}
        <button type="button" onClick={() => void checkReadiness()} disabled={state === 'checking'}>
          Check again
        </button>
      </section>
    </main>
  )
}

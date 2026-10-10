import { FormEvent, useCallback, useEffect, useState } from 'react'

type Screen = 'checking' | 'unavailable' | 'bootstrap' | 'login' | 'authenticated'
type User = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER' }
type Problem = { code?: string; title?: string }

export default function App() {
  const [screen, setScreen] = useState<Screen>('checking')
  const [statusCode, setStatusCode] = useState<number | null>(null)
  const [user, setUser] = useState<User | null>(null)
  const [error, setError] = useState<string | null>(null)

  const initialize = useCallback(async () => {
    setScreen('checking')
    setError(null)
    try {
      const readiness = await fetch('/health/ready', { headers: { Accept: 'application/json' } })
      setStatusCode(readiness.status)
      if (!readiness.ok) {
        setScreen('unavailable')
        return
      }
      const statusResponse = await fetch('/api/v1/auth/bootstrap/status', { credentials: 'include' })
      if (!statusResponse.ok) {
        setScreen('unavailable')
        return
      }
      const status = await statusResponse.json() as { available: boolean }
      if (status.available) {
        setScreen('bootstrap')
        return
      }
      const meResponse = await fetch('/api/v1/auth/me', { credentials: 'include' })
      if (meResponse.ok) {
        setUser(await meResponse.json() as User)
        setScreen('authenticated')
      } else {
        setScreen('login')
      }
    } catch {
      setStatusCode(null)
      setScreen('unavailable')
    }
  }, [])

  useEffect(() => { void initialize() }, [initialize])

  const postWithCsrf = async (path: string, body?: unknown) => {
    const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!csrfResponse.ok) throw new Error('Unable to obtain a CSRF token.')
    const csrf = await csrfResponse.json() as { token: string }
    return fetch(path, {
      method: 'POST', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  }

  const readProblem = async (response: Response) => {
    try {
      const problem = await response.json() as Problem
      return problem.title ?? problem.code ?? `Request failed (${response.status}).`
    } catch {
      return `Request failed (${response.status}).`
    }
  }

  const submitBootstrap = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/bootstrap', { email: form.get('email'), displayName: form.get('displayName'), password: form.get('password') })
      if (!response.ok) { setError(await readProblem(response)); return }
      setUser(await response.json() as User)
      setScreen('authenticated')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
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

  const logout = async () => {
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/logout')
      if (!response.ok) { setError(await readProblem(response)); return }
      setUser(null)
      setScreen('login')
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'The request failed.') }
  }

  if (screen === 'checking') return <StatusCard message="Checking API readiness…" statusCode={statusCode} />
  if (screen === 'unavailable') return <StatusCard message="The API is not ready yet." statusCode={statusCode} onRetry={() => void initialize()} />
  if (screen === 'bootstrap') return <AuthForm title="Initialize Dictatia" submitLabel="Create administrator" onSubmit={submitBootstrap} fields={['displayName', 'email', 'password']} error={error} />
  if (screen === 'login') return <AuthForm title="Sign in to Dictatia" submitLabel="Sign in" onSubmit={submitLogin} fields={['email', 'password']} error={error} />

  return (
    <main className="shell">
      <section className="card" aria-labelledby="title">
        <p className="eyebrow">Shared workspace</p>
        <h1 id="title">Welcome, {user?.displayName}</h1>
        <p className="lead">You are signed in as {user?.role}.</p>
        <button type="button" onClick={() => void logout()}>Sign out</button>
        {error && <p role="alert">{error}</p>}
      </section>
    </main>
  )
}

function StatusCard({ message, statusCode, onRetry }: { message: string; statusCode: number | null; onRetry?: () => void }) {
  return (
    <main className="shell">
      <section className="card" aria-labelledby="title">
        <p className="eyebrow">Shared workspace</p>
        <h1 id="title">Dictatia</h1>
        <div className="status" role="status" aria-live="polite"><span className="status-dot" aria-hidden="true" />{message}</div>
        {statusCode !== null && <p className="status-code">HTTP {statusCode}</p>}
        {onRetry && <button type="button" onClick={onRetry}>Check again</button>}
      </section>
    </main>
  )
}

function AuthForm({ title, submitLabel, onSubmit, fields, error }: { title: string; submitLabel: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; fields: string[]; error: string | null }) {
  return (
    <main className="shell">
      <section className="card" aria-labelledby="title">
        <p className="eyebrow">Shared workspace</p>
        <h1 id="title">{title}</h1>
        <form className="auth-form" onSubmit={onSubmit}>
          {fields.includes('displayName') && <label>Display name<input name="displayName" required maxLength={120} autoComplete="name" /></label>}
          <label>Email<input name="email" type="email" required maxLength={320} autoComplete="email" /></label>
          <label>Password<input name="password" type="password" required minLength={12} maxLength={128} autoComplete="new-password" /></label>
          <button type="submit">{submitLabel}</button>
        </form>
        {error && <p role="alert">{error}</p>}
      </section>
    </main>
  )
}

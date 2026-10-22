import { describe, expect, it, vi } from 'vitest'
import { ServerQueryError, ServerStateCache, cacheContextKey, queryKey } from './serverStateCache'

describe('server state cache', () => {
  it('deduplicates concurrent requests and serves the cached value while fresh', async () => {
    const cache = new ServerStateCache()
    let resolve: ((value: string) => void) | undefined
    const fetcher = vi.fn(() => new Promise<string>(promiseResolve => { resolve = promiseResolve }))
    const first = cache.ensure('context|entity:customer|id=a', fetcher)
    const second = cache.ensure('context|entity:customer|id=a', fetcher)
    expect(fetcher).toHaveBeenCalledTimes(1)
    resolve?.('Acme')
    await expect(first).resolves.toBe('Acme')
    await expect(second).resolves.toBe('Acme')
    await expect(cache.ensure('context|entity:customer|id=a', fetcher)).resolves.toBe('Acme')
    expect(fetcher).toHaveBeenCalledTimes(1)
  })

  it('starts a new request when the previous request was aborted', async () => {
    const cache = new ServerStateCache()
    const key = 'context|entity:activities|scope=global'
    const firstController = new AbortController()
    const secondController = new AbortController()
    let resolveSecond!: (value: string) => void
    let callCount = 0
    const fetcher = vi.fn((signal: AbortSignal) => {
      callCount += 1
      if (callCount === 1) {
        return new Promise<string>((_, reject) => {
          signal.addEventListener('abort', () => reject(new DOMException('The request was aborted.', 'AbortError')), { once: true })
        })
      }
      return new Promise<string>(resolve => { resolveSecond = resolve })
    })

    const first = cache.ensure(key, fetcher, { signal: firstController.signal })
    firstController.abort()
    const second = cache.ensure(key, fetcher, { signal: secondController.signal })

    expect(fetcher).toHaveBeenCalledTimes(2)
    await expect(first).rejects.toMatchObject({ name: 'AbortError' })
    resolveSecond('fresh activities')
    await expect(second).resolves.toBe('fresh activities')
    expect(cache.getState<string>(key).data).toBe('fresh activities')
  })

  it('keeps stale data available while revalidating and isolates query keys', async () => {
    const cache = new ServerStateCache()
    cache.set('context|entity:customer|id=a', 'Old name', { staleTimeMs: 0 })
    let resolve: ((value: string) => void) | undefined
    const refresh = cache.ensure('context|entity:customer|id=a', () => new Promise<string>(promiseResolve => { resolve = promiseResolve }), { staleTimeMs: 10_000 })
    expect(cache.getState<string>('context|entity:customer|id=a')).toMatchObject({ data: 'Old name', loading: false, refreshing: true })
    expect(cache.getState<string>('context|entity:customer|id=b').data).toBeUndefined()
    resolve?.('New name')
    await expect(refresh).resolves.toBe('New name')
    expect(cache.getState<string>('context|entity:customer|id=a').data).toBe('New name')
  })

  it('clears security-context data and builds stable keys for filters and pages', () => {
    const cache = new ServerStateCache()
    const contextA = cacheContextKey('user-a', 'MEMBER')
    const contextB = cacheContextKey('user-b', 'MEMBER')
    const keyA = queryKey(contextA, 'customers', { page: 1, q: 'acme', sort: 'legalName' })
    const keyAReordered = queryKey(contextA, 'customers', { sort: 'legalName', q: 'acme', page: 1 })
    const keyB = queryKey(contextB, 'customers', { page: 1, q: 'acme', sort: 'legalName' })
    expect(keyA).toBe(keyAReordered)
    expect(keyA).not.toBe(keyB)
    cache.set(keyA, ['sensitive customer'])
    cache.clear()
    expect(cache.getState<string[]>(keyA).data).toBeUndefined()
  })

  it('keeps stale data after refresh errors but drops it after access denial', async () => {
    const cache = new ServerStateCache()
    const key = 'context|entity:customers|page=1'
    cache.set(key, ['Acme'], { staleTimeMs: 0 })

    await expect(cache.ensure(key, async () => { throw new Error('temporary failure') }, { staleTimeMs: 0 })).rejects.toThrow('temporary failure')
    expect(cache.getState<string[]>(key).data).toEqual(['Acme'])

    cache.set(key, ['Acme'], { staleTimeMs: 0 })
    await expect(cache.ensure(key, async () => { throw new ServerQueryError(403, 'Forbidden') }, { staleTimeMs: 0 })).rejects.toMatchObject({ status: 403 })
    expect(cache.getState<string[]>(key).data).toBeUndefined()
  })
})

import { useCallback, useEffect, useSyncExternalStore } from 'react'

/**
 * A deliberately small in-memory server-state cache. It is not a persistence
 * layer and must never be used for drafts, CSRF tokens or mutation results.
 */
export type QueryState<T> = {
  data?: T
  error?: Error
  loading: boolean
  refreshing: boolean
  updatedAt: number
}

type Entry<T> = {
  state: QueryState<T>
  expiresAt: number
  promise?: Promise<T>
  requestSignal?: AbortSignal
  generation: number
  listeners: Set<() => void>
  lastAccessedAt: number
}

export type QueryOptions = {
  staleTimeMs?: number
  maxEntries?: number
  signal?: AbortSignal
}

export class ServerQueryError extends Error {
  readonly status: number

  constructor(status: number, message: string) {
    super(message)
    this.name = 'ServerQueryError'
    this.status = status
  }
}

export function isAccessFailure(reason: unknown): reason is ServerQueryError {
  return reason instanceof ServerQueryError && (reason.status === 401 || reason.status === 403)
}

const DEFAULT_STALE_TIME_MS = 30_000
const DEFAULT_MAX_ENTRIES = 160

function emptyState<T>(): QueryState<T> {
  return { loading: true, refreshing: false, updatedAt: 0 }
}

export class ServerStateCache {
  private readonly entries = new Map<string, Entry<unknown>>()

  getState<T>(key: string): QueryState<T> {
    const entry = this.entries.get(key) as Entry<T> | undefined
    if (!entry) return emptyState<T>()
    entry.lastAccessedAt = Date.now()
    return entry.state
  }

  subscribe(key: string, listener: () => void) {
    const now = Date.now()
    let entry = this.entries.get(key) as Entry<unknown> | undefined
    if (!entry) {
      entry = { state: emptyState<unknown>(), expiresAt: 0, generation: 0, listeners: new Set(), lastAccessedAt: now }
      this.entries.set(key, entry)
    }
    entry.listeners.add(listener)
    return () => entry?.listeners.delete(listener)
  }

  async ensure<T>(key: string, fetcher: (signal: AbortSignal) => Promise<T>, options: QueryOptions = {}): Promise<T | undefined> {
    const now = Date.now()
    const staleTimeMs = options.staleTimeMs ?? DEFAULT_STALE_TIME_MS
    const existing = this.entries.get(key) as Entry<T> | undefined
    if (existing?.promise) {
      // A component may abort its request during unmount (including the
      // development-only StrictMode effect cycle). Never hand that aborted
      // promise to the next consumer of the same query key.
      if (!existing.requestSignal?.aborted) return existing.promise
      existing.promise = undefined
      existing.requestSignal = undefined
    }
    if (existing && existing.state.data !== undefined && existing.expiresAt > now) return existing.state.data

    const entry: Entry<T> = existing ?? {
      state: emptyState<T>(),
      expiresAt: 0,
      generation: 0,
      listeners: new Set(),
      lastAccessedAt: now,
    }
    const generation = entry.generation + 1
    entry.generation = generation
    entry.lastAccessedAt = now
    entry.state = {
      data: entry.state.data,
      error: undefined,
      loading: entry.state.data === undefined,
      refreshing: entry.state.data !== undefined,
      updatedAt: entry.state.updatedAt,
    }
    this.entries.set(key, entry)
    this.evict(options.maxEntries ?? DEFAULT_MAX_ENTRIES, key)
    this.notify(entry)

    const requestSignal = options.signal ?? new AbortController().signal
    entry.requestSignal = requestSignal
    const promise = fetcher(requestSignal)
      .then(data => {
        const current = this.entries.get(key) as Entry<T> | undefined
        if (!current || current.generation !== generation) return data
        current.state = { data, loading: false, refreshing: false, updatedAt: Date.now() }
        current.expiresAt = Date.now() + staleTimeMs
        current.lastAccessedAt = Date.now()
        current.promise = undefined
        current.requestSignal = undefined
        this.notify(current)
        return data
      })
      .catch(reason => {
        const current = this.entries.get(key) as Entry<T> | undefined
        if (!current || current.generation !== generation) throw reason
        const accessFailure = isAccessFailure(reason)
        current.state = {
          data: accessFailure ? undefined : current.state.data,
          error: reason instanceof Error ? reason : new Error('The request failed.'),
          loading: false,
          refreshing: false,
          updatedAt: current.state.updatedAt,
        }
        current.promise = undefined
        current.requestSignal = undefined
        this.notify(current)
        throw reason
      })
    entry.promise = promise
    return promise
  }

  set<T>(key: string, data: T, options: QueryOptions = {}) {
    const now = Date.now()
    const existing = this.entries.get(key) as Entry<T> | undefined
    const entry: Entry<T> = existing ?? { state: emptyState<T>(), expiresAt: 0, generation: 0, listeners: new Set(), lastAccessedAt: now }
    entry.generation += 1
    entry.state = { data, loading: false, refreshing: false, updatedAt: now }
    entry.expiresAt = now + (options.staleTimeMs ?? DEFAULT_STALE_TIME_MS)
    entry.lastAccessedAt = now
    entry.promise = undefined
    entry.requestSignal = undefined
    this.entries.set(key, entry)
    this.evict(options.maxEntries ?? DEFAULT_MAX_ENTRIES, key)
    this.notify(entry)
  }

  invalidate(prefix?: string) {
    for (const [key, entry] of this.entries) {
      if (prefix && !key.startsWith(prefix)) continue
      entry.generation += 1
      entry.promise = undefined
      entry.requestSignal = undefined
      entry.expiresAt = 0
      if (entry.state.data !== undefined) entry.state = { ...entry.state, refreshing: false }
      this.notify(entry)
    }
  }

  /** Stop an obsolete in-flight request without discarding a completed value. */
  cancel(key: string) {
    const entry = this.entries.get(key)
    if (!entry) return
    entry.generation += 1
    entry.promise = undefined
    entry.requestSignal = undefined
  }

  clear() {
    for (const entry of this.entries.values()) {
      entry.generation += 1
      entry.promise = undefined
      entry.requestSignal = undefined
      this.notify(entry)
    }
    this.entries.clear()
  }

  size() {
    return this.entries.size
  }

  private evict(maxEntries: number, keepKey: string) {
    while (this.entries.size > Math.max(1, maxEntries)) {
      const candidate = [...this.entries.entries()]
        .filter(([key]) => key !== keepKey)
        .sort(([, a], [, b]) => a.lastAccessedAt - b.lastAccessedAt)[0]
      if (!candidate) return
      candidate[1].generation += 1
      candidate[1].requestSignal = undefined
      this.entries.delete(candidate[0])
    }
  }

  private notify(entry: Entry<unknown>) {
    for (const listener of entry.listeners) listener()
  }
}

export const serverStateCache = new ServerStateCache()

export function cacheContextKey(userId: string, role: string, workspace = 'singleton') {
  return `workspace:${workspace}|user:${userId}|role:${role}`
}

export function queryKey(context: string, entity: string, parameters: Record<string, string | number | boolean | null | undefined> = {}) {
  const ordered = Object.entries(parameters)
    .filter(([, value]) => value !== undefined)
    .sort(([left], [right]) => left.localeCompare(right))
    .map(([name, value]) => `${encodeURIComponent(name)}=${encodeURIComponent(String(value ?? ''))}`)
    .join('&')
  return `${context}|entity:${entity}${ordered ? `|${ordered}` : ''}`
}

export function useServerQuery<T>(key: string, fetcher: (signal: AbortSignal) => Promise<T>, options: QueryOptions = {}) {
  const subscribe = useCallback((listener: () => void) => serverStateCache.subscribe(key, listener), [key])
  const getSnapshot = useCallback(() => serverStateCache.getState<T>(key), [key])
  const state = useSyncExternalStore(subscribe, getSnapshot, getSnapshot)

  useEffect(() => {
    void serverStateCache.ensure(key, fetcher, options).catch(() => undefined)
  }, [fetcher, key, options.maxEntries, options.staleTimeMs])

  return state
}

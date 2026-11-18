export type OfflineAudioState = 'DEVICE_ONLY' | 'UPLOADING' | 'UNRESOLVED'

export type OfflineAudioRecord = {
  id: string
  ownerId: string
  blob: Blob
  originalFileName: string
  contentType: string
  byteLength: number
  durationSeconds: number
  capturedAtUtc: string
  idempotencyKey: string
  state: OfflineAudioState
  firstAttemptAtUtc: string | null
  uploadRecordedAtUtc: string | null
  uploadingSinceUtc: string | null
}

export type NewOfflineAudioRecord = Omit<OfflineAudioRecord, 'state' | 'firstAttemptAtUtc' | 'uploadRecordedAtUtc' | 'uploadingSinceUtc'>
export type OfflineAudioQueueErrorCode = 'unavailable' | 'quota' | 'limit' | 'failed'

export class OfflineAudioQueueError extends Error {
  constructor(readonly code: OfflineAudioQueueErrorCode, message: string) {
    super(message)
    this.name = 'OfflineAudioQueueError'
  }
}

export const OFFLINE_AUDIO_LIMITS = {
  maxItems: 3,
  maxBytesPerItem: 26_214_400,
  maxDurationSeconds: 600,
  idempotencyWindowMs: 7 * 24 * 60 * 60 * 1000,
  uploadLeaseMs: 90_000,
} as const

const DATABASE_NAME = 'dictatia-device-audio'
const STORE_NAME = 'pending-clips'
const DATABASE_VERSION = 1

function mapStorageError(error: unknown): OfflineAudioQueueError {
  if (error instanceof OfflineAudioQueueError) return error
  if (error instanceof DOMException && error.name === 'QuotaExceededError') {
    return new OfflineAudioQueueError('quota', 'Browser storage is full. Free space in this browser or remove an older device-only recording.')
  }
  if (typeof indexedDB === 'undefined') {
    return new OfflineAudioQueueError('unavailable', 'This browser does not provide local audio storage.')
  }
  return new OfflineAudioQueueError('failed', 'The device-only audio queue could not be accessed.')
}

function openDatabase(): Promise<IDBDatabase> {
  if (typeof indexedDB === 'undefined') return Promise.reject(mapStorageError(undefined))
  return new Promise((resolve, reject) => {
    let request: IDBOpenDBRequest
    try {
      request = indexedDB.open(DATABASE_NAME, DATABASE_VERSION)
    } catch (error) {
      reject(mapStorageError(error))
      return
    }
    request.onupgradeneeded = () => {
      const database = request.result
      const store = database.objectStoreNames.contains(STORE_NAME)
        ? request.transaction!.objectStore(STORE_NAME)
        : database.createObjectStore(STORE_NAME, { keyPath: 'id' })
      if (!store.indexNames.contains('ownerId')) store.createIndex('ownerId', 'ownerId', { unique: false })
    }
    request.onsuccess = () => resolve(request.result)
    request.onerror = () => reject(mapStorageError(request.error))
    request.onblocked = () => reject(new OfflineAudioQueueError('failed', 'The device-only audio queue is blocked by another browser tab.'))
  })
}

type StoreOperation<T> = (store: IDBObjectStore, setResult: (value: T) => void, abortWith: (error: OfflineAudioQueueError) => void) => void

function withStore<T>(mode: IDBTransactionMode, operation: StoreOperation<T>): Promise<T> {
  return openDatabase().then(database => new Promise((resolve, reject) => {
    let result: T
    let abortReason: OfflineAudioQueueError | null = null
    let settled = false
    let transaction: IDBTransaction
    try {
      transaction = database.transaction(STORE_NAME, mode)
    } catch (error) {
      database.close()
      reject(mapStorageError(error))
      return
    }
    const fail = (error: unknown) => {
      if (settled) return
      settled = true
      database.close()
      reject(mapStorageError(error))
    }
    transaction.oncomplete = () => {
      if (settled) return
      settled = true
      database.close()
      resolve(result)
    }
    transaction.onerror = () => fail(transaction.error)
    transaction.onabort = () => fail(abortReason ?? transaction.error)
    try {
      operation(transaction.objectStore(STORE_NAME), value => { result = value }, error => {
        abortReason = error
        transaction.abort()
      })
    } catch (error) {
      abortReason = mapStorageError(error)
      transaction.abort()
    }
  }))
}

function isExpired(record: OfflineAudioRecord, now: number) {
  if (!record.firstAttemptAtUtc) return false
  const firstAttempt = Date.parse(record.firstAttemptAtUtc)
  return !Number.isFinite(firstAttempt) || now - firstAttempt >= OFFLINE_AUDIO_LIMITS.idempotencyWindowMs
}

function validateRecord(record: NewOfflineAudioRecord) {
  if (!record.ownerId || !record.id || !record.idempotencyKey || !record.originalFileName || !record.contentType
    || !(record.blob instanceof Blob) || record.blob.size === 0 || record.byteLength !== record.blob.size
    || record.byteLength > OFFLINE_AUDIO_LIMITS.maxBytesPerItem
    || !Number.isFinite(record.durationSeconds) || record.durationSeconds <= 0 || record.durationSeconds > OFFLINE_AUDIO_LIMITS.maxDurationSeconds
    || !Number.isFinite(Date.parse(record.capturedAtUtc))) {
    throw new OfflineAudioQueueError('limit', 'The recording is empty or exceeds the local audio size or duration limit.')
  }
}

export function getRecordedAtUtcForUpload(record: Pick<OfflineAudioRecord, 'capturedAtUtc' | 'durationSeconds'>, now = Date.now()): string | null {
  const capturedAt = Date.parse(record.capturedAtUtc)
  const age = now - capturedAt
  const maximumAge = record.durationSeconds * 1000 + 15 * 60 * 1000
  return Number.isFinite(capturedAt) && age >= 0 && age <= maximumAge ? record.capturedAtUtc : null
}
export function listOfflineAudio(ownerId: string): Promise<OfflineAudioRecord[]> {
  return withStore('readonly', (store, setResult) => {
    const request = store.index('ownerId').getAll(ownerId)
    request.onsuccess = () => setResult((request.result as OfflineAudioRecord[]).sort((a, b) => a.capturedAtUtc.localeCompare(b.capturedAtUtc)))
  })
}

export function enqueueOfflineAudioBatch(records: NewOfflineAudioRecord[]): Promise<OfflineAudioRecord[]> {
  if (records.length === 0) return Promise.resolve([])
  try {
    records.forEach(validateRecord)
  } catch (error) {
    return Promise.reject(error)
  }
  if (records.some(record => record.ownerId !== records[0].ownerId) || new Set(records.map(record => record.id)).size !== records.length) {
    return Promise.reject(new OfflineAudioQueueError('limit', 'The device-only recordings could not be saved together.'))
  }
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.index('ownerId').getAll(records[0].ownerId)
    request.onsuccess = () => {
      const current = request.result as OfflineAudioRecord[]
      const byId = new Map(current.map(item => [item.id, item]))
      if (records.some(record => byId.has(record.id) && byId.get(record.id)!.idempotencyKey !== record.idempotencyKey)) {
        abortWith(new OfflineAudioQueueError('failed', 'A local recording identifier was already used.'))
        return
      }
      const toAdd: OfflineAudioRecord[] = []
      const result = records.map(record => {
        const existing = byId.get(record.id)
        if (existing) return existing
        const saved: OfflineAudioRecord = { ...record, state: 'DEVICE_ONLY', firstAttemptAtUtc: null, uploadRecordedAtUtc: null, uploadingSinceUtc: null }
        toAdd.push(saved)
        return saved
      })
      const totalBytes = current.reduce((total, item) => total + item.byteLength, 0) + toAdd.reduce((total, item) => total + item.byteLength, 0)
      if (current.length + toAdd.length > OFFLINE_AUDIO_LIMITS.maxItems || totalBytes > OFFLINE_AUDIO_LIMITS.maxItems * OFFLINE_AUDIO_LIMITS.maxBytesPerItem) {
        abortWith(new OfflineAudioQueueError('limit', `Device-only storage is limited to ${OFFLINE_AUDIO_LIMITS.maxItems} recordings of up to 25 MiB each. Delete a queued recording before saving another.`))
        return
      }
      toAdd.forEach(item => store.put(item))
      setResult(result)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

export function enqueueOfflineAudio(record: NewOfflineAudioRecord): Promise<OfflineAudioRecord> {
  return enqueueOfflineAudioBatch([record]).then(records => records[0])
}
export function recoverOfflineAudio(ownerId: string, now = Date.now()): Promise<OfflineAudioRecord[]> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.index('ownerId').getAll(ownerId)
    request.onsuccess = () => {
      const recovered = (request.result as OfflineAudioRecord[]).map(record => {
        const uploadStarted = record.uploadingSinceUtc ? Date.parse(record.uploadingSinceUtc) : Number.NaN
        const interrupted = record.state === 'UPLOADING' && (!Number.isFinite(uploadStarted) || now - uploadStarted >= OFFLINE_AUDIO_LIMITS.uploadLeaseMs)
        const expired = record.state === 'DEVICE_ONLY' && isExpired(record, now)
        if (interrupted || expired) {
          const next: OfflineAudioRecord = { ...record, state: isExpired(record, now) ? 'UNRESOLVED' : 'DEVICE_ONLY', uploadingSinceUtc: null }
          store.put(next)
          return next
        }
        return record
      }).sort((a, b) => a.capturedAtUtc.localeCompare(b.capturedAtUtc))
      setResult(recovered)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

export function claimOfflineAudioUpload(ownerId: string, id: string, now = Date.now()): Promise<OfflineAudioRecord | null> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.get(id)
    request.onsuccess = () => {
      const record = request.result as OfflineAudioRecord | undefined
      if (!record || record.ownerId !== ownerId || record.state === 'UPLOADING' || record.state === 'UNRESOLVED') {
        setResult(null)
        return
      }
      if (isExpired(record, now)) {
        store.put({ ...record, state: 'UNRESOLVED' })
        setResult(null)
        return
      }
      const claimed: OfflineAudioRecord = {
        ...record,
        state: 'UPLOADING',
        firstAttemptAtUtc: record.firstAttemptAtUtc,
        uploadingSinceUtc: new Date(now).toISOString(),
      }
      store.put(claimed)
      setResult(claimed)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

export function markOfflineAudioRequestStarted(ownerId: string, id: string, candidateRecordedAtUtc: string | null, now = Date.now()): Promise<OfflineAudioRecord | null> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.get(id)
    request.onsuccess = () => {
      const record = request.result as OfflineAudioRecord | undefined
      if (!record || record.ownerId !== ownerId || record.state !== 'UPLOADING') {
        setResult(null)
        return
      }
      const started: OfflineAudioRecord = {
        ...record,
        firstAttemptAtUtc: record.firstAttemptAtUtc ?? new Date(now).toISOString(),
        uploadRecordedAtUtc: record.firstAttemptAtUtc ? record.uploadRecordedAtUtc : candidateRecordedAtUtc,
        uploadingSinceUtc: new Date(now).toISOString(),
      }
      store.put(started)
      setResult(started)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}
export function releaseOfflineAudioUpload(ownerId: string, id: string, now = Date.now()): Promise<OfflineAudioRecord | null> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.get(id)
    request.onsuccess = () => {
      const record = request.result as OfflineAudioRecord | undefined
      if (!record || record.ownerId !== ownerId) {
        setResult(null)
        return
      }
      const next: OfflineAudioRecord = { ...record, state: isExpired(record, now) ? 'UNRESOLVED' : 'DEVICE_ONLY', uploadingSinceUtc: null }
      store.put(next)
      setResult(next)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

export function deleteAcknowledgedOfflineAudio(ownerId: string, id: string): Promise<boolean> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.get(id)
    request.onsuccess = () => {
      const record = request.result as OfflineAudioRecord | undefined
      if (!record || record.ownerId !== ownerId || record.state !== 'UPLOADING') {
        setResult(false)
        return
      }
      store.delete(id)
      setResult(true)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

export function deleteOfflineAudio(ownerId: string, id: string): Promise<boolean> {
  return withStore('readwrite', (store, setResult, abortWith) => {
    const request = store.get(id)
    request.onsuccess = () => {
      const record = request.result as OfflineAudioRecord | undefined
      if (!record || record.ownerId !== ownerId || record.state === 'UPLOADING') {
        setResult(false)
        return
      }
      store.delete(id)
      setResult(true)
    }
    request.onerror = () => abortWith(mapStorageError(request.error))
  })
}

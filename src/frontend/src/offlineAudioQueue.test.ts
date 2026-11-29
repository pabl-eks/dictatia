import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  claimOfflineAudioUpload,
  deleteAcknowledgedOfflineAudio,
  deleteOfflineAudio,
  enqueueOfflineAudio,
  enqueueOfflineAudioBatch,
  getRecordedAtUtcForUpload,
  listOfflineAudio,
  markOfflineAudioRequestStarted,
  OFFLINE_AUDIO_LIMITS,
  recoverOfflineAudio,
  releaseOfflineAudioUpload,
  OfflineAudioQueueError,
} from './offlineAudioQueue'
import { MemoryIndexedDbFactory } from './offlineAudioQueue.testSupport'

const ownerA = 'owner-a'
const ownerB = 'owner-b'
const capturedAt = '2026-11-15T10:00:00.000Z'
let factory: MemoryIndexedDbFactory

function createRecord(overrides: Partial<Parameters<typeof enqueueOfflineAudio>[0]> = {}) {
  const blob = new Blob(['fictional audio'], { type: 'audio/webm' })
  return {
    id: crypto.randomUUID(),
    ownerId: ownerA,
    blob,
    originalFileName: 'recording.webm',
    contentType: blob.type,
    byteLength: blob.size,
    durationSeconds: 3,
    capturedAtUtc: capturedAt,
    idempotencyKey: crypto.randomUUID() + crypto.randomUUID(),
    ...overrides,
  }
}

beforeEach(() => {
  factory = new MemoryIndexedDbFactory()
  vi.stubGlobal('indexedDB', factory)
})

afterEach(() => vi.unstubAllGlobals())

describe('offline audio queue', () => {
  it('retains recent capture timestamps but omits timestamps beyond the server acceptance window', () => {
    const capturedAt = Date.parse('2026-11-15T10:00:00.000Z')
    const recording = { capturedAtUtc: new Date(capturedAt).toISOString(), durationSeconds: 600 }
    const maximumAge = recording.durationSeconds * 1000 + 15 * 60 * 1000
    expect(getRecordedAtUtcForUpload(recording, capturedAt + maximumAge)).toBe(recording.capturedAtUtc)
    expect(getRecordedAtUtcForUpload(recording, capturedAt + maximumAge + 1)).toBeNull()
    expect(getRecordedAtUtcForUpload(recording, capturedAt - 1)).toBeNull()
  })
  it('persists blobs across reload-style reads and returns only the requested owner’s items', async () => {
    const first = createRecord()
    const other = createRecord({ ownerId: ownerB })
    await enqueueOfflineAudio(first)
    await enqueueOfflineAudio(other)

    const reopenedOwnerQueue = await listOfflineAudio(ownerA)
    expect(reopenedOwnerQueue).toHaveLength(1)
    expect(reopenedOwnerQueue[0]).toMatchObject({ ownerId: ownerA, id: first.id, state: 'DEVICE_ONLY', byteLength: first.blob.size })
    expect(reopenedOwnerQueue[0].blob.size).toBe(first.blob.size)
    expect(await listOfflineAudio(ownerB)).toHaveLength(1)
    expect(await listOfflineAudio('unknown-owner')).toEqual([])
  })

  it('claims one upload at a time and keeps the same idempotency key for a retry', async () => {
    const record = createRecord()
    await enqueueOfflineAudio(record)

    const claimed = await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt))
    expect(claimed).toMatchObject({ state: 'UPLOADING', idempotencyKey: record.idempotencyKey, firstAttemptAtUtc: null })
    const firstRequest = await markOfflineAudioRequestStarted(ownerA, record.id, record.capturedAtUtc, Date.parse(capturedAt))
    expect(firstRequest).toMatchObject({ state: 'UPLOADING', idempotencyKey: record.idempotencyKey, firstAttemptAtUtc: capturedAt })
    expect(await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt) + 1000)).toBeNull()

    const released = await releaseOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt) + 1000)
    expect(released).toMatchObject({ state: 'DEVICE_ONLY', idempotencyKey: record.idempotencyKey, firstAttemptAtUtc: capturedAt })
    const retry = await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt) + 2000)
    expect(retry).toMatchObject({ state: 'UPLOADING', idempotencyKey: record.idempotencyKey, firstAttemptAtUtc: capturedAt })
  })

  it('starts the seven-day window only after the API request is prepared', async () => {
    const record = createRecord()
    const preparedAt = Date.parse(capturedAt) + 24 * 60 * 60 * 1000
    await enqueueOfflineAudio(record)
    await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt))
    const releasedBeforeRequest = await releaseOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt) + 1000)
    expect(releasedBeforeRequest).toMatchObject({ state: 'DEVICE_ONLY', firstAttemptAtUtc: null })

    await claimOfflineAudioUpload(ownerA, record.id, preparedAt)
    const started = await markOfflineAudioRequestStarted(ownerA, record.id, null, preparedAt)
    expect(started).toMatchObject({ state: 'UPLOADING', firstAttemptAtUtc: new Date(preparedAt).toISOString(), idempotencyKey: record.idempotencyKey })
  })
  it('reuses the original timestamp on retries when the capture window has since expired', async () => {
    const record = createRecord({ durationSeconds: 600 })
    const captured = Date.parse(record.capturedAtUtc)
    const firstRequestAt = captured + 5 * 60 * 1000
    const retryAt = captured + 30 * 60 * 1000
    await enqueueOfflineAudio(record)
    await claimOfflineAudioUpload(ownerA, record.id, firstRequestAt)
    const first = await markOfflineAudioRequestStarted(ownerA, record.id, getRecordedAtUtcForUpload(record, firstRequestAt), firstRequestAt)
    expect(first?.uploadRecordedAtUtc).toBe(record.capturedAtUtc)

    await releaseOfflineAudioUpload(ownerA, record.id, firstRequestAt + 1)
    await claimOfflineAudioUpload(ownerA, record.id, retryAt)
    const currentCandidate = getRecordedAtUtcForUpload(record, retryAt)
    expect(currentCandidate).toBeNull()
    const retry = await markOfflineAudioRequestStarted(ownerA, record.id, currentCandidate, retryAt)
    expect(retry).toMatchObject({ uploadRecordedAtUtc: record.capturedAtUtc, idempotencyKey: record.idempotencyKey })
  })
  it('keeps an active cross-tab upload claimed until its bounded lease expires', async () => {
    const record = createRecord()
    const started = Date.parse(capturedAt)
    await enqueueOfflineAudio(record)
    await claimOfflineAudioUpload(ownerA, record.id, started)
    await markOfflineAudioRequestStarted(ownerA, record.id, record.capturedAtUtc, started)

    const active = await recoverOfflineAudio(ownerA, started + Math.floor(OFFLINE_AUDIO_LIMITS.uploadLeaseMs / 2))
    expect(active[0]).toMatchObject({ state: 'UPLOADING', idempotencyKey: record.idempotencyKey })
    expect(await claimOfflineAudioUpload(ownerA, record.id, started + 1000)).toBeNull()

    const afterLease = await recoverOfflineAudio(ownerA, started + OFFLINE_AUDIO_LIMITS.uploadLeaseMs)
    expect(afterLease[0]).toMatchObject({ state: 'DEVICE_ONLY', idempotencyKey: record.idempotencyKey })
  })
  it('turns interrupted and expired attempts into an unresolved state without allowing resend', async () => {
    const record = createRecord()
    await enqueueOfflineAudio(record)
    await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt))
    await markOfflineAudioRequestStarted(ownerA, record.id, record.capturedAtUtc, Date.parse(capturedAt))

    const afterExpiry = Date.parse(capturedAt) + OFFLINE_AUDIO_LIMITS.idempotencyWindowMs
    const recovered = await recoverOfflineAudio(ownerA, afterExpiry)
    expect(recovered[0]).toMatchObject({ state: 'UNRESOLVED', idempotencyKey: record.idempotencyKey })
    expect(await claimOfflineAudioUpload(ownerA, record.id, afterExpiry)).toBeNull()
    expect((await listOfflineAudio(ownerA))[0].blob.size).toBe(record.blob.size)
  })

  it('enforces the bounded queue atomically and rejects oversize or overlong clips', async () => {
    const records = Array.from({ length: OFFLINE_AUDIO_LIMITS.maxItems + 1 }, () => createRecord())
    await expect(enqueueOfflineAudioBatch(records)).rejects.toMatchObject({ code: 'limit' })
    expect(await listOfflineAudio(ownerA)).toEqual([])
    await expect(enqueueOfflineAudio(createRecord({ byteLength: OFFLINE_AUDIO_LIMITS.maxBytesPerItem + 1 }))).rejects.toMatchObject({ code: 'invalidRecording' })
    await expect(enqueueOfflineAudio(createRecord({ durationSeconds: OFFLINE_AUDIO_LIMITS.maxDurationSeconds + 1 }))).rejects.toMatchObject({ code: 'invalidRecording' })
  })

  it('surfaces browser quota errors without losing a retryable local item', async () => {
    factory.failNextWrite = true
    const record = createRecord()
    await expect(enqueueOfflineAudio(record)).rejects.toMatchObject({ code: 'quota' } satisfies Partial<OfflineAudioQueueError>)
    expect(await listOfflineAudio(ownerA)).toEqual([])
  })

  it('prevents another owner from deleting audio and permits removal after acknowledgement', async () => {
    const record = createRecord()
    await enqueueOfflineAudio(record)
    expect(await deleteOfflineAudio(ownerB, record.id)).toBe(false)
    expect(await listOfflineAudio(ownerA)).toHaveLength(1)

    await claimOfflineAudioUpload(ownerA, record.id, Date.parse(capturedAt))
    expect(await deleteOfflineAudio(ownerA, record.id)).toBe(false)
    expect(await deleteAcknowledgedOfflineAudio(ownerA, record.id)).toBe(true)
    expect(await listOfflineAudio(ownerA)).toEqual([])
  })
})

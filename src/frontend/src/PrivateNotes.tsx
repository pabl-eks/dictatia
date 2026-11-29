import { FormEvent, useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { SearchableSelect, type SearchableSelectOption } from './SearchableSelect'
import { cacheContextKey, queryKey, serverStateCache, ServerQueryError } from './serverStateCache'
import { PrivateNoteAiWorkflow } from './PrivateNoteAiWorkflow'
import { claimOfflineAudioUpload, deleteOfflineAudio, deleteAcknowledgedOfflineAudio, enqueueOfflineAudioBatch, getRecordedAtUtcForUpload, markOfflineAudioRequestStarted, OFFLINE_AUDIO_LIMITS, OfflineAudioQueueError, recoverOfflineAudio, releaseOfflineAudioUpload, type OfflineAudioRecord } from './offlineAudioQueue'
import { localizedFailureMessage, PageCount, Phrase, useLocalization } from './localization'

type AudioClip = {
  id: string
  originalFileName: string
  contentType: string
  byteLength: number
  durationSeconds: number
  recordedAtUtc: string | null
  importedFileModifiedAtUtc?: string | null
  createdAtUtc: string
}
type LegacyAudio = { contentType: string; byteLength: number; durationSeconds: number; recordedAtUtc?: string | null }
type PrivateNote = {
  id: string
  customerId: string | null
  text: string | null
  audio: LegacyAudio | null
  audioClips?: AudioClip[]
  createdAtUtc: string
  updatedAtUtc: string
}
type CustomerOption = { id: string; legalName: string }
type PageResponse = { items: PrivateNote[]; page: number; pageSize: number; total: number }
type CustomerPageResponse = { items: CustomerOption[]; page: number; pageSize: number; total: number }
type PendingAudioClip = { id: string; file: File; objectUrl: string; durationSeconds: number | null; recordedAtUtc: string | null; captured: boolean; offlineId: string | null; idempotencyKey: string | null }
type DownloadTarget = { note: PrivateNote; clip: AudioClip; index: number }

const PAGE_SIZE = 25
const SEARCH_DEBOUNCE_MS = 300
const MAX_AUDIO_BYTES = 26_214_400
const MAX_AUDIO_CLIPS = 12
const MAX_AUDIO_DURATION_SECONDS = 600
const MAX_AUDIO_AGGREGATE_BYTES = 209_715_200
const MAX_AUDIO_AGGREGATE_DURATION_SECONDS = 3_600
const AUDIO_EXTENSIONS = /\.(mp3|wav|m4a|webm|weba)$/i
const RECORDING_BAR_COUNT = 12

type AudioContextConstructor = new () => AudioContext

function getAudioContextConstructor(): AudioContextConstructor | undefined {
  const browserWindow = window as Window & { webkitAudioContext?: AudioContextConstructor }
  return window.AudioContext ?? browserWindow.webkitAudioContext
}

function formatRecordingTime(seconds: number) {
  const minutes = Math.floor(seconds / 60).toString().padStart(2, '0')
  const remainder = Math.floor(seconds % 60).toString().padStart(2, '0')
  return `${minutes}:${remainder}`
}

function createIdentifier() {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  return `${Date.now()}-${Math.random().toString(36).slice(2)}`
}

function audioDownloadName(noteId: string, contentType: string, format: 'original' | 'mp3' = 'original') {
  const extension = format === 'mp3' ? 'mp3' : contentType === 'audio/mpeg' ? 'mp3'
    : contentType === 'audio/wav' ? 'wav'
      : contentType === 'audio/mp4' ? 'm4a'
        : contentType === 'audio/webm' ? 'webm' : 'audio'
  return `private-note-${noteId}.${extension}`
}

function clipItems(note: PrivateNote): AudioClip[] {
  if (Array.isArray(note.audioClips)) return note.audioClips
  if (!note.audio) return []
  return [{ id: `legacy-${note.id}`, originalFileName: `private-note-${note.id}`, contentType: note.audio.contentType, byteLength: note.audio.byteLength, durationSeconds: note.audio.durationSeconds, recordedAtUtc: note.audio.recordedAtUtc ?? null, createdAtUtc: note.updatedAtUtc }]
}

function isModernNote(note: PrivateNote | null) {
  return Boolean(note && Array.isArray(note.audioClips))
}

function clipAudioUrl(note: PrivateNote, clip: AudioClip) {
  return clip.id.startsWith('legacy-') ? `/api/v1/private-notes/${note.id}/audio` : `/api/v1/private-notes/${note.id}/audio-clips/${clip.id}/audio`
}

function draftSignature(text: string, customerId: string, removedIds: string[], pending: PendingAudioClip[]) {
  return JSON.stringify({ text, customerId, removedIds: [...removedIds].sort(), pending: pending.map(item => ({ name: item.file.name, type: item.file.type, size: item.file.size, lastModified: item.file.lastModified, recordedAtUtc: item.recordedAtUtc })) })
}

async function fileFingerprint(file: File, recordedAtUtc: string | null) {
  const metadata = `${file.name}\u0000${file.type}\u0000${file.size}\u0000${file.lastModified}\u0000${recordedAtUtc ?? ''}`
  if (!globalThis.crypto?.subtle) return metadata
  try {
    const digest = await globalThis.crypto.subtle.digest('SHA-256', await file.arrayBuffer())
    return `${metadata}\u0000${Array.from(new Uint8Array(digest)).map(value => value.toString(16).padStart(2, '0')).join('')}`
  } catch { return metadata }
}

export function PrivateNotesPage({ currentUserId, readProblem, onEditingChange, onOperationPendingChange, onCreationLockChange }: {
  currentUserId: string
  readProblem: (response: Response) => Promise<string>
  onEditingChange: (editing: boolean) => void
  onOperationPendingChange: (pending: boolean) => void
  onCreationLockChange: (locked: boolean) => void
}) {
  const { t, phrase, formatDate, formatNumber } = useLocalization()
  const localizedError = (reason: unknown) => localizedFailureMessage(reason, t)
  const recordingError = (reason: unknown) => reason instanceof OfflineAudioQueueError ? reason : localizedError(reason)
  const recordingErrorText = (error: string | OfflineAudioQueueError) => typeof error === 'string'
    ? error
    : t(`notes.deviceAudioError.${error.code}`, error.code === 'limit'
      ? { count: formatNumber(OFFLINE_AUDIO_LIMITS.maxItems), size: formatNumber(OFFLINE_AUDIO_LIMITS.maxBytesPerItem / 1024 ** 2) }
      : undefined)
  const context = cacheContextKey(currentUserId, 'private-notes')
  const initialList = serverStateCache.getState<PageResponse>(queryKey(context, 'private-notes:list', { page: 1, pageSize: PAGE_SIZE, q: '' }))
  const [items, setItems] = useState<PrivateNote[]>(initialList.data?.items ?? [])
  const [total, setTotal] = useState(initialList.data?.total ?? 0)
  const [page, setPage] = useState(initialList.data?.page ?? 1)
  const [query, setQuery] = useState('')
  const [appliedQuery, setAppliedQuery] = useState('')
  const [loading, setLoading] = useState(initialList.data === undefined)
  const [error, setError] = useState<string | null>(null)
  const [customerOptions, setCustomerOptions] = useState<CustomerOption[]>([])
  const [customerLabels, setCustomerLabels] = useState<Record<string, string>>({})
  const [customerSearch, setCustomerSearch] = useState('')
  const [customerSearchPage, setCustomerSearchPage] = useState(1)
  const [customerSearchTotal, setCustomerSearchTotal] = useState(0)
  const [customerSearchLoading, setCustomerSearchLoading] = useState(false)
  const [customerSearchError, setCustomerSearchError] = useState<string | null>(null)
  const [formOpen, setFormOpen] = useState(false)
  const [formMode, setFormMode] = useState<'create' | 'edit'>('create')
  const [selected, setSelected] = useState<PrivateNote | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [formText, setFormText] = useState('')
  const [formCustomerId, setFormCustomerId] = useState('')
  const [formError, setFormError] = useState<string | OfflineAudioQueueError | null>(null)
  const [concurrencyConflict, setConcurrencyConflict] = useState(false)
  const [concurrencyPopupOpen, setConcurrencyPopupOpen] = useState(false)
  const [formDirty, setFormDirty] = useState(false)
  const [pendingClips, setPendingClips] = useState<PendingAudioClip[]>([])
  const [pendingClipRemovals, setPendingClipRemovals] = useState<Set<string>>(new Set())
  const [deviceAudio, setDeviceAudio] = useState<OfflineAudioRecord[]>([])
  const [deviceAudioVisible, setDeviceAudioVisible] = useState(false)
  const [deviceAudioError, setDeviceAudioError] = useState<string | OfflineAudioQueueError | null>(null)
  const [deviceAudioMessage, setDeviceAudioMessage] = useState<string | null>(null)
  const [deviceAudioBusyId, setDeviceAudioBusyId] = useState<string | null>(null)
  const [deviceAudioDeleteTarget, setDeviceAudioDeleteTarget] = useState<OfflineAudioRecord | null>(null)
  const [online, setOnline] = useState(() => typeof navigator === 'undefined' || navigator.onLine)
  const deviceAudioBusy = useRef(false)
  const currentUserIdRef = useRef(currentUserId)
  const pendingClipsRef = useRef<PendingAudioClip[]>([])
  const audioInputRef = useRef<HTMLInputElement | null>(null)
  const [recording, setRecording] = useState(false)
  const [recordingSeconds, setRecordingSeconds] = useState(0)
  const mediaRecorder = useRef<MediaRecorder | null>(null)
  const mediaStream = useRef<MediaStream | null>(null)
  const recordingTimer = useRef<number | null>(null)
  const recordingStartedAt = useRef<number | null>(null)
  const recordingRequest = useRef(0)
  const autoStartRecordingPending = useRef(false)
  const audioContext = useRef<AudioContext | null>(null)
  const audioAnalyser = useRef<AnalyserNode | null>(null)
  const audioSource = useRef<MediaStreamAudioSourceNode | null>(null)
  const levelAnimationFrame = useRef<number | null>(null)
  const meterBars = useRef<Array<HTMLSpanElement | null>>([])
  const [mutation, setMutation] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<PrivateNote | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [downloadTarget, setDownloadTarget] = useState<DownloadTarget | null>(null)
  const [downloadLoading, setDownloadLoading] = useState(false)
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const [discardOpen, setDiscardOpen] = useState(false)
  const requestId = useRef(0)
  const detailRequestId = useRef(0)
  const formTrigger = useRef<HTMLElement | null>(null)
  const downloadTrigger = useRef<HTMLElement | null>(null)
  const downloadRequest = useRef(0)
  const baseline = useRef('')
  const observedDraft = useRef<string | null>(null)
  const saveAttempt = useRef<{ fingerprint: string; key: string } | null>(null)

  const listKey = useMemo(() => queryKey(context, 'private-notes:list', { page, pageSize: PAGE_SIZE, q: appliedQuery }), [context, page, appliedQuery])
  const formCustomerLabel = formCustomerId ? customerLabels[formCustomerId] ?? customerOptions.find(customer => customer.id === formCustomerId)?.legalName ?? 'Loading customer…' : ''
  const persistedClips = selected ? clipItems(selected) : []
  const activePersistedClips = persistedClips.filter(clip => !pendingClipRemovals.has(clip.id))
  const currentDraftSignature = useMemo(() => draftSignature(formText, formCustomerId, [...pendingClipRemovals], pendingClips), [formText, formCustomerId, pendingClipRemovals, pendingClips])
  const legacySingleMode = Boolean(selected?.audio && !isModernNote(selected))
  const canAddAudio = !mutation && !recording && !legacySingleMode && activePersistedClips.length + pendingClips.length < MAX_AUDIO_CLIPS

  useEffect(() => { pendingClipsRef.current = pendingClips }, [pendingClips])
  currentUserIdRef.current = currentUserId

  useEffect(() => {
    let active = true
    setDeviceAudio([]); setDeviceAudioVisible(false); setDeviceAudioError(null); setDeviceAudioMessage(null)
    void recoverOfflineAudio(currentUserId).then(records => {
      if (!active) return
      setDeviceAudio(records); setDeviceAudioVisible(records.length > 0)
    }).catch(() => undefined)
    return () => { active = false }
  }, [currentUserId])

  useEffect(() => {
    const updateOnline = () => setOnline(navigator.onLine)
    window.addEventListener('online', updateOnline)
    window.addEventListener('offline', updateOnline)
    return () => { window.removeEventListener('online', updateOnline); window.removeEventListener('offline', updateOnline) }
  }, [])

  const clearPendingClips = () => {
    pendingClipsRef.current.forEach(clip => URL.revokeObjectURL(clip.objectUrl))
    pendingClipsRef.current = []
    setPendingClips([])
    if (audioInputRef.current) audioInputRef.current.value = ''
  }

  const stopAudioMeter = () => {
    if (levelAnimationFrame.current !== null) window.cancelAnimationFrame(levelAnimationFrame.current)
    levelAnimationFrame.current = null
    audioSource.current?.disconnect()
    audioAnalyser.current?.disconnect()
    audioSource.current = null
    audioAnalyser.current = null
    const context = audioContext.current
    audioContext.current = null
    if (context && context.state !== 'closed') void context.close().catch(() => undefined)
    meterBars.current.forEach(bar => { if (bar) bar.style.height = '4px' })
  }

  const stopTracks = () => {
    stopAudioMeter()
    const stream = mediaStream.current
    mediaStream.current = null
    stream?.getTracks().forEach(track => { track.onended = null; track.stop() })
    if (recordingTimer.current !== null) window.clearInterval(recordingTimer.current)
    recordingTimer.current = null
    recordingStartedAt.current = null
  }

  const stopRecording = () => {
    const recorder = mediaRecorder.current
    mediaRecorder.current = null
    if (recorder && recorder.state !== 'inactive') recorder.stop()
    stopTracks()
    setRecording(false)
  }

  const startAudioMeter = (stream: MediaStream) => {
    const AudioContextType = getAudioContextConstructor()
    if (!AudioContextType) throw new Error(phrase("AudioContext is not available."))
    const context = new AudioContextType()
    try {
      const source = context.createMediaStreamSource(stream)
      const analyser = context.createAnalyser()
      analyser.fftSize = 256
      analyser.smoothingTimeConstant = 0.8
      source.connect(analyser)
      audioContext.current = context
      audioSource.current = source
      audioAnalyser.current = analyser
      const samples = new Uint8Array(analyser.fftSize)
      const update = () => {
        if (audioAnalyser.current !== analyser) return
        analyser.getByteTimeDomainData(samples)
        let sum = 0
        for (const sample of samples) { const centered = (sample - 128) / 128; sum += centered * centered }
        const rms = Math.sqrt(sum / samples.length)
        const level = Math.min(1, Math.max(0, (rms - 0.015) / 0.22))
        meterBars.current.forEach((bar, index) => { if (bar) { const wave = 0.55 + 0.45 * Math.sin((index + 1) * 1.7); bar.style.height = `${Math.max(4, Math.round(4 + level * wave * 24))}px` } })
        levelAnimationFrame.current = window.requestAnimationFrame(update)
      }
      levelAnimationFrame.current = window.requestAnimationFrame(update)
    } catch (error) {
      audioSource.current?.disconnect()
      audioAnalyser.current?.disconnect()
      if (context.state !== 'closed') void context.close().catch(() => undefined)
      throw error
    }
  }

  const addPendingClip = (file: File, recordedAtUtc: string | null = null, captured = false, estimatedDurationSeconds: number | null = null) => {
    const objectUrl = URL.createObjectURL(file)
    const pending: PendingAudioClip = { id: `pending-${createIdentifier()}`, file, objectUrl, durationSeconds: estimatedDurationSeconds, recordedAtUtc, captured, offlineId: captured ? createIdentifier() : null, idempotencyKey: captured ? `${createIdentifier()}${createIdentifier()}` : null }
    setPendingClips(current => {
      const next = [...current, pending]
      pendingClipsRef.current = next
      return next
    })
    const audio = document.createElement('audio')
    audio.preload = 'metadata'
    audio.onloadedmetadata = () => {
      const duration = Number.isFinite(audio.duration) ? audio.duration : pending.durationSeconds
      setPendingClips(current => current.map(item => item.id === pending.id ? { ...item, durationSeconds: duration } : item))
      if (duration !== null && duration > MAX_AUDIO_DURATION_SECONDS) {
        URL.revokeObjectURL(objectUrl)
        setPendingClips(current => {
          const next = current.filter(item => item.id !== pending.id)
          pendingClipsRef.current = next
          return next
        })
        setFormError(phrase("Each audio clip must not exceed 10 minutes."))
      }
    }
    audio.onerror = () => undefined
    audio.src = objectUrl
    return pending

  }

  const persistCapturedAudio = async (captured: PendingAudioClip[]) => {
    if (captured.length === 0 || captured.some(clip => clip.durationSeconds === null || clip.durationSeconds <= 0 || !clip.offlineId || !clip.idempotencyKey || !clip.recordedAtUtc)) {
      throw new Error(phrase("Wait for each recording duration to be determined before saving it on this device."))
    }
    const ownerId = currentUserIdRef.current
    const saved = await enqueueOfflineAudioBatch(captured.map(clip => ({
      id: clip.offlineId!, ownerId, blob: clip.file, originalFileName: clip.file.name, contentType: clip.file.type,
      byteLength: clip.file.size, durationSeconds: clip.durationSeconds!, capturedAtUtc: clip.recordedAtUtc!, idempotencyKey: clip.idempotencyKey!,
    })))
    if (currentUserIdRef.current === ownerId) {
      setDeviceAudio(current => [...current.filter(item => !saved.some(next => next.id === item.id)), ...saved].sort((a, b) => a.capturedAtUtc.localeCompare(b.capturedAtUtc)))
      setDeviceAudioVisible(true)
      setDeviceAudioMessage(phrase("Recording saved in this browser. Only its audio is stored; any text or Customer selection in the open form remains unsaved and will not be attached to a later upload."))
      setDeviceAudioError(null)
    }
    const savedIds = new Set(captured.map(clip => clip.id))
    pendingClipsRef.current.forEach(clip => { if (savedIds.has(clip.id)) URL.revokeObjectURL(clip.objectUrl) })
    setPendingClips(current => {
      const next = current.filter(clip => !savedIds.has(clip.id))
      pendingClipsRef.current = next
      return next
    })
    saveAttempt.current = null
    return saved
  }

  const persistCapturedAudioAfterOfflineCapture = (clip: PendingAudioClip) => {
    setDeviceAudioVisible(true); setDeviceAudioError(null); setDeviceAudioMessage(phrase("Saving the recording on this device…"))
    void persistCapturedAudio([clip]).then(() => setFormError(null)).catch(reason => {
      const message = recordingError(reason)
      setDeviceAudioError(message); setDeviceAudioMessage(null); setFormError(message)
    })
  }
  const addPendingFiles = (files: File[], input?: HTMLInputElement) => {
    if (input) input.value = ''
    if (!files.length || mutation || recording || legacySingleMode) return
    const available = MAX_AUDIO_CLIPS - activePersistedClips.length - pendingClips.length
    if (files.length > available) { setFormError(t('notes.maxAudioClips', { count: formatNumber(MAX_AUDIO_CLIPS) })); return }
    for (const file of files) {
      if (file.size > MAX_AUDIO_BYTES) { setFormError(phrase("Each audio clip must not exceed 25 MiB.")); return }
      if (!AUDIO_EXTENSIONS.test(file.name)) { setFormError(phrase("Unsupported audio format. Choose an MP3, WAV, M4A or WebM (.webm or .weba) file.")); return }
    }
    const existingBytes = activePersistedClips.reduce((sum, clip) => sum + clip.byteLength, 0) + pendingClips.reduce((sum, clip) => sum + clip.file.size, 0)
    const addedBytes = files.reduce((sum, file) => sum + file.size, 0)
    if (existingBytes + addedBytes > MAX_AUDIO_AGGREGATE_BYTES) { setFormError(phrase("The combined audio clips must not exceed 200 MiB.")); return }
    setFormError(null)
    files.forEach(file => addPendingClip(file))
  }

  const startRecording = async () => {
    if (!canAddAudio) return
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') { setFormError(phrase("Audio recording is not supported by this browser. You can upload an audio file instead.")); return }
    const captureRequest = ++recordingRequest.current
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      if (captureRequest !== recordingRequest.current || !formOpen) { stream.getTracks().forEach(track => track.stop()); return }
      const candidates = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
      const mimeType = candidates.find(type => typeof MediaRecorder.isTypeSupported !== 'function' || MediaRecorder.isTypeSupported(type))
      const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream)
      mediaStream.current = stream
      mediaRecorder.current = recorder
      const chunks: Blob[] = []
      let capturedAtUtc: string | null = null
      setRecordingSeconds(0)
      recorder.ondataavailable = event => { if (event.data.size > 0) chunks.push(event.data) }
      recorder.onstop = () => {
        if (captureRequest !== recordingRequest.current) return
        const blob = new Blob(chunks, { type: recorder.mimeType || mimeType || 'audio/webm' })
        const capturedAt = capturedAtUtc ?? new Date().toISOString()
        const estimatedDuration = Math.max(1, Math.floor((Date.now() - Date.parse(capturedAt)) / 1000))
        const pending = addPendingClip(new File([blob], `recording.${blob.type.includes('mp4') ? 'm4a' : 'webm'}`, { type: blob.type }), capturedAt, true, Math.min(MAX_AUDIO_DURATION_SECONDS, estimatedDuration))
        if (!navigator.onLine) persistCapturedAudioAfterOfflineCapture(pending)
      }
      try { startAudioMeter(stream) } catch { setFormError(phrase("Live microphone level is unavailable, but recording can continue.")) }
      stream.getTracks().forEach(track => { track.onended = () => { if (captureRequest === recordingRequest.current) { setFormError(phrase("Microphone capture ended unexpectedly. The recording has been stopped.")); stopRecording() } } })
      capturedAtUtc = new Date().toISOString()
      recorder.start()
      setRecording(true)
      recordingStartedAt.current = Date.parse(capturedAtUtc)
      recordingTimer.current = window.setInterval(() => {
        const elapsed = Math.floor((Date.now() - (recordingStartedAt.current ?? Date.now())) / 1000)
        setRecordingSeconds(Math.min(MAX_AUDIO_DURATION_SECONDS, elapsed))
        if (elapsed >= MAX_AUDIO_DURATION_SECONDS) stopRecording()
      }, 1000)
    } catch {
      if (captureRequest === recordingRequest.current) setFormError(phrase("Unable to start audio recording. Check microphone permissions and browser support."))
      stopTracks()
    }
  }

  useEffect(() => {
    if (!formOpen || !autoStartRecordingPending.current) return
    autoStartRecordingPending.current = false
    void startRecording()
  }, [formOpen, startRecording])

  useEffect(() => () => { recordingRequest.current += 1; stopRecording(); clearPendingClips() }, [])

  const load = async (targetPage = page, targetQuery = query) => {
    const key = queryKey(context, 'private-notes:list', { page: targetPage, pageSize: PAGE_SIZE, q: targetQuery.trim() })
    const cached = serverStateCache.getState<PageResponse>(key)
    if (cached.data) { setItems(cached.data.items); setTotal(cached.data.total); setPage(cached.data.page); setLoading(false) } else setLoading(true)
    const currentRequest = ++requestId.current
    setError(null)
    try {
      const result = await serverStateCache.ensure(key, async signal => {
        const params = new URLSearchParams({ page: String(targetPage), pageSize: String(PAGE_SIZE) })
        if (targetQuery.trim()) params.set('q', targetQuery.trim())
        const response = await fetch('/api/v1/private-notes?' + params.toString(), { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return await response.json() as PageResponse
      })
      if (currentRequest !== requestId.current || !result) return
      const pageCount = Math.max(1, Math.ceil(result.total / Math.max(1, result.pageSize)))
      if (targetPage > pageCount) { void load(pageCount, targetQuery); return }
      setItems(result.items); setTotal(result.total); setPage(result.page)
    } catch (reason) { if (currentRequest === requestId.current) setError(localizedError(reason))
    } finally { if (currentRequest === requestId.current) setLoading(false) }
  }

  useEffect(() => { void load(page, appliedQuery); return () => { requestId.current += 1 } }, [listKey])
  useEffect(() => { const timer = window.setTimeout(() => { setPage(1); setAppliedQuery(query.trim()) }, SEARCH_DEBOUNCE_MS); return () => window.clearTimeout(timer) }, [query])

  useEffect(() => {
    if (!formOpen) return
    const key = queryKey(context, 'customers:private-note-search', { q: customerSearch.trim(), page: customerSearchPage, pageSize: 25, isActive: true })
    let cancelled = false
    setCustomerSearchLoading(true); setCustomerSearchError(null)
    void serverStateCache.ensure(key, async signal => {
      const params = new URLSearchParams({ page: String(customerSearchPage), pageSize: '25', isActive: 'true' })
      if (customerSearch.trim()) params.set('q', customerSearch.trim())
      const response = await fetch('/api/v1/customers?' + params.toString(), { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
      return await response.json() as CustomerPageResponse
    }).then(result => {
      if (cancelled || !result) return
      setCustomerSearchTotal(result.total); setCustomerLabels(labels => ({ ...labels, ...Object.fromEntries(result.items.map(item => [item.id, item.legalName])) }))
      setCustomerOptions(current => { const merged = customerSearchPage === 1 ? result.items : [...current, ...result.items]; return [...new Map(merged.map(item => [item.id, item])).values()] })
    }).catch(reason => { if (!cancelled) setCustomerSearchError(localizedError(reason)) }).finally(() => { if (!cancelled) setCustomerSearchLoading(false) })
    return () => { cancelled = true }
  }, [context, customerSearch, customerSearchPage, formOpen, readProblem])

  useEffect(() => {
    const ids = [...new Set(items.map(item => item.customerId).filter((id): id is string => Boolean(id)))]
    let cancelled = false
    for (const customerId of ids) {
      if (customerLabels[customerId]) continue
      const key = queryKey(context, 'customer:private-note-reference', { id: customerId })
      void serverStateCache.ensure(key, async signal => {
        const response = await fetch('/api/v1/customers/' + customerId, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return await response.json() as CustomerOption
      }).then(customer => { if (!cancelled && customer) setCustomerLabels(labels => ({ ...labels, [customerId]: customer.legalName })) }).catch(() => undefined)
    }
    return () => { cancelled = true }
  }, [context, items, customerLabels, readProblem])

  useEffect(() => {
    if (formOpen) {
      if (observedDraft.current !== null && observedDraft.current !== currentDraftSignature) saveAttempt.current = null
      observedDraft.current = currentDraftSignature
      setFormDirty(currentDraftSignature !== baseline.current)
    }
  }, [currentDraftSignature, formOpen])

  useEffect(() => {
    const editing = formOpen && formDirty
    onEditingChange(editing); onOperationPendingChange(mutation); onCreationLockChange(formOpen && formMode === 'create')
    return () => { onEditingChange(false); onOperationPendingChange(false); onCreationLockChange(false) }
  }, [formOpen, formMode, formDirty, mutation, onEditingChange, onOperationPendingChange, onCreationLockChange])

  const resetFormState = () => {
    recordingRequest.current += 1
    if (recording) stopRecording()
    clearPendingClips(); setPendingClipRemovals(new Set()); setRecordingSeconds(0)
    setCustomerSearch(''); setCustomerSearchPage(1); setCustomerOptions([]); setCustomerSearchTotal(0); setFormError(null); setConcurrencyConflict(false); setConcurrencyPopupOpen(false)
    observedDraft.current = null; saveAttempt.current = null
  }

  const fetchNoteDetail = async (noteId: string, signal?: AbortSignal) => {
    const response = await fetch('/api/v1/private-notes/' + noteId, { credentials: 'include', cache: 'no-store', ...(signal ? { signal } : {}) })
    if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
    return { note: await response.json() as PrivateNote, etag: response.headers.get('ETag') }
  }

  const openCreate = (trigger: HTMLElement) => {
    if (mutation) return
    detailRequestId.current += 1; formTrigger.current = trigger; resetFormState(); setFormMode('create'); setSelected(null); setEtag(null); setFormText(''); setFormCustomerId(''); baseline.current = draftSignature('', '', [], []); setFormDirty(false); setFormOpen(true)
  }

  // Consume the one-shot route action on mount before opening the dialog; the existing note form owns all capture behavior.
  // eslint-disable-next-line react-hooks/exhaustive-deps -- Mount-only navigation action must be consumed once.
  useEffect(() => {
    const url = new URL(window.location.href)
    if (url.pathname !== '/private-notes' || url.searchParams.get('new') !== 'record') return
    autoStartRecordingPending.current = url.searchParams.get('start') === 'recording'
    url.searchParams.delete('new')
    url.searchParams.delete('start')
    window.history.replaceState(window.history.state, '', url.pathname + (url.search ? url.search : '') + url.hash)
    const trigger = document.activeElement instanceof HTMLElement ? document.activeElement : document.body
    openCreate(trigger)
  }, [])

  const openEdit = async (note: PrivateNote, trigger: HTMLElement) => {
    if (mutation) return
    const currentDetailRequest = ++detailRequestId.current
    formTrigger.current = trigger; resetFormState(); setFormMode('edit'); setSelected(note); setFormText(note.text ?? ''); setFormCustomerId(note.customerId ?? ''); baseline.current = draftSignature(note.text ?? '', note.customerId ?? '', [], []); setFormDirty(false); setFormOpen(true)
    try {
      const key = queryKey(context, 'private-notes:detail', { id: note.id })
      const detail = await serverStateCache.ensure(key, signal => fetchNoteDetail(note.id, signal))
      if (detail && currentDetailRequest === detailRequestId.current) {
        setSelected(detail.note); setFormText(detail.note.text ?? ''); setFormCustomerId(detail.note.customerId ?? ''); setEtag(detail.etag); baseline.current = draftSignature(detail.note.text ?? '', detail.note.customerId ?? '', [], [])
        if (detail.note.customerId && !customerLabels[detail.note.customerId]) {
          const customerId = detail.note.customerId; const customerKey = queryKey(context, 'customer:private-note-reference', { id: customerId })
          void serverStateCache.ensure(customerKey, async signal => { const response = await fetch('/api/v1/customers/' + customerId, { credentials: 'include', cache: 'no-store', signal }); if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response)); return await response.json() as CustomerOption }).then(customer => { if (customer && currentDetailRequest === detailRequestId.current) setCustomerLabels(labels => ({ ...labels, [customerId]: customer.legalName })) }).catch(() => undefined)
        }
      }
    } catch (reason) { if (currentDetailRequest === detailRequestId.current) setFormError(localizedError(reason)) }
  }

  const finishCloseForm = (refreshList = false) => {
    const shouldRefreshList = refreshList && formMode === 'edit'
    detailRequestId.current += 1; resetFormState(); setFormOpen(false); setSelected(null); setEtag(null); setFormDirty(false); formTrigger.current?.focus()
    if (shouldRefreshList) {
      const listKey = queryKey(context, 'private-notes:list', { page, pageSize: PAGE_SIZE, q: appliedQuery })
      serverStateCache.invalidate(listKey)
      void load(page, appliedQuery)
    }
  }

const closeForm = () => {
    if (mutation) return
    if (currentDraftSignature !== baseline.current) { setDiscardOpen(true); return }
    finishCloseForm(formMode === 'edit')
  }

  const reloadLatestNote = async () => {
    if (!selected || mutation) return
    const noteId = selected.id
    const currentDetailRequest = ++detailRequestId.current
    setMutation(true)
    setFormError(null)
    try {
      const detail = await fetchNoteDetail(noteId)
      if (currentDetailRequest !== detailRequestId.current) return
      clearPendingClips()
      setPendingClipRemovals(new Set())
      setSelected(detail.note)
      setFormText(detail.note.text ?? '')
      setFormCustomerId(detail.note.customerId ?? '')
      setEtag(detail.etag)
      baseline.current = draftSignature(detail.note.text ?? '', detail.note.customerId ?? '', [], [])
      observedDraft.current = null
      saveAttempt.current = null
      setFormDirty(false)
      setConcurrencyConflict(false)
      setConcurrencyPopupOpen(false)
      serverStateCache.set(queryKey(context, 'private-notes:detail', { id: noteId }), detail)
      if (detail.note.customerId && !customerLabels[detail.note.customerId]) {
        const customerId = detail.note.customerId
        const customerKey = queryKey(context, 'customer:private-note-reference', { id: customerId })
        void serverStateCache.ensure(customerKey, async signal => {
          const response = await fetch('/api/v1/customers/' + customerId, { credentials: 'include', cache: 'no-store', signal })
          if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
          return await response.json() as CustomerOption
        }).then(customer => { if (customer && currentDetailRequest === detailRequestId.current) setCustomerLabels(labels => ({ ...labels, [customerId]: customer.legalName })) }).catch(() => undefined)
      }
    } catch (reason) {
      if (currentDetailRequest === detailRequestId.current) setFormError(localizedError(reason))
    } finally {
      if (currentDetailRequest === detailRequestId.current) setMutation(false)
    }
  }

  const requestLatestReload = () => { if (!mutation) void reloadLatestNote() }

  const openDownload = (note: PrivateNote, clip: AudioClip, index: number, trigger: HTMLElement) => { if (downloadLoading) return; downloadTrigger.current = trigger; setDownloadError(null); setDownloadTarget({ note, clip, index }) }
  const closeDownload = () => { if (downloadLoading) return; downloadRequest.current += 1; setDownloadTarget(null); setDownloadError(null) }

  const downloadAudio = async (format: 'original' | 'mp3') => {
    const target = downloadTarget
    if (!target || downloadLoading) return
    const request = ++downloadRequest.current; setDownloadLoading(true); setDownloadError(null)
    try {
      const response = await fetch(`${clipAudioUrl(target.note, target.clip)}?format=${format}`, { credentials: 'include' })
      if (!response.ok) throw new Error(await readProblem(response))
      const blob = await response.blob()
      if (request !== downloadRequest.current) return
      const url = URL.createObjectURL(blob); const anchor = document.createElement('a'); anchor.href = url; anchor.download = audioDownloadName(target.note.id, target.clip.contentType, format); document.body.append(anchor); anchor.click(); anchor.remove(); window.setTimeout(() => URL.revokeObjectURL(url), 0); setDownloadTarget(null)
    } catch (reason) { if (request === downloadRequest.current) setDownloadError(localizedError(reason))
    } finally { if (request === downloadRequest.current) setDownloadLoading(false) }
  }

  const removePendingClip = (id: string) => { const clip = pendingClips.find(item => item.id === id); if (!clip) return; URL.revokeObjectURL(clip.objectUrl); setPendingClips(current => { const next = current.filter(item => item.id !== id); pendingClipsRef.current = next; return next }) }
  const togglePersistedClipRemoval = (clip: AudioClip) => {
    if (mutation) return
    setPendingClipRemovals(current => { const next = new Set(current); if (next.has(clip.id)) next.delete(clip.id); else next.add(clip.id); return next })
  }

  const getCsrf = async (signal?: AbortSignal) => { const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', ...(signal ? { signal } : {}) }); if (!response.ok) throw new Error(phrase("Unable to obtain a CSRF token.")); return (await response.json() as { token: string }).token }

  const refreshDeviceAudioQueue = async (showError = false) => {
    const ownerId = currentUserIdRef.current
    try {
      const records = await recoverOfflineAudio(ownerId)
      if (currentUserIdRef.current === ownerId) {
        setDeviceAudio(records)
        if (records.length > 0) setDeviceAudioVisible(true)
      }
      return records
    } catch (reason) {
      if (showError && currentUserIdRef.current === ownerId) {
        setDeviceAudioVisible(true)
        setDeviceAudioError(recordingError(reason))
      }
      return []
    }
  }

  const keepCapturedAudioOnDevice = async () => {
    if (mutation || recording || formMode !== 'create') return
    const captured = pendingClips.filter(clip => clip.captured)
    if (captured.length === 0) return
    setDeviceAudioVisible(true); setDeviceAudioError(null); setDeviceAudioMessage(null)
    if (captured.length !== pendingClips.length) {
      setDeviceAudioError(phrase("Only microphone recordings can be saved for later upload. Remove selected audio files first."))
      return
    }
    try { await persistCapturedAudio(captured) }
    catch (reason) { setDeviceAudioError(recordingError(reason)) }
  }
  const uploadDeviceAudio = async (record: OfflineAudioRecord) => {
    if (deviceAudioBusy.current) return
    if (!online) { setDeviceAudioError(phrase("Reconnect to the internet before uploading this recording.")); return }
    const ownerId = record.ownerId
    if (ownerId !== currentUserIdRef.current) return
    deviceAudioBusy.current = true
    setDeviceAudioBusyId(record.id); setDeviceAudioVisible(true); setDeviceAudioError(null); setDeviceAudioMessage(null)
    let timeout: number | null = null
    try {
      const claimed = await claimOfflineAudioUpload(ownerId, record.id)
      if (!claimed) {
        await refreshDeviceAudioQueue(true)
        setDeviceAudioMessage(phrase("This recording is already uploading or its safe retry window has expired. Check its status before continuing."))
        return
      }
      setDeviceAudio(current => current.map(item => item.id === claimed.id ? claimed : item))
      if (currentUserIdRef.current !== ownerId) {
        await releaseOfflineAudioUpload(ownerId, claimed.id)
        return
      }
      const controller = new AbortController()
      timeout = window.setTimeout(() => controller.abort(), 60_000)
      const csrf = await getCsrf(controller.signal)
      if (currentUserIdRef.current !== ownerId) {
        await releaseOfflineAudioUpload(ownerId, claimed.id)
        return
      }
      const candidateRecordedAtUtc = claimed.firstAttemptAtUtc ? claimed.uploadRecordedAtUtc : getRecordedAtUtcForUpload(claimed)
      const requestRecord = await markOfflineAudioRequestStarted(ownerId, claimed.id, candidateRecordedAtUtc)
      if (!requestRecord) throw new Error(phrase("The local upload could not be prepared safely."))
      const body = new FormData()
      body.set('audio', requestRecord.blob, requestRecord.originalFileName)
      const recordedAtUtc = requestRecord.uploadRecordedAtUtc
      const captureTimestampMayNotBeRetained = recordedAtUtc === null || getRecordedAtUtcForUpload(requestRecord) === null
      if (recordedAtUtc) body.set('recordedAtUtc', recordedAtUtc)
      const response = await fetch('/api/v1/private-notes', {
        method: 'POST',
        credentials: 'include',
        headers: { 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': requestRecord.idempotencyKey },
        body,
        signal: controller.signal,
      })
      if (!response.ok) throw new Error(phrase("The server did not confirm that the recording was saved."))
      const created = await response.json() as { id?: unknown }
      if (typeof created?.id !== 'string' || created.id.length === 0) throw new Error(phrase("The upload response did not confirm a persisted private note."))
      const deleted = await deleteAcknowledgedOfflineAudio(ownerId, claimed.id)
      if (!deleted) throw new Error(phrase("The server saved the note, but the local copy could not be removed."))
      if (currentUserIdRef.current === ownerId) {
        await refreshDeviceAudioQueue(true)
        serverStateCache.invalidate(queryKey(context, 'private-notes:list', { page, pageSize: PAGE_SIZE, q: appliedQuery }))
        void load(page, appliedQuery)
        setDeviceAudioMessage(captureTimestampMayNotBeRetained ? t('notes.deviceAudioUploadSavedWithTimestamp') : t('notes.deviceAudioUploadSaved'))
      }
    } catch {
      const released = await releaseOfflineAudioUpload(ownerId, record.id).catch(() => null)
      if (currentUserIdRef.current === ownerId) {
        await refreshDeviceAudioQueue(true)
        if (released?.state === 'UNRESOLVED') {
          setDeviceAudioError(phrase("Upload was not confirmed. The recording remains on this device."))
          setDeviceAudioMessage(phrase("The seven-day idempotency window has expired. To avoid creating a duplicate, this app will not resend the recording; the local audio is preserved."))
        } else if (released?.firstAttemptAtUtc) {
          setDeviceAudioError(phrase("Upload was not confirmed. The recording remains on this device. You can retry with the same idempotency key while the server’s seven-day retry window remains open."))
        } else {
          setDeviceAudioError(phrase("Upload could not be started. The recording remains on this device and can be uploaded when the connection is available."))
        }
      }
    } finally {
      if (timeout !== null) window.clearTimeout(timeout)
      deviceAudioBusy.current = false
      setDeviceAudioBusyId(null)
    }
  }

  const confirmDeleteDeviceAudio = async () => {
    const target = deviceAudioDeleteTarget
    if (!target || deviceAudioBusy.current) return
    setDeviceAudioError(null)
    try {
      const deleted = await deleteOfflineAudio(target.ownerId, target.id)
      if (!deleted) throw new Error(phrase("This recording is currently uploading and cannot be deleted yet."))
      setDeviceAudio(current => current.filter(item => item.id !== target.id))
      setDeviceAudioDeleteTarget(null)
      setDeviceAudioMessage(phrase("The device-only recording was deleted from this browser."))
    } catch (reason) {
      setDeviceAudioError(recordingError(reason))
    }
  }

  const validateFinalState = () => {
    const finalBytes = activePersistedClips.reduce((sum, clip) => sum + clip.byteLength, 0) + pendingClips.reduce((sum, clip) => sum + clip.file.size, 0)
    const knownDuration = activePersistedClips.reduce((sum, clip) => sum + clip.durationSeconds, 0) + pendingClips.reduce((sum, clip) => sum + (clip.durationSeconds ?? 0), 0)
    if (activePersistedClips.length + pendingClips.length > MAX_AUDIO_CLIPS) return t('notes.maxAudioClips', { count: formatNumber(MAX_AUDIO_CLIPS) })
    if (finalBytes > MAX_AUDIO_AGGREGATE_BYTES) return phrase('The combined audio clips must not exceed 200 MiB.')
    if (knownDuration > MAX_AUDIO_AGGREGATE_DURATION_SECONDS) return t('notes.maxAudioDuration')
    if (!formText.trim() && activePersistedClips.length + pendingClips.length === 0) return t('notes.textOrAudioRequired')
    return null
  }

  const getSaveKey = async () => {
    const files = await Promise.all(pendingClips.map(clip => fileFingerprint(clip.file, clip.recordedAtUtc)))
    const fingerprint = JSON.stringify({ mode: formMode, noteId: selected?.id ?? null, text: formText, customerId: formCustomerId || null, removeClipIds: [...pendingClipRemovals].sort(), files })
    if (!saveAttempt.current || saveAttempt.current.fingerprint !== fingerprint) saveAttempt.current = { fingerprint, key: `${createIdentifier()}${createIdentifier()}` }
    return saveAttempt.current.key
  }

  const save = async (event: FormEvent) => {
    event.preventDefault()
    if (mutation || (formMode === 'edit' && (!selected || !etag))) return
    const validation = validateFinalState(); if (validation) { setFormError(validation); return }
    setMutation(true); setFormError(null)
    try {
      const csrf = await getCsrf(); const modern = formMode === 'create' || isModernNote(selected) || pendingClips.length > 1 || (pendingClipRemovals.size > 0 && !legacySingleMode)
      let response: Response
      if (formMode === 'create') {
        const body = new FormData(); if (formText.trim()) body.set('text', formText); if (formCustomerId) body.set('customerId', formCustomerId); pendingClips.forEach(clip => { body.append('audio', clip.file, clip.file.name); body.append('recordedAtUtc', clip.recordedAtUtc ?? ''); body.append('fileLastModifiedAtUtc', clip.recordedAtUtc === null && clip.file.lastModified > 0 ? new Date(clip.file.lastModified).toISOString() : '') })
        response = await fetch('/api/v1/private-notes', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': await getSaveKey() }, body })
      } else if (modern) {
        const body = new FormData(); body.set('operations', JSON.stringify({ text: formText, customerId: formCustomerId || null, removeClipIds: [...pendingClipRemovals], recordedAtUtc: pendingClips.map(clip => clip.recordedAtUtc), fileLastModifiedAtUtc: pendingClips.map(clip => clip.recordedAtUtc === null && clip.file.lastModified > 0 ? new Date(clip.file.lastModified).toISOString() : null) })); pendingClips.forEach(clip => body.append('audio', clip.file, clip.file.name))
        response = await fetch('/api/v1/private-notes/' + selected!.id, { method: 'PATCH', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'If-Match': etag!, 'Idempotency-Key': await getSaveKey() }, body })
      } else {
        const patch: Record<string, unknown> = { text: formText, customerId: formCustomerId || null }; if (pendingClipRemovals.size > 0) patch.removeAudio = true
        response = await fetch('/api/v1/private-notes/' + selected!.id, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf, 'If-Match': etag! }, body: JSON.stringify(patch) })
      }
      if (!response.ok) {
        if (response.status === 412) { setFormError(null); setConcurrencyConflict(true); setConcurrencyPopupOpen(true); return }
        setFormError(await readProblem(response)); return
      }
      let next = await response.json() as PrivateNote; let responseEtag = response.headers.get('ETag') ?? etag
      if (!modern && formMode === 'edit' && pendingClips.length === 1 && pendingClipRemovals.size === 0) {
        const audioBody = new FormData(); audioBody.set('audio', pendingClips[0].file, pendingClips[0].file.name); if (pendingClips[0].recordedAtUtc) audioBody.set('recordedAtUtc', pendingClips[0].recordedAtUtc); else if (pendingClips[0].file.lastModified > 0) audioBody.set('fileLastModifiedAtUtc', new Date(pendingClips[0].file.lastModified).toISOString())
        const audioResponse = await fetch('/api/v1/private-notes/' + selected!.id + '/audio', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'If-Match': responseEtag!, 'Idempotency-Key': await getSaveKey() }, body: audioBody })
        if (!audioResponse.ok) {
          if (audioResponse.status === 412) { setFormError(null); setConcurrencyConflict(true); setConcurrencyPopupOpen(true); return }
          setFormError(await readProblem(audioResponse)); return
        }
        next = await audioResponse.json() as PrivateNote; responseEtag = audioResponse.headers.get('ETag') ?? responseEtag
      }
      if (next.customerId && formCustomerLabel && !formCustomerLabel.startsWith('Loading ')) setCustomerLabels(labels => ({ ...labels, [next.customerId!]: formCustomerLabel }))
      if (formMode === 'edit') serverStateCache.set(queryKey(context, 'private-notes:detail', { id: next.id }), { note: next, etag: responseEtag })
      serverStateCache.invalidate(queryKey(context, 'private-notes:list')); finishCloseForm(); await load(page, query)
    } catch (reason) { setFormError(localizedError(reason))
    } finally { setMutation(false) }
  }

  const remove = async () => {
    if (!deleteTarget || mutation) return
    setMutation(true); setDeleteError(null)
    try {
      const key = queryKey(context, 'private-notes:detail', { id: deleteTarget.id })
      const detail = await serverStateCache.ensure(key, async signal => { const response = await fetch('/api/v1/private-notes/' + deleteTarget.id, { credentials: 'include', cache: 'no-store', signal }); if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response)); return { note: await response.json() as PrivateNote, etag: response.headers.get('ETag') } })
      if (!detail?.etag) { setDeleteError(phrase("The note version could not be verified.")); return }
      const response = await fetch('/api/v1/private-notes/' + deleteTarget.id, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': await getCsrf(), 'If-Match': detail.etag } })
      if (!response.ok) { setDeleteError(await readProblem(response)); return }
      setDeleteTarget(null); serverStateCache.invalidate(key); serverStateCache.invalidate(queryKey(context, 'private-notes:list')); await load(page, query)
    } catch (reason) { setDeleteError(localizedError(reason))
    } finally { setMutation(false) }
  }

  const pageCount = Math.max(1, Math.ceil(total / PAGE_SIZE))
  return <section className="page-section private-notes-page" aria-labelledby="private-notes-title">
    <div className="page-header"><div><p className="eyebrow"><Phrase source={"Workspace"} /></p><h2 id="private-notes-title"><Phrase source={"Private Notes"} /></h2><p className="page-description"><Phrase source={"Notes visible only to you."} /></p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={mutation || formOpen}><Phrase source={"New private note"} /></button></div>
    {deviceAudioVisible && <section className="private-note-pending-clips private-note-device-audio" aria-labelledby="device-audio-title">
      <div className="private-note-pending-heading"><h4 id="device-audio-title"><Phrase source={"Device-only recordings"} /></h4><p>{t('notes.deviceOnlyAudioNotice')}</p></div>
      {deviceAudioError && <p role="alert" className="feedback error-feedback">{recordingErrorText(deviceAudioError)}</p>}
      {deviceAudioMessage && <p role="status" className="feedback">{deviceAudioMessage}</p>}
      {deviceAudio.filter(record => record.ownerId === currentUserId).map(record => {
        const firstAttempt = record.firstAttemptAtUtc ? Date.parse(record.firstAttemptAtUtc) : null
        const retryWindowExpired = firstAttempt !== null && (!Number.isFinite(firstAttempt) || Date.now() - firstAttempt >= OFFLINE_AUDIO_LIMITS.idempotencyWindowMs)
        const unresolved = record.state === 'UNRESOLVED' || retryWindowExpired
const captureTimeOutsideWindow = getRecordedAtUtcForUpload(record) === null
        const captureTimeWillBeOmitted = record.firstAttemptAtUtc ? !record.uploadRecordedAtUtc : captureTimeOutsideWindow
        const retryTimestampMayBeRejected = Boolean(record.firstAttemptAtUtc && record.uploadRecordedAtUtc && captureTimeOutsideWindow)
        const status = record.state === 'UPLOADING' ? t('notes.deviceAudioStatus.uploading') : unresolved
          ? t('notes.deviceAudioStatus.expired')
          : record.firstAttemptAtUtc ? t('notes.deviceAudioStatus.retry')
            : t('notes.deviceAudioStatus.deviceOnly')
        return <article className="private-note-clip pending-audio-clip" key={record.id}>
          <strong>{record.originalFileName}</strong><small>{t('notes.deviceAudioMetadata', { duration: formatNumber(Math.round(record.durationSeconds)), size: formatNumber(Math.round(record.byteLength / 1024)), date: formatDate(record.capturedAtUtc, { dateStyle: 'medium', timeStyle: 'short' }) })}</small>
          <p role="status">{status}</p>
          {captureTimeWillBeOmitted && <small>{t('notes.captureTimeExpired')}</small>}{retryTimestampMayBeRejected && <small>{t('notes.captureTimeRetry')}</small>}
          <div className="private-note-clip-actions"><button type="button" onClick={() => void uploadDeviceAudio(record)} disabled={!online || deviceAudioBusyId !== null || record.state === 'UPLOADING' || unresolved}>{record.state === 'UPLOADING' ? t('common.uploading') : record.firstAttemptAtUtc ? t('common.retryUpload') : t('common.uploadWhenOnline')}</button><button type="button" className="secondary-button" onClick={() => setDeviceAudioDeleteTarget(record)} disabled={deviceAudioBusyId === record.id || record.state === 'UPLOADING'}><Phrase source={"Delete from this device"} /></button></div>
        </article>
      })}
      {deviceAudio.length === 0 && !deviceAudioError && <p role="status"><Phrase source={"No device-only recordings are waiting to upload."} /></p>}
    </section>}
    <div className="customer-filters"><label><Phrase source={"Search private notes"} /><input aria-label={t('notes.search')} value={query} maxLength={100} disabled={formOpen || mutation} onChange={event => setQuery(event.target.value)} /></label></div>
    {error && <p role="alert" className="feedback error-feedback">{error}</p>}{loading && <p role="status"><Phrase source={"Loading private notes…"} /></p>}{!loading && items.length === 0 && <p role="status" className="empty-state"><Phrase source={"No private notes found."} /></p>}
    {!loading && items.length > 0 && <ul className="record-list private-note-list">{items.map(note => { const clips = clipItems(note); return <li className="record-card private-note-card" key={note.id}>
      <p>{note.text}</p>{note.customerId && <small>{t('notes.customerLabel', { name: customerLabels[note.customerId] ?? phrase('Loading customer…') })}</small>}
      {clips.map((clip, index) => <div className="private-note-audio" key={clip.id}><audio controls preload="none" src={clipAudioUrl(note, clip)} aria-label={clips.length === 1 ? t('notes.audio.label') : t('notes.audio.clipLabel', { index: index + 1 })} /><small>{t('notes.audioMetadata', { name: clip.originalFileName, duration: formatNumber(Math.round(clip.durationSeconds)), size: formatNumber(Math.round(clip.byteLength / 1024)) })}</small><button type="button" className="secondary-button" onClick={event => openDownload(note, clip, index, event.currentTarget)} disabled={mutation || formOpen}>{clips.length === 1 ? t('notes.audio.download') : t('notes.audio.downloadClip', { index: index + 1 })}</button></div>)}
      <small>{formatDate(note.createdAtUtc, { dateStyle: 'medium', timeStyle: 'short' })}</small><div className="record-actions"><button type="button" onClick={event => void openEdit(note, event.currentTarget)} disabled={mutation || formOpen}><Phrase source={"Edit note"} /></button><button type="button" className="danger-action" onClick={() => { setDeleteError(null); setDeleteTarget(note) }} disabled={mutation || formOpen}><Phrase source={"Delete note"} /></button></div>
      <PrivateNoteAiWorkflow key={`${currentUserId}:${note.id}`} note={note} readProblem={readProblem} />
    </li> })}</ul>}
    {!loading && items.length > 0 && <div className="list-footer"><span>{t(total === 1 ? 'notes.noteCount.one' : 'notes.noteCount.many', { count: formatNumber(total) })}</span>{pageCount > 1 && <nav className="pagination" aria-label={t('notes.notePagination')}><button type="button" disabled={page <= 1 || mutation} onClick={() => { setPage(value => value - 1); void load(page - 1, query) }}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={pageCount} /></span><button type="button" disabled={page >= pageCount || mutation} onClick={() => { setPage(value => value + 1); void load(page + 1, query) }}><Phrase source={"Next"} /></button></nav>}</div>}
    <EntityFormDialog open={formOpen} size="lg" className="private-note-dialog" title={phrase(formMode === 'create' ? 'New private note' : 'Edit private note')} description={phrase('Private notes are visible only to their owner.')} isSubmitting={mutation} returnFocus={formTrigger.current} onRequestClose={closeForm} footer={<div className="record-actions private-note-form-actions">{formMode === 'create' && pendingClips.some(clip => clip.captured) && <button type="button" className="secondary-button" onClick={() => void keepCapturedAudioOnDevice()} disabled={mutation || recording}><Phrase source={"Save recording on this device"} /></button>}
<button type="submit" form="private-note-form" disabled={mutation || concurrencyConflict}>{mutation ? t('notes.saving') : t('notes.save')}</button><button type="button" className="secondary-button" onClick={closeForm} disabled={mutation}><Phrase source={"Cancel"} /></button></div>}>
      <form id="private-note-form" className="customer-form private-note-form" onSubmit={save}><fieldset className="private-note-form-fields" disabled={mutation}>
        <SearchableSelect label={phrase('Customer (optional)')} ariaLabel={phrase('Private note customer')} value={formCustomerId} selectedOption={formCustomerId ? { value: formCustomerId, label: customerLabels[formCustomerId] ?? phrase('Loading customer…') } : undefined} options={[{ value: '', label: t('notes.noCustomer') }, ...customerOptions.map(customer => ({ value: customer.id, label: customer.legalName } as SearchableSelectOption))]} loading={customerSearchLoading} error={customerSearchError} placeholder={phrase('Search customers')} emptyLabel={phrase('No matching customers.')} onQueryChange={value => { setCustomerSearch(value); setCustomerSearchPage(1) }} onLoadMore={() => setCustomerSearchPage(value => value + 1)} hasMore={customerOptions.length < customerSearchTotal} onChange={value => setFormCustomerId(value)} />
        <label><Phrase source={"Text"} /><textarea aria-label={phrase('Private note text')} value={formText} maxLength={20_000} onChange={event => setFormText(event.target.value)} autoFocus /></label>
        {persistedClips.length > 0 && <div className="private-note-audio-controls persisted-audio-clips"><h3><Phrase source={"Saved audio clips"} /></h3>{persistedClips.map((clip, index) => { const removed = pendingClipRemovals.has(clip.id); const legacy = clip.id.startsWith('legacy-'); const clipNumber = formatNumber(index + 1); const audioItem = legacy ? t('notes.audio.item') : t('notes.audio.clipItem', { index: clipNumber }); return <div className={`private-note-clip ${removed ? 'pending-audio-removal' : ''}`} key={clip.id}>
          <audio controls preload="none" src={clipAudioUrl(selected!, clip)} aria-label={legacy ? t('notes.audio.savedLabel') : t('notes.audio.savedClipLabel', { index: clipNumber })} /><small className="private-note-clip-meta" title={clip.originalFileName}><span className="private-note-clip-name">{clip.originalFileName}</span><span aria-hidden="true">·</span><span>{t('notes.audioMeasurements', { duration: formatNumber(Math.round(clip.durationSeconds)), size: formatNumber(Math.round(clip.byteLength / 1024)) })}</span></small><div className="private-note-clip-actions"><button type="button" className="secondary-button" onClick={event => openDownload(selected!, clip, index, event.currentTarget)} disabled={mutation}>{legacy ? t('notes.audio.download') : t('notes.audio.downloadClip', { index: clipNumber })}</button>{removed ? <button type="button" className="secondary-button" onClick={() => togglePersistedClipRemoval(clip)}>{legacy ? t('notes.audio.undoRemoval') : t('notes.audio.undoClipRemoval', { index: clipNumber })}</button> : <button type="button" className="secondary-button" onClick={() => togglePersistedClipRemoval(clip)}>{legacy ? t('notes.audio.delete') : t('notes.audio.deleteClip', { index: clipNumber })}</button>}</div>{removed && <p role="status" className="feedback">{t('notes.audioWillBeDeleted', { item: audioItem })}</p>}
        </div>})}</div>}
        <div className="private-note-audio-controls private-note-add-audio"><h3><Phrase source={"Add audio clips"} /></h3>{!online && <p role="status"><Phrase source={"Offline: microphone recordings will be stored only in this browser. Text and Customer details are not saved with device-only audio."} /></p>}<label><Phrase source={"Upload audio clips"} /><input ref={audioInputRef} aria-label={phrase('Upload private note audio')} type="file" multiple accept="audio/mpeg,audio/wav,audio/x-wav,audio/mp4,audio/webm,.webm,.weba" disabled={!canAddAudio} onChange={event => addPendingFiles(Array.from(event.target.files ?? []), event.currentTarget)} /></label>
          <div className="record-actions"><button type="button" onClick={() => void startRecording()} disabled={!canAddAudio}><Phrase source={"Start recording"} /></button>{recording && <button type="button" onClick={stopRecording}><Phrase source={"Stop recording"} /></button>}{recording && <div className="recording-status" role="status" aria-label={t('notes.recordingElapsed', { seconds: formatNumber(recordingSeconds) })}><span className="recording-led" aria-hidden="true" /><strong><Phrase source={"Recording"} /></strong><span>{formatRecordingTime(recordingSeconds)} / 10:00</span><span className="recording-level-meter" aria-hidden="true">{Array.from({ length: RECORDING_BAR_COUNT }, (_, index) => <span className="recording-level-bar" key={index} ref={bar => { meterBars.current[index] = bar }} />)}</span></div>}</div>
      {deviceAudioMessage && formOpen && <p role="status" className="feedback">{deviceAudioMessage}</p>}{pendingClips.length > 0 && <div className="private-note-pending-clips"><div className="private-note-pending-heading"><h4>{t('notes.pendingAudioClips', { count: formatNumber(pendingClips.length) })}</h4><p><Phrase source={"These clips will be added when you save the note."} /></p></div>{pendingClips.map((clip, index) => { const clipNumber = formatNumber(index + 1); return <div className="private-note-clip pending-audio-clip" key={clip.id}><audio controls src={clip.objectUrl} aria-label={pendingClips.length === 1 ? t('notes.audio.previewLabel') : t('notes.audio.previewClipLabel', { index: clipNumber })} /><small className="private-note-clip-meta" title={clip.file.name}><span className="private-note-clip-name">{clip.file.name}</span><span aria-hidden="true">·</span><span>{clip.durationSeconds === null ? t('notes.durationPending') : `${formatNumber(Math.round(clip.durationSeconds))} s`} · {formatNumber(Math.round(clip.file.size / 1024))} KiB</span></small><div className="private-note-clip-actions"><button type="button" className="secondary-button" onClick={() => removePendingClip(clip.id)}>{pendingClips.length === 1 ? t('notes.audio.discard') : t('notes.audio.discardClip', { index: clipNumber })}</button></div></div>})}</div>}
        </div>
      </fieldset>{formError && <p role="alert" className="feedback error-feedback">{recordingErrorText(formError)}</p>}</form>
      {concurrencyConflict && concurrencyPopupOpen && <div role="alert" aria-live="assertive" className="feedback error-feedback private-note-concurrency-popup"><h3><Phrase source={"This note has changed"} /></h3><p>{t('notes.updatedElsewhere')}</p><p><Phrase source={"Your draft is still open. Reloading the latest version will discard pending changes."} /></p><div className="private-note-concurrency-actions"><button type="button" onClick={requestLatestReload} disabled={mutation}><Phrase source={"Reload latest version"} /></button><button type="button" className="secondary-button" onClick={() => { setConcurrencyPopupOpen(false); closeForm() }} disabled={mutation}><Phrase source={"Cancel"} /></button></div></div>}
    </EntityFormDialog>
    <EntityFormDialog open={downloadTarget !== null} size="sm" className="audio-download-dialog" title={phrase('Download audio')} description={downloadTarget ? t('notes.originalFormat', { format: downloadTarget.clip.contentType }) : undefined} isSubmitting={downloadLoading} returnFocus={downloadTrigger.current} onRequestClose={closeDownload}>{downloadTarget && <div className="audio-download-options"><p>{downloadTarget.clip.originalFileName}</p><button type="button" onClick={() => void downloadAudio('original')} disabled={downloadLoading}><Phrase source={"Original audio"} /></button><p><Phrase source={"Download the original recording without conversion."} /></p><button type="button" onClick={() => void downloadAudio('mp3')} disabled={downloadLoading}>{downloadLoading ? t('notes.convertingMp3') : 'MP3'}</button><p><Phrase source={"Download a converted MP3 for wider compatibility."} /></p>{downloadError && <p role="alert" className="feedback error-feedback">{downloadError}</p>}<div className="record-actions"><button type="button" className="secondary-button" onClick={closeDownload} disabled={downloadLoading}><Phrase source={"Cancel"} /></button></div></div>}</EntityFormDialog>
    {deleteTarget && <ConfirmationDialog title={t('notes.deletePrivateNoteQuestion')} description={t('notes.privateNoteDeletedDescription')} confirmLabel={phrase('Delete note')} confirmClassName="danger-action" error={deleteError} isSubmitting={mutation} onCancel={() => { if (!mutation) setDeleteTarget(null) }} onConfirm={() => void remove()} />}
    {deviceAudioDeleteTarget && <ConfirmationDialog title={t('notes.deleteDeviceRecordingQuestion')} description={t('notes.deviceRecordingDeletedDescription')} confirmLabel={t('notes.deleteFromDevice')} confirmClassName="danger-action" onCancel={() => setDeviceAudioDeleteTarget(null)} onConfirm={() => void confirmDeleteDeviceAudio()} />}
    {discardOpen && <ConfirmationDialog title={t('notes.discardUnsavedQuestion')} description={t('navigation.privateNoteDiscardDescription')} confirmLabel={t('common.discardChanges')} onCancel={() => setDiscardOpen(false)} onConfirm={() => { setDiscardOpen(false); finishCloseForm(formMode === 'edit') }} />}
  </section>
}

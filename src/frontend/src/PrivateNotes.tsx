import { FormEvent, useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { SearchableSelect, type SearchableSelectOption } from './SearchableSelect'
import { cacheContextKey, queryKey, serverStateCache, ServerQueryError } from './serverStateCache'

type PrivateNote = {
  id: string
  customerId: string | null
  text: string | null
  audio: { contentType: string; byteLength: number; durationSeconds: number } | null
  audioClips: Array<{
    id: string
    originalFileName: string
    contentType: string
    byteLength: number
    durationSeconds: number
    createdAtUtc: string
  }>
  createdAtUtc: string
  updatedAtUtc: string
}
type CustomerOption = { id: string; legalName: string }
type PageResponse = { items: PrivateNote[]; page: number; pageSize: number; total: number }
type CustomerPageResponse = { items: CustomerOption[]; page: number; pageSize: number; total: number }

const PAGE_SIZE = 25
const SEARCH_DEBOUNCE_MS = 300
const MAX_AUDIO_BYTES = 26_214_400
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

function audioDownloadName(noteId: string, contentType: string, format: 'original' | 'mp3' = 'original') {
  const extension = format === 'mp3' ? 'mp3' : contentType === 'audio/mpeg' ? 'mp3'
    : contentType === 'audio/wav' ? 'wav'
      : contentType === 'audio/mp4' ? 'm4a'
        : contentType === 'audio/webm' ? 'webm' : 'audio'
  return `private-note-${noteId}.${extension}`
}

export function PrivateNotesPage({
  currentUserId,
  readProblem,
  onEditingChange,
  onOperationPendingChange,
  onCreationLockChange,
}: {
  currentUserId: string
  readProblem: (response: Response) => Promise<string>
  onEditingChange: (editing: boolean) => void
  onOperationPendingChange: (pending: boolean) => void
  onCreationLockChange: (locked: boolean) => void
}) {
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
  const [formError, setFormError] = useState<string | null>(null)
  const [formDirty, setFormDirty] = useState(false)
  const [audioFile, setAudioFile] = useState<File | null>(null)
  const [audioPreviewUrl, setAudioPreviewUrl] = useState<string | null>(null)
  const audioPreviewUrlRef = useRef<string | null>(null)
  const audioInputRef = useRef<HTMLInputElement | null>(null)
  const [recording, setRecording] = useState(false)
  const [recordingSeconds, setRecordingSeconds] = useState(0)
  const mediaRecorder = useRef<MediaRecorder | null>(null)
  const mediaStream = useRef<MediaStream | null>(null)
  const recordingChunks = useRef<Blob[]>([])
  const recordingTimer = useRef<number | null>(null)
  const recordingStartedAt = useRef<number | null>(null)
  const recordingRequest = useRef(0)
  const audioContext = useRef<AudioContext | null>(null)
  const audioAnalyser = useRef<AnalyserNode | null>(null)
  const audioSource = useRef<MediaStreamAudioSourceNode | null>(null)
  const levelAnimationFrame = useRef<number | null>(null)
  const meterBars = useRef<Array<HTMLSpanElement | null>>([])
  const [mutation, setMutation] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<PrivateNote | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [pendingAudioDeletion, setPendingAudioDeletion] = useState(false)
  const [downloadTarget, setDownloadTarget] = useState<PrivateNote | null>(null)
  const [downloadLoading, setDownloadLoading] = useState(false)
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const [discardOpen, setDiscardOpen] = useState(false)
  const requestId = useRef(0)
  const detailRequestId = useRef(0)
  const formTrigger = useRef<HTMLElement | null>(null)
  const downloadTrigger = useRef<HTMLElement | null>(null)
  const downloadRequest = useRef(0)
  const baseline = useRef('')

  const listKey = useMemo(() => queryKey(context, 'private-notes:list', { page, pageSize: PAGE_SIZE, q: appliedQuery }), [context, page, appliedQuery])
  const formCustomerLabel = formCustomerId ? customerLabels[formCustomerId] ?? customerOptions.find(customer => customer.id === formCustomerId)?.legalName ?? 'Loading customer…' : ''

  const clearAudioPreview = () => {
    if (audioPreviewUrlRef.current) URL.revokeObjectURL(audioPreviewUrlRef.current)
    audioPreviewUrlRef.current = null
    setAudioPreviewUrl(null)
  }

  const setAudioPreview = (url: string) => {
    clearAudioPreview()
    audioPreviewUrlRef.current = url
    setAudioPreviewUrl(url)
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
    stream?.getTracks().forEach(track => {
      track.onended = null
      track.stop()
    })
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
    if (!AudioContextType) throw new Error('AudioContext is not available.')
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
        for (const sample of samples) {
          const centered = (sample - 128) / 128
          sum += centered * centered
        }
        const rms = Math.sqrt(sum / samples.length)
        const level = Math.min(1, Math.max(0, (rms - 0.015) / 0.22))
        meterBars.current.forEach((bar, index) => {
          if (!bar) return
          const wave = 0.55 + 0.45 * Math.sin((index + 1) * 1.7)
          const height = Math.max(4, Math.round(4 + level * wave * 24))
          bar.style.height = `${height}px`
        })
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

  const startRecording = async () => {
    if (recording || mutation || audioFile || selected?.audio) return
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') {
      setFormError('Audio recording is not supported by this browser. You can upload an audio file instead.')
      return
    }
    const captureRequest = ++recordingRequest.current
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true })
      if (captureRequest !== recordingRequest.current || !formOpen) {
        stream.getTracks().forEach(track => track.stop())
        return
      }
      const candidates = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4']
      const mimeType = candidates.find(type => typeof MediaRecorder.isTypeSupported !== 'function' || MediaRecorder.isTypeSupported(type))
      const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream)
      mediaStream.current = stream
      mediaRecorder.current = recorder
      const chunks: Blob[] = []
      recordingChunks.current = chunks
      setRecordingSeconds(0)
      recorder.ondataavailable = event => { if (event.data.size > 0) chunks.push(event.data) }
      recorder.onstop = () => {
        if (captureRequest !== recordingRequest.current) return
        const blob = new Blob(chunks, { type: recorder.mimeType || mimeType || 'audio/webm' })
        const extension = blob.type.includes('mp4') ? 'm4a' : 'webm'
        clearAudioPreview()
        const file = new File([blob], `recording.${extension}`, { type: blob.type })
        setAudioFile(file)
        setAudioPreview(URL.createObjectURL(blob))
        updateDirty(formText, formCustomerId, file)
      }
      try {
        startAudioMeter(stream)
      } catch {
        setFormError('Live microphone level is unavailable, but recording can continue.')
      }
      stream.getTracks().forEach(track => { track.onended = () => { if (captureRequest === recordingRequest.current) { setFormError('Microphone capture ended unexpectedly. The recording has been stopped.'); stopRecording() } } })
      recorder.start()
      setRecording(true)
      recordingStartedAt.current = Date.now()
      recordingTimer.current = window.setInterval(() => {
        const elapsed = Math.floor((Date.now() - (recordingStartedAt.current ?? Date.now())) / 1000)
        setRecordingSeconds(Math.min(600, elapsed))
        if (elapsed >= 600) stopRecording()
      }, 1000)
    } catch {
      if (captureRequest === recordingRequest.current) setFormError('Unable to start audio recording. Check microphone permissions and browser support.')
      stopTracks()
    }
  }

  useEffect(() => () => { recordingRequest.current += 1; stopRecording(); clearAudioPreview() }, [])

  const load = async (targetPage = page, targetQuery = query) => {
    const key = queryKey(context, 'private-notes:list', { page: targetPage, pageSize: PAGE_SIZE, q: targetQuery.trim() })
    const cached = serverStateCache.getState<PageResponse>(key)
    if (cached.data) {
      setItems(cached.data.items)
      setTotal(cached.data.total)
      setPage(cached.data.page)
      setLoading(false)
    } else setLoading(true)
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
      setItems(result.items)
      setTotal(result.total)
      setPage(result.page)
    } catch (reason) {
      if (currentRequest === requestId.current) setError(reason instanceof Error ? reason.message : 'Private notes could not be loaded.')
    } finally {
      if (currentRequest === requestId.current) setLoading(false)
    }
  }

  useEffect(() => {
    void load(page, appliedQuery)
    return () => { requestId.current += 1 }
  }, [listKey])

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setPage(1)
      setAppliedQuery(query.trim())
    }, SEARCH_DEBOUNCE_MS)
    return () => window.clearTimeout(timer)
  }, [query])

  useEffect(() => {
    if (!formOpen) return
    const key = queryKey(context, 'customers:private-note-search', { q: customerSearch.trim(), page: customerSearchPage, pageSize: 25, isActive: true })
    let cancelled = false
    setCustomerSearchLoading(true)
    setCustomerSearchError(null)
    void serverStateCache.ensure(key, async signal => {
      const params = new URLSearchParams({ page: String(customerSearchPage), pageSize: '25', isActive: 'true' })
      if (customerSearch.trim()) params.set('q', customerSearch.trim())
      const response = await fetch('/api/v1/customers?' + params.toString(), { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
      return await response.json() as CustomerPageResponse
    }).then(result => {
      if (cancelled || !result) return
      setCustomerSearchTotal(result.total)
      setCustomerLabels(labels => ({ ...labels, ...Object.fromEntries(result.items.map(item => [item.id, item.legalName])) }))
      setCustomerOptions(current => {
        const merged = customerSearchPage === 1 ? result.items : [...current, ...result.items]
        const unique = new Map(merged.map(item => [item.id, item]))
        return [...unique.values()]
      })
    }).catch(reason => {
      if (!cancelled) setCustomerSearchError(reason instanceof Error ? reason.message : 'Customers could not be loaded.')
    }).finally(() => { if (!cancelled) setCustomerSearchLoading(false) })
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
      }).then(customer => {
        if (!cancelled && customer) setCustomerLabels(labels => ({ ...labels, [customerId]: customer.legalName }))
      }).catch(() => undefined)
    }
    return () => { cancelled = true }
  }, [context, items, customerLabels, readProblem])

  useEffect(() => {
    const editing = formOpen && formDirty
    onEditingChange(editing)
    onOperationPendingChange(mutation)
    onCreationLockChange(formOpen && formMode === 'create')
    return () => { onEditingChange(false); onOperationPendingChange(false); onCreationLockChange(false) }
  }, [formOpen, formMode, formDirty, mutation, onEditingChange, onOperationPendingChange, onCreationLockChange])

  const openCreate = (trigger: HTMLElement) => {
    if (mutation) return
    recordingRequest.current += 1
    detailRequestId.current += 1
    formTrigger.current = trigger
    setFormMode('create')
    setSelected(null)
    setEtag(null)
    setFormText('')
    setFormCustomerId('')
    clearAudioPreview()
    setAudioFile(null)
    setPendingAudioDeletion(false)
    setRecordingSeconds(0)
    setCustomerSearch('')
    setCustomerSearchPage(1)
    setCustomerOptions([])
    setCustomerSearchTotal(0)
    baseline.current = JSON.stringify({ text: '', customerId: '', audio: false })
    setFormDirty(false)
    setFormError(null)
    setFormOpen(true)
  }

  const openEdit = async (note: PrivateNote, trigger: HTMLElement) => {
    if (mutation) return
    recordingRequest.current += 1
    const currentDetailRequest = ++detailRequestId.current
    formTrigger.current = trigger
    setFormMode('edit')
    setSelected(note)
    setFormText(note.text ?? '')
    setFormCustomerId(note.customerId ?? '')
    clearAudioPreview()
    setAudioFile(null)
    setPendingAudioDeletion(false)
    setRecordingSeconds(0)
    setCustomerSearch('')
    setCustomerSearchPage(1)
    setCustomerOptions([])
    setCustomerSearchTotal(0)
    setFormError(null)
    setFormDirty(false)
    setFormOpen(true)
    try {
      const key = queryKey(context, 'private-notes:detail', { id: note.id })
      const detail = await serverStateCache.ensure(key, async signal => {
        const response = await fetch('/api/v1/private-notes/' + note.id, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return { note: await response.json() as PrivateNote, etag: response.headers.get('ETag') }
      })
      if (detail && currentDetailRequest === detailRequestId.current) {
        setSelected(detail.note)
        setFormText(detail.note.text ?? '')
        setFormCustomerId(detail.note.customerId ?? '')
        setEtag(detail.etag)
        if (detail.note.customerId && !customerLabels[detail.note.customerId]) {
          const customerId = detail.note.customerId
          const customerKey = queryKey(context, 'customer:private-note-reference', { id: customerId })
          void serverStateCache.ensure(customerKey, async signal => {
            const response = await fetch('/api/v1/customers/' + customerId, { credentials: 'include', cache: 'no-store', signal })
            if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
            return await response.json() as CustomerOption
          }).then(customer => { if (customer && currentDetailRequest === detailRequestId.current) setCustomerLabels(labels => ({ ...labels, [customerId]: customer.legalName })) }).catch(() => undefined)
        }
        baseline.current = JSON.stringify({ text: detail.note.text ?? '', customerId: detail.note.customerId ?? '', audio: Boolean(detail.note.audio) })
      }
    } catch (reason) {
      if (currentDetailRequest === detailRequestId.current) {
        setFormError(reason instanceof Error ? reason.message : 'Private note could not be loaded.')
      }
    }
  }

  const closeForm = () => {
    if (mutation) return
    if (formDirty) { setDiscardOpen(true); return }
    finishCloseForm()
  }

  const openDownload = (note: PrivateNote, trigger: HTMLElement) => {
    if (!note.audio || downloadLoading) return
    downloadTrigger.current = trigger
    setDownloadError(null)
    setDownloadTarget(note)
  }

  const closeDownload = () => {
    if (downloadLoading) return
    downloadRequest.current += 1
    setDownloadTarget(null)
    setDownloadError(null)
  }

  const downloadAudio = async (format: 'original' | 'mp3') => {
    const target = downloadTarget
    if (!target?.audio || downloadLoading) return
    const request = ++downloadRequest.current
    setDownloadLoading(true)
    setDownloadError(null)
    try {
      const response = await fetch(`/api/v1/private-notes/${target.id}/audio?format=${format}`, { credentials: 'include' })
      if (!response.ok) throw new Error(await readProblem(response))
      const blob = await response.blob()
      if (request !== downloadRequest.current) return
      const url = URL.createObjectURL(blob)
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = audioDownloadName(target.id, target.audio.contentType, format)
      document.body.append(anchor)
      anchor.click()
      anchor.remove()
      window.setTimeout(() => URL.revokeObjectURL(url), 0)
      setDownloadTarget(null)
    } catch (reason) {
      if (request === downloadRequest.current) setDownloadError(reason instanceof Error ? reason.message : 'Audio could not be downloaded.')
    } finally {
      if (request === downloadRequest.current) setDownloadLoading(false)
    }
  }

  const finishCloseForm = () => {
    recordingRequest.current += 1
    if (recording) stopRecording()
    clearAudioPreview()
    setAudioFile(null)
    if (audioInputRef.current) audioInputRef.current.value = ''
    detailRequestId.current += 1
    setFormOpen(false)
    setSelected(null)
    setEtag(null)
    setFormDirty(false)
    setFormError(null)
    setPendingAudioDeletion(false)
    formTrigger.current?.focus()
  }

  const updateDirty = (text: string, customerId: string, file = audioFile, removeAudio = pendingAudioDeletion) => setFormDirty(JSON.stringify({ text, customerId, audio: Boolean(file) || (Boolean(selected?.audio) && !removeAudio) }) !== baseline.current)

  const selectAudioFile = (file: File | null, input: HTMLInputElement) => {
    if (audioFile || selected?.audio || recording || mutation) {
      input.value = ''
      return
    }
    if (!file) {
      input.value = ''
      return
    }
    if (file.size > MAX_AUDIO_BYTES) {
      input.value = ''
      setFormError('Audio must not exceed 25 MiB.')
      return
    }
    if (!AUDIO_EXTENSIONS.test(file.name)) {
      input.value = ''
      setFormError('Unsupported audio format. Choose an MP3, WAV, M4A or WebM (.webm or .weba) file.')
      return
    }
    clearAudioPreview()
    setFormError(null)
    setAudioFile(file)
    setAudioPreview(URL.createObjectURL(file))
    updateDirty(formText, formCustomerId, file)
  }

  const discardPendingAudio = () => {
    clearAudioPreview()
    setAudioFile(null)
    if (audioInputRef.current) audioInputRef.current.value = ''
    updateDirty(formText, formCustomerId, null)
  }

  const getCsrf = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error('Unable to obtain a CSRF token.')
    return (await response.json() as { token: string }).token
  }

  const save = async (event: FormEvent) => {
    event.preventDefault()
    if (mutation || (formMode === 'edit' && (!selected || !etag))) return
    if (formMode === 'edit' && selected?.audio && audioFile) {
      setFormError('Delete the existing audio before adding another audio.')
      return
    }
    if (!formText.trim() && !audioFile && !(formMode === 'edit' && selected?.audio && !pendingAudioDeletion)) { setFormError('Text or audio is required.'); return }
    setMutation(true)
    setFormError(null)
    try {
      const csrf = await getCsrf()
      let response: Response
      if (formMode === 'create') {
        const body = new FormData()
        if (formText.trim()) body.set('text', formText)
        if (formCustomerId) body.set('customerId', formCustomerId)
        if (audioFile) body.set('audio', audioFile, audioFile.name)
        response = await fetch('/api/v1/private-notes', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': crypto.randomUUID() + crypto.randomUUID() }, body })
      } else {
        const patch: Record<string, unknown> = { text: formText, customerId: formCustomerId || null }
        if (pendingAudioDeletion) patch.removeAudio = true
        response = await fetch('/api/v1/private-notes/' + selected!.id, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf, 'If-Match': etag! }, body: JSON.stringify(patch) })
      }
      if (!response.ok) { setFormError(await readProblem(response)); return }
      let next = await response.json() as PrivateNote
      const patchEtag = response.headers.get('ETag') ?? etag
      if (formMode === 'edit' && patchEtag) setEtag(patchEtag)
      if (formMode === 'edit' && audioFile && !selected?.audio) {
        const audioBody = new FormData()
        audioBody.set('audio', audioFile, audioFile.name)
        const audioResponse = await fetch('/api/v1/private-notes/' + selected!.id + '/audio', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'If-Match': response.headers.get('ETag') ?? etag!, 'Idempotency-Key': crypto.randomUUID() + crypto.randomUUID() }, body: audioBody })
        if (!audioResponse.ok) { setFormError(await readProblem(audioResponse)); return }
        next = await audioResponse.json() as PrivateNote
        response = audioResponse
      }
      if (next.customerId && formCustomerLabel && !formCustomerLabel.startsWith('Loading ')) setCustomerLabels(labels => ({ ...labels, [next.customerId!]: formCustomerLabel }))
      setFormOpen(false)
      setFormDirty(false)
      setSelected(null)
      setEtag(null)
      setPendingAudioDeletion(false)
      clearAudioPreview()
      setAudioFile(null)
      if (formMode === 'edit') serverStateCache.set(queryKey(context, 'private-notes:detail', { id: next.id }), { note: next, etag: response.headers.get('ETag') })
      serverStateCache.invalidate(queryKey(context, 'private-notes:list'))
      await load(page, query)
    } catch (reason) {
      setFormError(reason instanceof Error ? reason.message : 'Private note could not be saved.')
    } finally { setMutation(false) }
  }

  const markAudioForDeletion = () => {
    if (!selected?.audio || mutation || pendingAudioDeletion) return
    setPendingAudioDeletion(true)
    updateDirty(formText, formCustomerId, audioFile, true)
  }

  const undoAudioDeletion = () => {
    if (!selected?.audio || mutation || !pendingAudioDeletion) return
    setPendingAudioDeletion(false)
    updateDirty(formText, formCustomerId, audioFile, false)
  }

  const remove = async () => {
    if (!deleteTarget || mutation) return
    setMutation(true)
    setDeleteError(null)
    try {
      const key = queryKey(context, 'private-notes:detail', { id: deleteTarget.id })
      const detail = await serverStateCache.ensure(key, async signal => {
        const response = await fetch('/api/v1/private-notes/' + deleteTarget.id, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return { note: await response.json() as PrivateNote, etag: response.headers.get('ETag') }
      })
      if (!detail?.etag) { setDeleteError('The note version could not be verified.'); return }
      const response = await fetch('/api/v1/private-notes/' + deleteTarget.id, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': await getCsrf(), 'If-Match': detail.etag } })
      if (!response.ok) { setDeleteError(await readProblem(response)); return }
      setDeleteTarget(null)
      serverStateCache.invalidate(key)
      serverStateCache.invalidate(queryKey(context, 'private-notes:list'))
      await load(page, query)
    } catch (reason) {
      setDeleteError(reason instanceof Error ? reason.message : 'Private note could not be deleted.')
    } finally { setMutation(false) }
  }

  const pageCount = Math.max(1, Math.ceil(total / PAGE_SIZE))
  const canAddAudio = !audioFile && !selected?.audio && !recording && !mutation
  return <section className="page-section private-notes-page" aria-labelledby="private-notes-title">
    <div className="page-header"><div><p className="eyebrow">Workspace</p><h2 id="private-notes-title">Private Notes</h2><p className="page-description">Notes visible only to you.</p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={mutation || formOpen}>New private note</button></div>
    <div className="customer-filters"><label>Search private notes<input aria-label="Search private notes" value={query} maxLength={100} disabled={formOpen || mutation} onChange={event => setQuery(event.target.value)} /></label></div>
    {error && <p role="alert" className="feedback error-feedback">{error}</p>}
    {loading && <p role="status">Loading private notes…</p>}
    {!loading && items.length === 0 && <p role="status" className="empty-state">No private notes found.</p>}
    {!loading && items.length > 0 && <ul className="record-list private-note-list">{items.map(note => <li className="record-card private-note-card" key={note.id}><p>{note.text}</p>{note.customerId && <small>Customer: {customerLabels[note.customerId] ?? 'Loading customer…'}</small>}{note.audio && <div className="private-note-audio"><audio controls preload="none" src={`/api/v1/private-notes/${note.id}/audio`} aria-label="Private note audio" /><small>{Math.round(note.audio.durationSeconds)}s · {Math.round(note.audio.byteLength / 1024)} KiB</small><button type="button" className="secondary-button" onClick={event => openDownload(note, event.currentTarget)} disabled={mutation || formOpen}>Download audio</button></div>}<small>{new Date(note.createdAtUtc).toLocaleString()}</small><div className="record-actions"><button type="button" onClick={event => void openEdit(note, event.currentTarget)} disabled={mutation || formOpen}>Edit note</button><button type="button" className="danger-action" onClick={() => { setDeleteError(null); setDeleteTarget(note) }} disabled={mutation || formOpen}>Delete note</button></div></li>)}</ul>}
    {!loading && items.length > 0 && <div className="list-footer"><span>{total} note{total === 1 ? '' : 's'}</span>{pageCount > 1 && <nav className="pagination" aria-label="Private notes pagination"><button type="button" disabled={page <= 1 || mutation} onClick={() => { setPage(value => value - 1); void load(page - 1, query) }}>Previous</button><span>Page {page} of {pageCount}</span><button type="button" disabled={page >= pageCount || mutation} onClick={() => { setPage(value => value + 1); void load(page + 1, query) }}>Next</button></nav>}</div>}
    <EntityFormDialog open={formOpen} size="lg" className="private-note-dialog" title={formMode === 'create' ? 'New private note' : 'Edit private note'} description="Private notes are visible only to their owner." isSubmitting={mutation} returnFocus={formTrigger.current} onRequestClose={closeForm}>
      <form className="customer-form private-note-form" onSubmit={save}><fieldset disabled={mutation}><SearchableSelect label="Customer (optional)" ariaLabel="Private note customer" value={formCustomerId} selectedOption={formCustomerId ? { value: formCustomerId, label: customerLabels[formCustomerId] ?? 'Loading customer…' } : undefined} options={[{ value: '', label: 'No customer' }, ...customerOptions.map(customer => ({ value: customer.id, label: customer.legalName } as SearchableSelectOption))]} loading={customerSearchLoading} error={customerSearchError} placeholder="Search customers" emptyLabel="No matching customers." onQueryChange={value => { setCustomerSearch(value); setCustomerSearchPage(1) }} onLoadMore={() => setCustomerSearchPage(value => value + 1)} hasMore={customerOptions.length < customerSearchTotal} onChange={value => { setFormCustomerId(value); updateDirty(formText, value) }} /><label>Text<textarea aria-label="Private note text" value={formText} maxLength={20_000} onChange={event => { setFormText(event.target.value); updateDirty(event.target.value, formCustomerId) }} autoFocus /></label>{selected?.audio && <div className="private-note-audio-controls"><audio controls preload="none" src={`/api/v1/private-notes/${selected.id}/audio`} aria-label="Saved private note audio" /><button type="button" className="secondary-button" onClick={event => openDownload(selected, event.currentTarget)} disabled={mutation}>Download audio</button>{pendingAudioDeletion ? <><button type="button" className="secondary-button" onClick={undoAudioDeletion}>Undo removal</button><p role="status" className="feedback">Audio will be deleted when you save.</p></> : <button type="button" className="secondary-button" onClick={markAudioForDeletion}>Delete audio</button>}</div>}<div className="private-note-audio-controls"><label>Upload audio<input ref={audioInputRef} aria-label="Upload private note audio" type="file" accept="audio/mpeg,audio/wav,audio/x-wav,audio/mp4,audio/webm,.webm,.weba" disabled={!canAddAudio} onChange={event => selectAudioFile(event.target.files?.[0] ?? null, event.currentTarget)} /></label><div className="record-actions"><button type="button" onClick={() => void startRecording()} disabled={!canAddAudio}>Start recording</button>{recording && <button type="button" onClick={stopRecording}>Stop recording</button>} {recording && <div className="recording-status" role="status" aria-label={`Recording, ${recordingSeconds} seconds elapsed`}><span className="recording-led" aria-hidden="true" /><strong>Recording</strong><span>{formatRecordingTime(recordingSeconds)} / 10:00</span><span className="recording-level-meter" aria-hidden="true">{Array.from({ length: RECORDING_BAR_COUNT }, (_, index) => <span className="recording-level-bar" key={index} ref={bar => { meterBars.current[index] = bar }} />)}</span></div>}</div>{audioPreviewUrl && <audio controls src={audioPreviewUrl} aria-label="Audio preview" />}{audioFile && <button type="button" className="secondary-button" onClick={discardPendingAudio}>Discard audio</button>}</div></fieldset>{formError && <p role="alert" className="feedback error-feedback">{formError}</p>}<div className="record-actions"><button type="submit" disabled={mutation}>{mutation ? 'Saving…' : 'Save note'}</button><button type="button" className="secondary-button" onClick={closeForm} disabled={mutation}>Cancel</button></div></form>
    </EntityFormDialog>
    <EntityFormDialog open={downloadTarget !== null} size="sm" className="audio-download-dialog" title="Download audio" description={downloadTarget?.audio ? `Original format: ${downloadTarget.audio.contentType}` : undefined} isSubmitting={downloadLoading} returnFocus={downloadTrigger.current} onRequestClose={closeDownload}>
      {downloadTarget?.audio && <div className="audio-download-options"><button type="button" onClick={() => void downloadAudio('original')} disabled={downloadLoading}>Original audio</button><p>Download the original recording without conversion.</p><button type="button" onClick={() => void downloadAudio('mp3')} disabled={downloadLoading}>{downloadLoading ? 'Converting to MP3…' : 'MP3'}</button><p>Download a converted MP3 for wider compatibility.</p>{downloadError && <p role="alert" className="feedback error-feedback">{downloadError}</p>}<div className="record-actions"><button type="button" className="secondary-button" onClick={closeDownload} disabled={downloadLoading}>Cancel</button></div></div>}
    </EntityFormDialog>
    {deleteTarget && <ConfirmationDialog title="Delete private note?" description="This permanently deletes the private note." confirmLabel="Delete note" confirmClassName="danger-action" error={deleteError} isSubmitting={mutation} onCancel={() => { if (!mutation) setDeleteTarget(null) }} onConfirm={() => void remove()} />}
    {discardOpen && <ConfirmationDialog title="Discard unsaved private note changes?" description="Finish editing the private note to continue." confirmLabel="Discard changes" onCancel={() => setDiscardOpen(false)} onConfirm={() => { setDiscardOpen(false); finishCloseForm() }} />}
  </section>
}

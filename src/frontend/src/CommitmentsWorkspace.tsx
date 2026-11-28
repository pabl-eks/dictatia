import { FormEvent, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useSelectedRecordFocus } from './assistantNavigation'
import { isRecordId } from './activityNavigation'
import { ConfirmationDialog } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { ReferenceLabel, referenceOption } from './ReferenceLabel'
import { SearchableSelect, type SearchableSelectOption } from './SearchableSelect'
import type { Commitment } from './Commitments'
import { cacheContextKey, isAccessFailure, queryKey as buildCacheKey, serverStateCache, ServerQueryError } from './serverStateCache'
import { localizedFailureMessage, PageCount, Phrase, useLocalization } from './localization'

type ActiveUser = { id: string; displayName: string; email: string }
type CustomerOption = { id: string; legalName: string; tradeName: string | null }
type ActivityOption = { id: string; title: string; customerId: string }
type CommitmentReferenceLabels = { customer?: string | null; activity?: string | null }
export type CommitmentCustomerContext = { id: string; label: string }
type Filters = {
  status: string
  category: string
  assignedUserId: string
  customerId: string
  activityId: string
  dueDateFrom: string
  dueDateTo: string
  withoutDueDate: boolean
}
type Draft = {
  description: string
  category: Commitment['category']
  assignedUserId: string
  dueDate: string
  customerId: string
  activityId: string
}
type ListResponse = { items?: Commitment[]; page?: number; pageSize?: number; total?: number }
type ActivityListResponse = { items?: ActivityOption[]; nextCursor?: string | null; hasMore?: boolean }

const PAGE_SIZE = 10
const CATEGORY_OPTIONS: SearchableSelectOption[] = [
  { value: '', label: 'All categories' },
  { value: 'TASK', label: 'Task' },
  { value: 'FOLLOW_UP', label: 'Follow-up' },
  { value: 'DELIVERABLE', label: 'Deliverable' },
  { value: 'OTHER', label: 'Other' },
]
const STATUS_OPTIONS: SearchableSelectOption[] = [
  { value: '', label: 'All statuses' },
  { value: 'OPEN', label: 'Open' },
  { value: 'COMPLETED', label: 'Completed' },
  { value: 'CANCELLED', label: 'Cancelled' },
]
const EMPTY_FILTERS: Filters = { status: '', category: '', assignedUserId: '', customerId: '', activityId: '', dueDateFrom: '', dueDateTo: '', withoutDueDate: false }

function emptyDraft(userId: string): Draft {
  return { description: '', category: 'TASK', assignedUserId: userId, dueDate: '', customerId: '', activityId: '' }
}

function displayCustomer(value: CustomerOption | undefined) {
  return value ? `${value.legalName}${value.tradeName ? ` (${value.tradeName})` : ''}` : undefined
}

function statusLabel(status: Commitment['status']) {
  return status === 'COMPLETED' ? 'Completed' : status === 'CANCELLED' ? 'Cancelled' : 'Open'
}

function categoryLabel(category: Commitment['category']) {
  return CATEGORY_OPTIONS.find(option => option.value === category)?.label ?? category
}

function localCalendarDate() {
  const now = new Date()
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`
}

export function commitmentIsOverdue(commitment: Pick<Commitment, 'status' | 'dueDate'>, today = localCalendarDate()) {
  return commitment.status === 'OPEN' && Boolean(commitment.dueDate) && (commitment.dueDate as string) < today
}

function commitmentError(response: Response, fallback: string) {
  if (response.status === 412) return 'This commitment changed on the server. Reload it before saving.'
  if (response.status === 428) return 'A current commitment version is required before saving.'
  if (response.status === 401) return 'Your session has expired. Sign in again to continue.'
  if (response.status === 403) return 'You are not authorized to modify commitments.'
  if (response.status === 404) return 'The commitment or selected reference is no longer available.'
  if (response.status === 409) return 'The commitment conflicts with its current references or state.'
  if (response.status === 429) return 'Too many requests. Please try again later.'
  return fallback
}

async function searchPaged<T>(path: string, query: string, signal: AbortSignal, unavailableMessage: string) {
  const params = new URLSearchParams({ page: '1', pageSize: '25' })
  if (query.trim()) params.set('q', query.trim())
  const response = await fetch(`${path}${path.includes('?') ? '&' : '?'}${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
  if (!response.ok) throw new ServerQueryError(response.status, unavailableMessage)
  const result = await response.json() as { items?: T[] }
  return result.items ?? []
}

function CommitmentForm({
  open,
  editing,
  draft,
  initialDraft,
  assignedUsers,
  customers,
  activities,
  customerLoading,
  customerReferenceLoading,
  customerError,
  activityLoading,
  activityReferenceLoading,
  activityError,
  activityDisabled,
  customerContext,
  onSearchActivities,
  onLoadMoreActivities,
  activitiesHaveMore,
  formError,
  submitting,
  onDraftChange,
  onSearchCustomers,
  onSearchUsers,
  onDirtyChange,
  onCustomerChange,
  onActivityChange,
  onSubmit,
  onCancel,
  onRequestClose,
  returnFocus,
}: {
  open: boolean
  editing: Commitment | null
  draft: Draft
  initialDraft: Draft
  assignedUsers: ActiveUser[]
  customers: CustomerOption[]
  activities: ActivityOption[]
  customerLoading: boolean
  customerReferenceLoading: boolean
  customerError: string | null
  activityLoading: boolean
  activityReferenceLoading: boolean
  activityError: string | null
  activityDisabled: boolean
  customerContext?: CommitmentCustomerContext
  onSearchActivities: (query: string) => void
  onLoadMoreActivities: () => void
  activitiesHaveMore: boolean
  formError: string | null
  submitting: boolean
  onDraftChange: <K extends keyof Draft>(key: K, value: Draft[K]) => void
  onSearchCustomers: (query: string) => void
  onSearchUsers: (query: string) => void
  onDirtyChange: (dirty: boolean) => void
  onCustomerChange: (value: string) => void
  onActivityChange: (value: string) => void
  onSubmit: (event: FormEvent<HTMLFormElement>) => void
  onCancel: () => void
  onRequestClose: () => void
  returnFocus: HTMLElement | null
}) {
  const { t, phrase } = useLocalization()
  const customer = customers.find(item => item.id === draft.customerId)
  const activity = activities.find(item => item.id === draft.activityId)
  const dirty = JSON.stringify(draft) !== JSON.stringify(initialDraft)
  useEffect(() => { onDirtyChange(open && dirty) }, [dirty, onDirtyChange, open])
  const translatedCategoryOptions = CATEGORY_OPTIONS.filter(option => option.value).map(option => ({ ...option, label: t(option.value === 'FOLLOW_UP' ? 'commitment.category.followUp' : option.value === 'DELIVERABLE' ? 'commitment.category.deliverable' : option.value === 'OTHER' ? 'commitment.category.other' : 'commitment.category.task') }))
  return <EntityFormDialog open={open} size="lg" className="commitment-form-dialog" title={t(editing ? 'commitment.dialog.editTitle' : 'commitment.dialog.newTitle')} description={t('commitment.dialog.sharedDescription')} isSubmitting={submitting} returnFocus={returnFocus} onRequestClose={onRequestClose}>
    {open && <form className="customer-form commitment-form workspace-commitment-form" onSubmit={onSubmit}>
      <fieldset><legend>{t(editing ? 'commitment.dialog.editDetails' : 'commitment.dialog.newDetails')}</legend>
        <label><Phrase source={"Description *"} /><textarea required maxLength={2000} data-dialog-autofocus value={draft.description} onChange={event => onDraftChange('description', event.target.value)} /></label>
        <div className="form-grid">
          <SearchableSelect label={t('commitment.dialog.categoryRequired')} value={draft.category} options={translatedCategoryOptions} onChange={value => onDraftChange('category', value as Commitment['category'])} disabled={Boolean(editing && editing.status !== 'OPEN') || submitting} />
          <SearchableSelect label={t('commitment.dialog.assignedUserRequired')} value={draft.assignedUserId} selectedOption={draft.assignedUserId && !assignedUsers.some(user => user.id === draft.assignedUserId) ? { value: draft.assignedUserId, label: editing?.assignedUserDisplayName ?? phrase('Unknown user') } : undefined} options={assignedUsers.map(user => ({ value: user.id, label: user.displayName || user.email || phrase('Unknown user') }))} onQueryChange={onSearchUsers} onChange={value => onDraftChange('assignedUserId', value)} disabled={Boolean(editing && editing.status !== 'OPEN') || submitting} />
          <label><Phrase source={"Due date"} /><input type="date" value={draft.dueDate} onChange={event => onDraftChange('dueDate', event.target.value)} disabled={Boolean(editing && editing.status !== 'OPEN') || submitting} /></label>
        </div>
        <div className="form-grid commitment-reference-grid">
          {customerContext ? <label><Phrase source={"Customer"} /><input value={customerContext.label} readOnly aria-readonly="true" /></label> : <SearchableSelect label={t('customer.customer')} value={draft.customerId} selectedOption={referenceOption(draft.customerId, displayCustomer(customer), customerLoading || customerReferenceLoading, phrase('Loading customer…'), t('commitment.dialog.unavailableCustomer'))} options={[{ value: '', label: t('commitment.dialog.noCustomer') }, ...customers.map(item => ({ value: item.id, label: displayCustomer(item) ?? t('commitment.dialog.unavailableCustomer') }))]} loading={customerLoading} error={customerError} placeholder={phrase('Search customers')} emptyLabel={phrase('No matching customers.')} onQueryChange={onSearchCustomers} onChange={onCustomerChange} disabled={Boolean(editing) || submitting} />}
          <SearchableSelect label={t('calendar.activityTitle')} value={draft.activityId} selectedOption={referenceOption(draft.activityId, activity?.title, activityLoading || activityReferenceLoading, phrase('Loading activity…'), t('commitment.dialog.unavailableActivity'))} options={[...(activityDisabled ? [] : [{ value: '', label: t('commitment.dialog.noActivity') }]), ...activities.map(item => ({ value: item.id, label: item.title || t('commitment.dialog.unavailableActivity') }))]} loading={activityLoading} error={activityError} placeholder={activityDisabled ? t('commitment.dialog.selectCustomerFirst') : t('commitment.dialog.searchActivities')} emptyLabel={t('commitment.dialog.noActivitiesForCustomer')} onQueryChange={onSearchActivities} onLoadMore={onLoadMoreActivities} hasMore={activitiesHaveMore} onChange={onActivityChange} disabled={activityDisabled || Boolean(editing) || submitting} />
        </div>
        {editing && <p className="field-hint"><Phrase source={"Customer and Activity references are immutable after creation."} /></p>}
      </fieldset>
      {formError && <p role="alert" className="feedback error-feedback">{formError}</p>}
      <div className="record-actions"><button type="submit" disabled={submitting || (editing?.status !== undefined && editing.status !== 'OPEN')}>{submitting ? phrase('Saving...') : phrase('Save commitment')}</button><button type="button" className="secondary-button" disabled={submitting} onClick={onCancel}><Phrase source={"Cancel"} /></button></div>
      {dirty && <span className="visually-hidden" aria-live="polite"><Phrase source={"Unsaved commitment changes"} /></span>}
    </form>}
  </EntityFormDialog>
}

export function CommitmentsWorkspace({
  currentUserId,
  role = 'MEMBER',
  readProblem,
  onEditingChange,
  onOperationPendingChange,
  navigate,
  customerContext,
  directCommitmentId,
  onDismissCommitment,
}: {
  currentUserId: string
  role?: 'ADMIN' | 'MEMBER'
  readProblem: (response: Response) => Promise<string>
  onEditingChange: (editing: boolean) => void
  onOperationPendingChange: (pending: boolean) => void
  navigate: (path: string) => boolean
  customerContext?: CommitmentCustomerContext
  directCommitmentId?: string | null
  onDismissCommitment?: () => boolean
}) {
  const { t, phrase, formatDate, formatNumber } = useLocalization()
  const statusLabel = (status: Commitment['status']) => t(status === 'COMPLETED' ? 'commitment.status.completed' : status === 'CANCELLED' ? 'commitment.status.cancelled' : 'commitment.status.open')
  const categoryLabel = (category: Commitment['category']) => t(category === 'FOLLOW_UP' ? 'commitment.category.followUp' : category === 'DELIVERABLE' ? 'commitment.category.deliverable' : category === 'OTHER' ? 'commitment.category.other' : 'commitment.category.task')
  const translatedStatusOptions = STATUS_OPTIONS.map(option => ({ ...option, label: option.value ? statusLabel(option.value as Commitment['status']) : t('customer.allStatuses') }))
  const translatedCategoryOptions = CATEGORY_OPTIONS.map(option => ({ ...option, label: option.value ? categoryLabel(option.value as Commitment['category']) : phrase('All categories') }))
  const commitmentErrorMessage = (response: Response, fallback: string) => response.status === 412 ? t('error.conflict')
    : response.status === 428 ? t('error.preconditionRequired')
      : response.status === 401 ? t('error.sessionExpired')
        : response.status === 403 ? t('error.permissionDenied')
          : response.status === 404 ? t('error.notFound')
            : response.status === 409 ? t('error.conflict') : response.status === 429 ? t('error.rateLimited') : fallback
  const cacheContext = cacheContextKey(currentUserId, role)
  const [items, setItems] = useState<Commitment[]>([])
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(PAGE_SIZE)
  const [total, setTotal] = useState(0)
  const [filters, setFilters] = useState<Filters>(() => customerContext ? { ...EMPTY_FILTERS, customerId: customerContext.id } : EMPTY_FILTERS)
  const [selectedCommitment, setSelectedCommitment] = useState<Commitment | null>(null)
  const [selectionState, setSelectionState] = useState<'loading' | 'unavailable' | 'failed' | null>(null)
  const [selectionAttempt, setSelectionAttempt] = useState(0)
  const problemReader = useRef(readProblem)
  problemReader.current = readProblem
  const focusedCommitment = selectedCommitment?.id === directCommitmentId ? selectedCommitment : null
  const selectedHeading = useSelectedRecordFocus(focusedCommitment?.id)
  const displayedItems = useMemo(() => {
    const remaining = items.filter(item => item.id !== directCommitmentId)
    return focusedCommitment ? [focusedCommitment, ...remaining] : remaining
  }, [directCommitmentId, focusedCommitment, items])

  useEffect(() => {
    setSelectedCommitment(current => current?.id === directCommitmentId ? current : null)
    setSelectionState(null)
    if (directCommitmentId == null) return
    if (!isRecordId(directCommitmentId)) { setSelectionState('unavailable'); return }
    const controller = new AbortController()
    setSelectionState('loading')
    void fetch(`/api/v1/commitments/${directCommitmentId}`, {
      credentials: 'include', cache: 'no-store', signal: controller.signal,
    }).then(async response => {
      if (controller.signal.aborted) return
      if (!response.ok) {
        if (response.status === 401) await problemReader.current(response)
        if (!controller.signal.aborted) {
          setSelectedCommitment(null)
          setSelectionState([401, 403, 404].includes(response.status) ? 'unavailable' : 'failed')
        }
        return
      }
      const result = await response.json() as Commitment
      if (controller.signal.aborted) return
      if (result.id !== directCommitmentId) { setSelectedCommitment(null); setSelectionState('unavailable'); return }
      setSelectedCommitment(result)
      setSelectionState(null)
    }).catch(() => {
      if (!controller.signal.aborted) { setSelectedCommitment(null); setSelectionState('failed') }
    })
    return () => controller.abort()
  }, [directCommitmentId, selectionAttempt])

  const [loading, setLoading] = useState(false)
  const [refreshing, setRefreshing] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [customers, setCustomers] = useState<CustomerOption[]>([])
  const [activities, setActivities] = useState<ActivityOption[]>([])
  const [users, setUsers] = useState<ActiveUser[]>([])
  const [customerLoading, setCustomerLoading] = useState(false)
  const [customerReferenceLoading, setCustomerReferenceLoading] = useState(false)
  const [activityLoading, setActivityLoading] = useState(false)
  const [activityReferenceLoading, setActivityReferenceLoading] = useState(false)
  const [customerError, setCustomerError] = useState<string | null>(null)
  const [activityError, setActivityError] = useState<string | null>(null)
  const [labels, setLabels] = useState<Record<string, CommitmentReferenceLabels>>({})
  const labelsRef = useRef(labels)
  labelsRef.current = labels
  const labelsRequest = useRef(0)
  const [formOpen, setFormOpen] = useState(false)
  const [editing, setEditing] = useState<Commitment | null>(null)
  const [draft, setDraft] = useState<Draft>(() => ({ ...emptyDraft(currentUserId), customerId: customerContext?.id ?? '' }))
  const [baseline, setBaseline] = useState<Draft>(() => ({ ...emptyDraft(currentUserId), customerId: customerContext?.id ?? '' }))
  const [formError, setFormError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const [detailsId, setDetailsId] = useState<string | null>(null)
  const [transitionTarget, setTransitionTarget] = useState<{ commitment: Commitment; status: 'COMPLETED' | 'CANCELLED' } | null>(null)
  const [transitionError, setTransitionError] = useState<string | null>(null)
  const [transitionSubmitting, setTransitionSubmitting] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<Commitment | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [deleteSubmitting, setDeleteSubmitting] = useState(false)
  const [discardOpen, setDiscardOpen] = useState(false)
  const requestGeneration = useRef(0)
  const itemsRef = useRef<Commitment[]>([])
  const abortRef = useRef<AbortController | null>(null)
  const searchGeneration = useRef(0)
  const searchAbort = useRef<AbortController | null>(null)
  const userSearchGeneration = useRef(0)
  const userSearchAbort = useRef<AbortController | null>(null)
  const activitySearchGeneration = useRef(0)
  const activitySearchAbort = useRef<AbortController | null>(null)
  const activityCursors = useRef<{ upcoming: string | null; history: string | null }>({ upcoming: null, history: null })
  const activitySearchState = useRef<{ customerId: string; query: string }>({ customerId: '', query: '' })
  const formTrigger = useRef<HTMLElement | null>(null)
  const discardTrigger = useRef<HTMLElement | null>(null)
  const deleteTrigger = useRef<HTMLButtonElement | null>(null)
  const etags = useRef<Record<string, string>>({})
  const idempotency = useRef<{ key: string; fingerprint: string } | null>(null)

  const updateFilter = (key: keyof Filters, value: string | boolean) => {
    setFilters(current => {
      const next = { ...current, [key]: value }
      if (key === 'withoutDueDate' && value === true) { next.dueDateFrom = ''; next.dueDateTo = '' }
      if ((key === 'dueDateFrom' || key === 'dueDateTo') && value) next.withoutDueDate = false
      return next
    })
    setPage(1)
  }

  const loadPage = useCallback(async (targetPage: number) => {
    abortRef.current?.abort()
    const controller = new AbortController()
    abortRef.current = controller
    const request = ++requestGeneration.current
    const params = new URLSearchParams({ page: String(targetPage), pageSize: String(PAGE_SIZE) })
    Object.entries(filters).forEach(([key, value]) => { if (value !== '' && value !== false) params.set(key, String(value)) })
    if (filters.withoutDueDate) { params.delete('dueDateFrom'); params.delete('dueDateTo') }
    const key = buildCacheKey(cacheContext, 'commitments:list', { page: targetPage, pageSize: PAGE_SIZE, ...filters })
    const cached = serverStateCache.getState<{ items: Commitment[]; page: number; pageSize: number; total: number }>(key)
    if (cached.data) {
      setItems(cached.data.items); itemsRef.current = cached.data.items; setPage(cached.data.page); setPageSize(cached.data.pageSize); setTotal(cached.data.total)
      setLoading(cached.refreshing ? false : false); setRefreshing(cached.refreshing)
    } else {
      setLoading(itemsRef.current.length === 0)
      setRefreshing(itemsRef.current.length > 0)
    }
    setError(null)
    try {
      const result = await serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/commitments?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        const value = await response.json() as ListResponse
        const returnedSize = Math.max(1, value.pageSize ?? PAGE_SIZE)
        return { items: value.items ?? [], page: value.page ?? targetPage, pageSize: returnedSize, total: value.total ?? (value.items ?? []).length }
      }, { staleTimeMs: 20_000, signal: controller.signal })
      if (request !== requestGeneration.current || !result) return
      if (request !== requestGeneration.current) return
      const returnedSize = result.pageSize
      const returnedTotal = result.total
      const totalPages = Math.max(1, Math.ceil(returnedTotal / returnedSize))
      if (targetPage > totalPages) { setPage(totalPages); return }
      setItems(result.items)
      itemsRef.current = result.items
      setPage(result.page)
      setPageSize(returnedSize)
      setTotal(returnedTotal)
    } catch (reason) {
      if (isAccessFailure(reason)) { setItems([]); itemsRef.current = []; setTotal(0) }
      if (request === requestGeneration.current && !(reason instanceof DOMException && reason.name === 'AbortError')) setError(localizedFailureMessage(reason, t))
    } finally {
      if (request === requestGeneration.current) { setLoading(false); setRefreshing(false) }
    }
  }, [cacheContext, filters, readProblem])

  const fetchActivityPage = useCallback(async (section: 'upcoming' | 'history', customerId: string, query: string, cursor: string | null, signal: AbortSignal) => {
    const key = buildCacheKey(cacheContext, 'activities:search', { section, customerId, q: query.trim(), cursor: cursor ?? '', limit: 25 })
    return await serverStateCache.ensure(key, async requestSignal => {
      const params = new URLSearchParams({ section, limit: '25' })
      if (customerId) params.set('customerId', customerId)
      if (query.trim()) params.set('q', query.trim())
      if (cursor) params.set('cursor', cursor)
      const response = await fetch(`/api/v1/activities?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal: requestSignal })
      if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
      return await response.json() as ActivityListResponse
    }, { staleTimeMs: 15_000, signal })
  }, [cacheContext, t])

  const searchActivities = useCallback((query: string, customerIdOverride?: string) => {
    const request = ++activitySearchGeneration.current
    activitySearchAbort.current?.abort()
    const controller = new AbortController()
    activitySearchAbort.current = controller
    const customerId = customerIdOverride ?? customerContext?.id ?? draft.customerId
    activitySearchState.current = { customerId, query: query.trim() }
    activityCursors.current = { upcoming: null, history: null }
    setActivityLoading(true)
    setActivityError(null)
    void Promise.allSettled([
      fetchActivityPage('upcoming', customerId, query, null, controller.signal),
      fetchActivityPage('history', customerId, query, null, controller.signal),
    ]).then(results => {
      if (request !== activitySearchGeneration.current) return
      const values = results.flatMap(result => result.status === 'fulfilled' && result.value ? [result.value] : [])
      const unique = new Map(values.flatMap(value => value.items ?? []).map(item => [item.id, item]))
      setActivities([...unique.values()])
      activityCursors.current = {
        upcoming: results[0].status === 'fulfilled' ? results[0].value?.nextCursor ?? null : null,
        history: results[1].status === 'fulfilled' ? results[1].value?.nextCursor ?? null : null,
      }
      setActivityError(results.some(result => result.status === 'rejected') && values.length === 0 ? t('error.referenceOptionsUnavailable') : null)
    }).finally(() => { if (request === activitySearchGeneration.current) setActivityLoading(false) })
  }, [customerContext?.id, draft.customerId, fetchActivityPage, t])

  const loadMoreActivities = useCallback(() => {
    if (activityLoading) return
    const request = activitySearchGeneration.current
    const state = activitySearchState.current
    const cursors = activityCursors.current
    if (!cursors.upcoming && !cursors.history) return
    const controller = new AbortController()
    activitySearchAbort.current?.abort()
    activitySearchAbort.current = controller
    setActivityLoading(true)
    void Promise.allSettled([
      cursors.upcoming ? fetchActivityPage('upcoming', state.customerId, state.query, cursors.upcoming, controller.signal) : Promise.resolve(null),
      cursors.history ? fetchActivityPage('history', state.customerId, state.query, cursors.history, controller.signal) : Promise.resolve(null),
    ]).then(results => {
      if (request !== activitySearchGeneration.current) return
      const values = results.flatMap(result => result.status === 'fulfilled' && result.value ? [result.value] : [])
      setActivities(current => {
        const unique = new Map(current.map(item => [item.id, item]))
        values.flatMap(value => value.items ?? []).forEach(item => unique.set(item.id, item))
        return [...unique.values()]
      })
      activityCursors.current = {
        upcoming: results[0].status === 'fulfilled' ? results[0].value?.nextCursor ?? null : cursors.upcoming,
        history: results[1].status === 'fulfilled' ? results[1].value?.nextCursor ?? null : cursors.history,
      }
    }).finally(() => { if (request === activitySearchGeneration.current) setActivityLoading(false) })
  }, [activityLoading, fetchActivityPage])

  useEffect(() => { void loadPage(page) }, [filters, page, loadPage])
  useEffect(() => () => { requestGeneration.current += 1; abortRef.current?.abort(); searchAbort.current?.abort(); userSearchAbort.current?.abort(); activitySearchAbort.current?.abort(); onEditingChange(false); onOperationPendingChange(false) }, [onEditingChange, onOperationPendingChange])
  useEffect(() => { searchActivities('') }, [searchActivities])

  useEffect(() => {
    if (!formOpen || !draft.customerId || customers.some(item => item.id === draft.customerId)) { setCustomerReferenceLoading(false); return }
    let cancelled = false
    setCustomerReferenceLoading(true)
    const key = buildCacheKey(cacheContext, 'customer:detail', { id: draft.customerId })
    const cached = serverStateCache.getState<{ customer: CustomerOption; etag: string | null }>(key).data
    if (cached?.customer) setCustomers(current => current.some(item => item.id === cached.customer.id) ? current : [...current, cached.customer])
    void serverStateCache.ensure(key, async signal => {
      const response = await fetch(`/api/v1/customers/${draft.customerId}`, { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
      return { customer: await response.json() as CustomerOption, etag: response.headers.get('ETag') }
    }, { staleTimeMs: 30_000 })
      .then(value => value?.customer ?? null)
      .then(value => { if (!cancelled && value) setCustomers(current => current.some(item => item.id === value.id) ? current : [...current, value]) })
      .catch(reason => { if (isAccessFailure(reason)) setCustomers([]) })
      .finally(() => { if (!cancelled) setCustomerReferenceLoading(false) })
    return () => { cancelled = true }
  }, [cacheContext, customers, draft.customerId, formOpen, t])

  useEffect(() => {
    if (!formOpen || !draft.activityId || activities.some(item => item.id === draft.activityId) || !draft.customerId) { setActivityReferenceLoading(false); return }
    let cancelled = false
    setActivityReferenceLoading(true)
    const key = buildCacheKey(cacheContext, 'activity:detail', { id: draft.activityId, customerId: draft.customerId })
    const cached = serverStateCache.getState<{ id?: string; title?: string; customerId?: string }>(key).data
    if (cached?.id && cached.title) {
      const cachedId = cached.id
      const cachedTitle = cached.title
      setActivities(current => current.some(item => item.id === cachedId) ? current : [...current, { id: cachedId, title: cachedTitle, customerId: cached.customerId ?? draft.customerId }])
    }
    void serverStateCache.ensure(key, async signal => {
      const response = await fetch(`/api/v1/customers/${draft.customerId}/activities/${draft.activityId}`, { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
      return await response.json() as { id?: string; title?: string; customerId?: string }
    }, { staleTimeMs: 30_000 })
      .then(value => {
        if (!cancelled && value?.id && value.title) setActivities(current => current.some(item => item.id === value.id) ? current : [...current, { id: value.id as string, title: value.title as string, customerId: value.customerId ?? draft.customerId }])
      })
      .catch(reason => { if (isAccessFailure(reason)) setActivities([]) })
      .finally(() => { if (!cancelled) setActivityReferenceLoading(false) })
    return () => { cancelled = true }
  }, [activities, cacheContext, draft.activityId, draft.customerId, formOpen, t])

  useEffect(() => {
    let cancelled = false
    const key = buildCacheKey(cacheContext, 'users:active', { pageSize: 25 })
    const cached = serverStateCache.getState<{ items?: ActiveUser[] }>(key).data
    if (cached) setUsers(cached.items ?? [])
    void serverStateCache.ensure(key, async signal => {
      const response = await fetch('/api/v1/users/active?page=1&pageSize=25', { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
      return await response.json() as { items?: ActiveUser[] }
    }, { staleTimeMs: 30_000 })
      .then(value => { if (!cancelled && value) setUsers(value.items ?? []) })
      .catch(reason => { if (isAccessFailure(reason)) setUsers([]) })
    return () => { cancelled = true }
  }, [cacheContext, t])

  useEffect(() => {
    const requestId = ++labelsRequest.current
    if (displayedItems.length === 0) { setLabels({}); return }
    let cancelled = false
    const uniqueCustomers = [...new Set(displayedItems.flatMap(item => item.customerId ? [item.customerId] : []))]
    const uniqueActivities = [...new Set(displayedItems.flatMap(item => item.activityId ? [item.activityId] : []))]
    const known = labelsRef.current
    const customerIdsToLoad = uniqueCustomers.filter(id => !Object.prototype.hasOwnProperty.call(known[id] ?? {}, 'customer'))
    const activityIdsToLoad = uniqueActivities.filter(id => !Object.prototype.hasOwnProperty.call(known[id] ?? {}, 'activity'))
    const hasPendingReferences = customerIdsToLoad.length > 0 || activityIdsToLoad.length > 0
    if (!hasPendingReferences) return () => { cancelled = true }
    const applyLabel = (id: string, kind: 'customer' | 'activity', value: string | undefined) => {
      if (cancelled || labelsRequest.current !== requestId) return
      setLabels(current => ({ ...current, [id]: { ...current[id], [kind]: value ?? null } }))
    }
    customerIdsToLoad.forEach(id => {
      const key = buildCacheKey(cacheContext, 'customer:detail', { id })
      void serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/customers/${id}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
        const customer = await response.json() as CustomerOption
        return { customer, etag: response.headers.get('ETag') }
      }, { staleTimeMs: 30_000 })
        .then(result => result ? displayCustomer(result.customer) : undefined)
        .catch(reason => { if (isAccessFailure(reason)) applyLabel(id, 'customer', undefined); return undefined })
        .then(value => applyLabel(id, 'customer', value))
    })
    activityIdsToLoad.forEach(id => {
      const customerId = displayedItems.find(item => item.activityId === id)?.customerId
      if (!customerId) { applyLabel(id, 'activity', undefined); return }
      const key = buildCacheKey(cacheContext, 'activity:detail', { id, customerId })
      void serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/customers/${customerId}/activities/${id}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, t('error.referenceOptionsUnavailable'))
        return await response.json() as { id?: string; title?: string; customerId?: string }
      }, { staleTimeMs: 30_000 })
        .then(result => result?.title)
        .catch(reason => { if (isAccessFailure(reason)) applyLabel(id, 'activity', undefined); return undefined })
        .then(value => applyLabel(id, 'activity', value))
    })
    return () => { cancelled = true }
  }, [cacheContext, displayedItems, t])

  const searchCustomers = useCallback((query: string) => {
    const request = ++searchGeneration.current
    searchAbort.current?.abort()
    const controller = new AbortController()
    searchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'customers:search', { q: query.trim(), pageSize: 25, sort: 'legalName', direction: 'asc' })
    const cached = serverStateCache.getState<CustomerOption[]>(key)
    if (cached.data) { setCustomers(cached.data); setCustomerLoading(cached.refreshing) }
    else setCustomerLoading(true)
    setCustomerError(null)
    void serverStateCache.ensure(key, signal => searchPaged<CustomerOption>('/api/v1/customers?sort=legalName&direction=asc', query, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 15_000, signal: controller.signal }).then(value => { if (searchGeneration.current === request && value) setCustomers(value) }).catch(reason => { if (searchGeneration.current === request && !(reason instanceof DOMException && reason.name === 'AbortError')) { if (isAccessFailure(reason)) setCustomers([]); setCustomerError(localizedFailureMessage(reason, t)) } }).finally(() => { if (searchGeneration.current === request) setCustomerLoading(false) })
  }, [cacheContext])
  const searchUsers = useCallback((query: string) => {
    const request = ++userSearchGeneration.current
    userSearchAbort.current?.abort()
    const controller = new AbortController()
    userSearchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'users:search', { q: query.trim(), pageSize: 25 })
    const cached = serverStateCache.getState<ActiveUser[]>(key)
    if (cached.data) setUsers(cached.data)
    void serverStateCache.ensure(key, signal => searchPaged<ActiveUser>('/api/v1/users/active', query, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 15_000, signal: controller.signal }).then(value => { if (userSearchGeneration.current === request && value) setUsers(value) }).catch(reason => { if (isAccessFailure(reason)) setUsers([]) })
  }, [cacheContext])

  const openCreate = (trigger: HTMLElement) => {
    const next = { ...emptyDraft(currentUserId), customerId: customerContext?.id ?? '' }
    formTrigger.current = trigger; setEditing(null); setDraft(next); setBaseline(next); setFormError(null); idempotency.current = null; setFormOpen(true)
  }
  const openEdit = async (commitment: Commitment, trigger: HTMLElement) => {
    if (commitment.status !== 'OPEN') { setDetailsId(commitment.id); return }
    formTrigger.current = trigger; setFormError(null); setFormOpen(true); setSubmitting(true); onOperationPendingChange(true)
    try {
      const response = await fetch(`/api/v1/commitments/${commitment.id}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setFormOpen(false); onEditingChange(false); setError(await readProblem(response)); return }
      const detail = await response.json() as Commitment
      const etag = response.headers.get('ETag'); if (etag) etags.current[detail.id] = etag
      const next: Draft = { description: detail.description, category: detail.category, assignedUserId: detail.assignedUserId, dueDate: detail.dueDate ?? '', customerId: detail.customerId ?? '', activityId: detail.activityId ?? '' }
      setEditing(detail); setDraft(next); setBaseline(next)
    } catch (reason) { setFormOpen(false); onEditingChange(false); setError(localizedFailureMessage(reason, t)) }
    finally { setSubmitting(false); onOperationPendingChange(false) }
  }
  const closeForm = (force = false) => { if (submitting && !force) return; setDiscardOpen(false); setFormOpen(false); setEditing(null); setFormError(null); idempotency.current = null; onEditingChange(false) }
  const cancelForm = () => { if (submitting) return; if (JSON.stringify(draft) === JSON.stringify(baseline)) { closeForm(); return }; discardTrigger.current = document.activeElement instanceof HTMLElement ? document.activeElement : null; setDiscardOpen(true) }
  const updateDraft = <K extends keyof Draft>(key: K, value: Draft[K]) => setDraft(current => ({ ...current, [key]: value }))
  const onCustomerChange = (value: string) => {
    if (customerContext) return
    setDraft(current => ({ ...current, customerId: value, activityId: '' }))
    setActivities([])
    activitySearchGeneration.current += 1
    activitySearchAbort.current?.abort()
    activitySearchAbort.current = null
    activityCursors.current = { upcoming: null, history: null }
    setActivityLoading(false)
    setActivityError(null)
  }
  const onActivityChange = (value: string) => { const activity = activities.find(item => item.id === value); setDraft(current => ({ ...current, activityId: value, customerId: activity?.customerId || current.customerId })) }

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); setFormError(null)
    const description = draft.description.trim()
    if (!description || description.length > 2000) { setFormError(t('error.commitmentDescriptionRequired')); return }
    if (!draft.assignedUserId) { setFormError(t('error.commitmentAssignedUserRequired')); return }
    if (draft.activityId && draft.customerId && activities.find(item => item.id === draft.activityId)?.customerId && activities.find(item => item.id === draft.activityId)?.customerId !== draft.customerId) { setFormError(t('error.commitmentCustomerMismatch')); return }
    const body = { description, category: draft.category, assignedUserId: draft.assignedUserId, dueDate: draft.dueDate || null, ...(!editing ? { activityId: draft.activityId || null, customerId: draft.customerId || null } : {}) }
    const fingerprint = JSON.stringify(body)
    if (!editing && (!idempotency.current || idempotency.current.fingerprint !== fingerprint)) idempotency.current = { key: crypto.randomUUID(), fingerprint }
    setSubmitting(true); onOperationPendingChange(true)
    try {
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' }); if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const headers: Record<string, string> = { 'Content-Type': editing ? 'application/merge-patch+json' : 'application/json', 'X-CSRF-TOKEN': csrf.token }
      if (editing) headers['If-Match'] = etags.current[editing.id] ?? ''
      else headers['Idempotency-Key'] = idempotency.current?.key ?? crypto.randomUUID()
      const response = await fetch(editing ? `/api/v1/commitments/${editing.id}` : '/api/v1/commitments', { method: editing ? 'PATCH' : 'POST', credentials: 'include', headers, body: JSON.stringify(body), cache: 'no-store' })
      if (!response.ok) { setFormError(commitmentErrorMessage(response, await readProblem(response))); return }
      const etag = response.headers.get('ETag'); if (editing && etag) etags.current[editing.id] = etag
      serverStateCache.invalidate(buildCacheKey(cacheContext, 'commitments:list'))
      if (editing?.id === directCommitmentId) setSelectionAttempt(value => value + 1)
      closeForm(true); await loadPage(page)
    } catch (reason) { setFormError(localizedFailureMessage(reason, t)) }
    finally { setSubmitting(false); onOperationPendingChange(false) }
  }

  const confirmTransition = async () => {
    if (!transitionTarget) return
    setTransitionSubmitting(true); setTransitionError(null); onOperationPendingChange(true)
    try {
      const detailResponse = await fetch(`/api/v1/commitments/${transitionTarget.commitment.id}`, { credentials: 'include', cache: 'no-store' }); if (!detailResponse.ok) { setTransitionError(await readProblem(detailResponse)); return }
      const etag = detailResponse.headers.get('ETag'); if (!etag) { setTransitionError(t('error.preconditionRequired')); return }
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' }); if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const response = await fetch(`/api/v1/commitments/${transitionTarget.commitment.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf.token, 'If-Match': etag }, body: JSON.stringify({ status: transitionTarget.status }), cache: 'no-store' })
      if (!response.ok) { setTransitionError(commitmentErrorMessage(response, await readProblem(response))); return }
      serverStateCache.invalidate(buildCacheKey(cacheContext, 'commitments:list'))
      const status = transitionTarget.status
      setSelectedCommitment(current => current?.id === transitionTarget.commitment.id ? { ...current, status } : current)
      setTransitionTarget(null); await loadPage(page)
    } catch (reason) { setTransitionError(localizedFailureMessage(reason, t)) }
    finally { setTransitionSubmitting(false); onOperationPendingChange(false) }
  }

  const openDelete = (commitment: Commitment, trigger: HTMLButtonElement) => {
    deleteTrigger.current = trigger
    setDeleteError(null)
    setDeleteTarget(commitment)
  }

  const confirmDelete = async () => {
    if (!deleteTarget || role !== 'ADMIN') return
    setDeleteSubmitting(true); setDeleteError(null); onOperationPendingChange(true)
    try {
      const detailResponse = await fetch(`/api/v1/commitments/${deleteTarget.id}`, { credentials: 'include', cache: 'no-store' })
      if (!detailResponse.ok) { setDeleteError(await readProblem(detailResponse)); return }
      const etag = detailResponse.headers.get('ETag')
      if (!etag) { setDeleteError(t('error.preconditionRequired')); return }
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
      if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const response = await fetch(`/api/v1/commitments/${deleteTarget.id}`, {
        method: 'DELETE', credentials: 'include', cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf.token, 'If-Match': etag },
      })
      if (!response.ok) { setDeleteError(commitmentErrorMessage(response, await readProblem(response))); return }
      delete etags.current[deleteTarget.id]
      if (deleteTarget.id === directCommitmentId) {
        setSelectedCommitment(null)
        setSelectionState('unavailable')
      }
      setDeleteTarget(null)
      serverStateCache.invalidate(buildCacheKey(cacheContext, 'commitments:list'))
      await loadPage(page)
    } catch (reason) { setDeleteError(localizedFailureMessage(reason, t)) }
    finally { setDeleteSubmitting(false); onOperationPendingChange(false) }
  }

  const totalPages = Math.max(1, Math.ceil(total / pageSize))
  const filterCustomer = filters.customerId ? customers.find(item => item.id === filters.customerId) : undefined
  const filterActivity = filters.activityId ? activities.find(item => item.id === filters.activityId) : undefined
  const activitiesHaveMore = Boolean(activityCursors.current.upcoming || activityCursors.current.history)
  const searchFilterActivities = useCallback((query: string) => searchActivities(query, filters.customerId), [filters.customerId, searchActivities])
  return <section className="page-section commitments-workspace" aria-labelledby="commitments-title">
    <div className="page-header"><div><p className="eyebrow">{phrase(customerContext ? 'Customer / Commitments' : 'Workspace / Commitments')}</p><h2 id="commitments-title"><Phrase source={"Commitments"} /></h2><p className="page-description">{customerContext ? t('commitment.sharedFollowUpFor', { customer: customerContext.label }) : t('commitment.sharedFollowUpsDescription')}</p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={submitting || transitionSubmitting}><Phrase source={"New commitment"} /></button></div>
    <div className="customer-filters commitment-filters">
      <SearchableSelect label={t('activity.status')} ariaLabel={t('commitment.filter.status')} value={filters.status} options={translatedStatusOptions} onChange={value => updateFilter('status', value)} disabled={formOpen || submitting || transitionSubmitting} />
      <SearchableSelect label={t('commitment.categoryLabel')} ariaLabel={t('commitment.filter.category')} value={filters.category} options={translatedCategoryOptions} onChange={value => updateFilter('category', value)} disabled={formOpen || submitting || transitionSubmitting} />
      <SearchableSelect label={phrase('Assigned user')} ariaLabel={phrase('Filter commitments by assigned user')} value={filters.assignedUserId} selectedOption={referenceOption(filters.assignedUserId, users.find(user => user.id === filters.assignedUserId)?.displayName, false, phrase('Loading user…'), phrase('Unknown user'))} options={[{ value: '', label: phrase('All users') }, ...users.map(user => ({ value: user.id, label: user.displayName || user.email || phrase('Unknown user') }))]} onQueryChange={searchUsers} onChange={value => updateFilter('assignedUserId', value)} disabled={formOpen || submitting || transitionSubmitting} />
      {!customerContext && <SearchableSelect label={t('customer.customer')} ariaLabel={phrase('Filter commitments by customer')} value={filters.customerId} selectedOption={referenceOption(filters.customerId, displayCustomer(filterCustomer), customerLoading, phrase('Loading customer…'), t('commitment.dialog.unavailableCustomer'))} options={[{ value: '', label: phrase('All customers') }, ...customers.map(item => ({ value: item.id, label: displayCustomer(item) ?? t('commitment.dialog.unavailableCustomer') }))]} loading={customerLoading} error={customerError} placeholder={phrase('Search customers')} onQueryChange={searchCustomers} onChange={value => updateFilter('customerId', value)} disabled={formOpen || submitting || transitionSubmitting} />}
      <SearchableSelect label={t('calendar.activityTitle')} ariaLabel={phrase('Filter commitments by activity')} value={filters.activityId} selectedOption={referenceOption(filters.activityId, filterActivity?.title, activityLoading, phrase('Loading activity…'), t('commitment.dialog.unavailableActivity'))} options={[{ value: '', label: phrase('All activities') }, ...activities.map(item => ({ value: item.id, label: item.title || t('commitment.dialog.unavailableActivity') }))]} loading={activityLoading} error={activityError} placeholder={t('commitment.dialog.searchActivities')} onQueryChange={searchFilterActivities} onLoadMore={loadMoreActivities} hasMore={activitiesHaveMore} onChange={value => updateFilter('activityId', value)} disabled={formOpen || submitting || transitionSubmitting} />
      <label><Phrase source={"Due from"} /><input type="date" value={filters.dueDateFrom} onChange={event => updateFilter('dueDateFrom', event.target.value)} disabled={filters.withoutDueDate || formOpen || submitting || transitionSubmitting} /></label>
      <label><Phrase source={"Due to"} /><input type="date" value={filters.dueDateTo} onChange={event => updateFilter('dueDateTo', event.target.value)} disabled={filters.withoutDueDate || formOpen || submitting || transitionSubmitting} /></label>
      <label className="checkbox-label"><input type="checkbox" checked={filters.withoutDueDate} onChange={event => updateFilter('withoutDueDate', event.target.checked)} disabled={formOpen || submitting || transitionSubmitting} /><Phrase source={"Without due date"} /></label>
    </div>
    {loading && <p role="status"><Phrase source={"Loading commitments..."} /></p>}{refreshing && !loading && <p role="status"><Phrase source={"Refreshing commitments..."} /></p>}{error && <p role="alert" className="feedback error-feedback">{error} <button type="button" className="link-button inline-action" onClick={() => void loadPage(page)}><Phrase source={"Retry"} /></button></p>}
    {!loading && !error && items.length === 0 && <p role="status" className="empty-state"><Phrase source={"No commitments match the selected filters."} /></p>}
    {selectionState === 'loading' && <p role="status">{t('assistant.loadingRecord')}</p>}
    {selectionState === 'unavailable' && <p role="status">{t('assistant.recordUnavailable')}</p>}
    {selectionState === 'failed' && <p role="alert">{t('assistant.recordLoadFailed')} <button type="button" className="link-button inline-action" onClick={() => setSelectionAttempt(value => value + 1)}><Phrase source={"Retry"} /></button></p>}
    {displayedItems.length > 0 && <ul className="record-list commitment-workspace-list">{displayedItems.map(commitment => {
      const overdue = commitmentIsOverdue(commitment)
      const mapped = labels[commitment.customerId ?? ''] ?? {}
      const activityMapped = labels[commitment.activityId ?? ''] ?? {}
      const customerLabelPending = Boolean(commitment.customerId) && !Object.prototype.hasOwnProperty.call(mapped, 'customer')
      const activityLabelPending = Boolean(commitment.activityId) && !Object.prototype.hasOwnProperty.call(activityMapped, 'activity')
      const selected = commitment.id === focusedCommitment?.id
      return <li className={`commitment-card commitment-workspace-card${selected ? ' selected-record' : ''}`} key={commitment.id}>
        {selected && <div className="selected-record-heading">
          <h3 ref={selectedHeading} tabIndex={-1}>{t('assistant.selectedRecord')}</h3>
          <button type="button" className="link-button" onClick={onDismissCommitment}>{t('assistant.clearSelection')}</button>
        </div>}
        <div className="commitment-card-header"><strong>{commitment.description}</strong><span className={`status-pill status-${commitment.status.toLowerCase()}`}>{statusLabel(commitment.status)}</span></div>
        <div className="commitment-card-meta"><span>{categoryLabel(commitment.category)}</span><span><Phrase source={"Responsible: "} /><ReferenceLabel label={commitment.assignedUserDisplayName} loadingLabel={phrase('Loading user…')} unavailableLabel={phrase('Unknown user')} /></span>{commitment.dueDate && <time dateTime={commitment.dueDate} className={overdue ? 'commitment-overdue' : undefined}>{t('calendar.due')} {formatDate(new Date(`${commitment.dueDate}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })}{overdue ? ` (${phrase('Overdue')})` : ''}</time>}</div>
        <div className="commitment-card-links"><span><Phrase source={"Customer:"} /> <ReferenceLabel label={mapped.customer} loading={customerLabelPending} loadingLabel={phrase('Loading customer…')} unavailableLabel={commitment.customerId ? t('commitment.dialog.unavailableCustomer') : phrase('None')} /></span><span><Phrase source={"Activity:"} /> <ReferenceLabel label={activityMapped.activity} loading={activityLabelPending} loadingLabel={phrase('Loading activity…')} unavailableLabel={commitment.activityId ? t('commitment.dialog.unavailableActivity') : phrase('None')} /></span></div>
        {detailsId === commitment.id && <div className="commitment-card-details"><p><strong><Phrase source={"Created:"} /></strong> {formatDate(commitment.createdAtUtc, { dateStyle: 'medium', timeStyle: 'short' })}</p><p><strong><Phrase source={"Updated:"} /></strong> {formatDate(commitment.updatedAtUtc, { dateStyle: 'medium', timeStyle: 'short' })}</p></div>}
        <div className="record-actions"><button type="button" className="secondary-button" onClick={() => setDetailsId(current => current === commitment.id ? null : current)}><Phrase source={detailsId === commitment.id ? 'Hide details' : 'View details'} /></button>{commitment.customerId && <button type="button" className="secondary-button" onClick={() => navigate(`/customers/${commitment.customerId}?tab=activities`)}><Phrase source={"Open customer"} /></button>}{commitment.status === 'OPEN' && <><button type="button" onClick={event => void openEdit(commitment, event.currentTarget)}><Phrase source={"Edit commitment"} /></button><button type="button" className="secondary-button" onClick={() => { setTransitionError(null); setTransitionTarget({ commitment, status: 'COMPLETED' }) }}><Phrase source={"Mark completed"} /></button><button type="button" className="danger-action" onClick={() => { setTransitionError(null); setTransitionTarget({ commitment, status: 'CANCELLED' }) }}><Phrase source={"Cancel commitment"} /></button></>}{role === 'ADMIN' && <button type="button" className="danger-action" onClick={event => openDelete(commitment, event.currentTarget)}>{t('commitment.delete')}</button>}</div>
      </li>
    })}</ul>}
    {totalPages > 1 && <nav className="pagination commitment-pagination" aria-label={phrase('Commitments pagination')}><button type="button" className="secondary-button" disabled={page <= 1 || loading || refreshing} onClick={() => setPage(current => Math.max(1, current - 1))}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={totalPages} /></span><button type="button" className="secondary-button" disabled={page >= totalPages || loading || refreshing} onClick={() => setPage(current => Math.min(totalPages, current + 1))}><Phrase source={"Next"} /></button></nav>}
    <CommitmentForm open={formOpen} editing={editing} draft={draft} initialDraft={baseline} assignedUsers={users} customers={customers} activities={activities} customerLoading={customerLoading} customerReferenceLoading={customerReferenceLoading} customerError={customerError} activityLoading={activityLoading} activityReferenceLoading={activityReferenceLoading} activityError={activityError} activityDisabled={!draft.customerId} customerContext={customerContext} onSearchActivities={searchActivities} onLoadMoreActivities={loadMoreActivities} activitiesHaveMore={activitiesHaveMore} formError={formError} submitting={submitting} onDraftChange={updateDraft} onSearchCustomers={searchCustomers} onSearchUsers={searchUsers} onDirtyChange={onEditingChange} onCustomerChange={onCustomerChange} onActivityChange={onActivityChange} onSubmit={submit} onCancel={cancelForm} onRequestClose={cancelForm} returnFocus={formTrigger.current} />
    {transitionTarget && <ConfirmationDialog title={t(transitionTarget.status === 'COMPLETED' ? 'commitment.transition.completeQuestion' : 'commitment.transition.cancelQuestion')} description={t('commitment.transition.description', { status: statusLabel(transitionTarget.status) })} confirmLabel={phrase(transitionTarget.status === 'COMPLETED' ? 'Mark completed' : 'Cancel commitment')} confirmClassName={transitionTarget.status === 'CANCELLED' ? 'danger-action' : undefined} busyLabel={phrase('Saving...')} error={transitionError} isSubmitting={transitionSubmitting} onCancel={() => { if (!transitionSubmitting) setTransitionTarget(null) }} onConfirm={() => void confirmTransition()} />}
    {deleteTarget && <ConfirmationDialog title={t('commitment.deleteQuestion')} description={t('commitment.deleteDescription')} confirmLabel={t('commitment.delete')} confirmClassName="danger-action" busyLabel={t('commitment.deleting')} error={deleteError} isSubmitting={deleteSubmitting} returnFocus={deleteTrigger.current} onCancel={() => { if (!deleteSubmitting) { setDeleteTarget(null); setDeleteError(null) } }} onConfirm={() => void confirmDelete()} />}
    {discardOpen && <ConfirmationDialog title={t('commitment.discardQuestion')} description={t('navigation.commitmentDiscardDescription')} confirmLabel={t('common.discardChanges')} returnFocus={discardTrigger.current} onCancel={() => setDiscardOpen(false)} onConfirm={() => closeForm(true)} />}
  </section>
}

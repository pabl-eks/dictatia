import { useSelectedRecordFocus } from './assistantNavigation'
import { FormEvent, Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { DurationInput } from './DurationInput'
import { EntityFormDialog } from './EntityFormDialog'
import { ActivityIcon } from './icons'
import { ReferenceLabel, referenceOption, referenceText } from './ReferenceLabel'
import { SearchableMultiSelect, SearchableSelect } from './SearchableSelect'
import { CommitmentsSection } from './Commitments'
import { cacheContextKey, isAccessFailure, queryKey as buildCacheKey, serverStateCache, ServerQueryError } from './serverStateCache'
import type { ActivityCreationSeed, ActivityReference } from './activityNavigation'
import type { CoordinatePair } from './CoordinateEditor'
import { localizedFailureMessage, useLocalization, type TranslationKey } from './localization'
import { resolveMapTileConfiguration } from './mapTileConfiguration'

const CoordinateEditor = lazy(() => import('./CoordinateEditor').then(module => ({ default: module.CoordinateEditor })))

export type Activity = {
  id: string
  customerId: string
  title: string
  type: 'VISIT' | 'CALL' | 'EMAIL' | 'MEETING' | 'MESSAGE'
  status: 'PLANNED' | 'COMPLETED' | 'CANCELLED'
  startsAtUtc: string
  endsAtUtc: string | null
  notes: string | null
  summary: string | null
  location: string | null
  coordinates?: CoordinatePair | null
  responsibleUserId: string | null
  responsibleUserDisplayName: string | null
  contactIds: string[]
  createdAtUtc: string
  updatedAtUtc: string
  createdByUserId: string | null
  createdByIntegrationId: string | null
  updatedByUserId: string | null
  updatedByIntegrationId: string | null
}

type TimelineSection = 'upcoming' | 'history'
type Scope = 'global' | 'customer' | 'group'
type ActivitySummaryLength = 'SHORT' | 'MEDIUM' | 'LONG'
type ActivitySummaryProposal = {
  text: string
  length: ActivitySummaryLength
  notesSnapshot: string
  activityTypeSnapshot: ActivityDraft['type']
  stale: boolean
}
type ActivityDraft = {
  customerId: string
  title: string
  type: '' | Activity['type']
  status: Activity['status']
  startsAtLocal: string
  originalStartsAtUtc: string | null
  startTimeNeedsConfirmation: boolean
  coordinates: CoordinatePair | null
  durationMinutes: number | null
  originalEndsAtUtc: string | null
  temporalDirty: boolean
  location: string
  notes: string
  summary: string
  responsibleUserId: string
  contactIds: string[]
}
type ActiveUser = { id: string; displayName: string; email: string }
type CustomerOption = { id: string; legalName: string; tradeName: string | null }
type CustomerAddressCoordinate = { id: string; customerId: string; label: string; coordinates: CoordinatePair }
type GroupOption = { id: string; name: string }
type ContactOption = { id: string; name: string; email: string | null }
type ContactNameMap = Record<string, string>
type TimelineResponse = { items: Activity[]; nextCursor: string | null; timelineReference: string; hasMore: boolean; asOfUtc: string; section: TimelineSection }
type SectionState = { items: Activity[]; nextCursor: string | null; hasMore: boolean; loading: boolean; error: string | null }

const PAGE_SIZE = 25
const SUMMARY_LENGTH_VALUES: ActivitySummaryLength[] = ['SHORT', 'MEDIUM', 'LONG']
const emptySection = (): SectionState => ({ items: [], nextCursor: null, hasMore: false, loading: false, error: null })

async function fetchPaged<T>(path: string, pageSize: number, signal: AbortSignal, unavailableMessage: string, query?: string): Promise<T[]> {
  const querySuffix = query ? `&q=${encodeURIComponent(query)}` : ''
  const first = await fetch(`${path}${path.includes('?') ? '&' : '?'}page=1&pageSize=${pageSize}${querySuffix}`, { credentials: 'include', cache: 'no-store', signal })
  if (!first.ok) throw new ServerQueryError(first.status, unavailableMessage)
  const firstValue = await first.json() as { items?: T[]; total?: number; totalCount?: number; pageSize?: number }
  const items = [...(firstValue.items ?? [])]
  const actualPageSize = Math.max(1, firstValue.pageSize ?? pageSize)
  const total = firstValue.total ?? firstValue.totalCount ?? items.length
  const totalPages = Math.max(1, Math.ceil(total / actualPageSize))
  for (let page = 2; page <= totalPages; page += 1) {
    const response = await fetch(`${path}${path.includes('?') ? '&' : '?'}page=${page}&pageSize=${actualPageSize}${querySuffix}`, { credentials: 'include', cache: 'no-store', signal })
    if (!response.ok) throw new ServerQueryError(response.status, unavailableMessage)
    const value = await response.json() as { items?: T[] }
    items.push(...(value.items ?? []))
  }
  return items
}

async function fetchFirstPage<T>(path: string, pageSize: number, signal: AbortSignal, query: string | undefined, unavailableMessage: string): Promise<T[]> {
  const params = new URLSearchParams({ page: '1', pageSize: String(pageSize) })
  if (query?.trim()) params.set(path.includes('/commercial-groups') ? 'query' : 'q', query.trim())
  const response = await fetch(`${path}${path.includes('?') ? '&' : '?'}${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
  if (!response.ok) throw new ServerQueryError(response.status, unavailableMessage)
  const value = await response.json() as { items?: T[] }
  return value.items ?? []
}

function localDateTimeFromUtc(value: string | null | undefined) {
  if (!value) return ''
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return ''
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`
}

function currentLocalDateTime() {
  return localDateTimeFromUtc(new Date().toISOString())
}

function utcFromLocalDateTime(value: string) {
  if (!value) return null
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return null
  // datetime-local uses the browser's normal local-time interpretation. The
  // round trip rejects local wall-clock values that do not exist at DST gaps.
  const roundTrip = localDateTimeFromUtc(date.toISOString())
  if (roundTrip !== value) return null
  return date.toISOString()
}

function emptyDraft(customerId = '', responsibleUserId = ''): ActivityDraft {
  return { customerId, title: '', type: '', status: 'PLANNED', startsAtLocal: currentLocalDateTime(), originalStartsAtUtc: null, startTimeNeedsConfirmation: false, coordinates: null, durationMinutes: null, originalEndsAtUtc: null, temporalDirty: false, location: '', notes: '', summary: '', responsibleUserId, contactIds: [] }
}

function durationMinutesFromActivity(activity: Activity) {
  if (!activity.endsAtUtc) return null
  return Math.max(0, Math.round((new Date(activity.endsAtUtc).getTime() - new Date(activity.startsAtUtc).getTime()) / 60000))
}

function endsAtUtcForDraft(draft: ActivityDraft, startsAtUtc: string) {
  if (!draft.temporalDirty) return draft.originalEndsAtUtc
  if (draft.durationMinutes === null) return null
  return new Date(new Date(startsAtUtc).getTime() + draft.durationMinutes * 60000).toISOString()
}

function draftFromActivity(activity: Activity): ActivityDraft {
  return {
    customerId: activity.customerId,
    title: activity.title,
    type: activity.type,
    status: activity.status,
    startsAtLocal: localDateTimeFromUtc(activity.startsAtUtc),
    originalStartsAtUtc: activity.startsAtUtc,
    startTimeNeedsConfirmation: false,
    coordinates: activity.coordinates ?? null,
    durationMinutes: durationMinutesFromActivity(activity),
    originalEndsAtUtc: activity.endsAtUtc,
    temporalDirty: false,
    location: activity.location ?? '', notes: activity.notes ?? '', summary: activity.summary ?? '',
    responsibleUserId: activity.responsibleUserId ?? '', contactIds: activity.contactIds
  }
}

function displayName(customer: CustomerOption | undefined) {
  return customer ? `${customer.legalName}${customer.tradeName ? ` (${customer.tradeName})` : ''}` : undefined
}

function activityErrorMessage(response: Response, fallback: string, t: (key: TranslationKey) => string) {
  return response.status === 412 ? t('error.conflict')
    : response.status === 428 ? t('error.preconditionRequired')
      : response.status === 429 ? t('error.rateLimited') : fallback
}

function isExpiredReference(response: Response) {
  return response.clone().json().then((problem: { code?: string }) => problem.code === 'activity_timeline_reference_expired' || problem.code === 'activity_cursor_expired').catch(() => false)
}

function ActivityCard({ activity, section, customer, customerLoading, responsible, contactNames, contactNamesLoading, expanded, onToggle, onEdit, onDelete, currentUserId, role, activeUsers, activeUserSearchOptions, onSearchUsers, readProblem, onEditingChange, onOperationPendingChange }: { activity: Activity; section: TimelineSection; customer?: CustomerOption; customerLoading: boolean; responsible?: ActiveUser; contactNames: ContactNameMap; contactNamesLoading: boolean; expanded: boolean; onToggle: () => void; onEdit: (trigger: HTMLButtonElement) => void; onDelete: () => void; currentUserId?: string; role: 'ADMIN' | 'MEMBER'; activeUsers: ActiveUser[]; activeUserSearchOptions: ActiveUser[]; onSearchUsers: (query: string) => void; readProblem: (response: Response) => Promise<string>; onEditingChange: (editing: boolean) => void; onOperationPendingChange?: (pending: boolean) => void }) {
  const { t, phrase, formatDate } = useLocalization()
  const overdue = section === 'history' && activity.status === 'PLANNED' && new Date(activity.startsAtUtc).getTime() < Date.now()
  const titleId = `activity-${activity.id}-title`
  const status = (activity.status as string | undefined) ?? 'UNKNOWN'
  const type = (activity.type as string | undefined) ?? 'UNKNOWN'
  const activityTypeIcon = ['VISIT', 'CALL', 'EMAIL', 'MEETING', 'MESSAGE'].includes(type)
    ? <ActivityIcon name={type as Activity['type']} />
    : null
  const contactIds = activity.contactIds ?? []
  const contactText = contactIds.length
    ? contactIds.map(id => contactNames[id] ?? (contactNamesLoading ? phrase('Loading contact…') : phrase('Unknown contact'))).join(', ')
    : phrase('None')
  const typeLabel = type === 'UNKNOWN' ? phrase('Unknown type') : t(type === 'VISIT' ? 'activityType.visit' : type === 'CALL' ? 'activityType.call' : type === 'EMAIL' ? 'activityType.email' : type === 'MEETING' ? 'activityType.meeting' : 'activityType.message')
  const statusLabel = status === 'UNKNOWN' ? phrase('Unknown status') : t(status === 'COMPLETED' ? 'activityStatus.completed' : status === 'CANCELLED' ? 'activityStatus.cancelled' : 'activityStatus.planned')
  return <li className="record-card activity-card">
    <button type="button" className="activity-card-toggle" aria-expanded={expanded} aria-controls={`${titleId}-details`} onClick={onToggle}>
      <span className="activity-card-title"><strong id={titleId}>{activity.title}</strong></span>
      <span className="activity-card-meta"><span className="activity-card-type">{activityTypeIcon}{typeLabel}</span><span className={`status-pill status-${status.toLowerCase()}`}>{statusLabel}</span>{overdue && <span className="status-pill status-overdue">{phrase('Overdue')}</span>}<time dateTime={activity.startsAtUtc}>{formatDate(activity.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' })}</time></span>
    </button>
    <div className="activity-card-summary"><ReferenceLabel label={displayName(customer)} loading={customerLoading} loadingLabel={phrase('Loading customer…')} unavailableLabel={phrase('Unavailable customer')} />{activity.responsibleUserId && <span>{phrase('Responsible: ')}{activity.responsibleUserDisplayName || responsible?.displayName || phrase('Unknown user')}</span>}{contactIds.length > 0 && <span>{phrase('Contacts: ')}{contactText}</span>}{activity.summary && <span>{activity.summary}</span>}</div>
    {expanded && <div id={`${titleId}-details`} className="activity-card-details">
      {activity.endsAtUtc && <p><strong>{phrase('Ends:')}</strong> {formatDate(activity.endsAtUtc, { dateStyle: 'medium', timeStyle: 'short' })} <span className="activity-duration">{t('activity.durationMinutes', { minutes: Math.max(0, Math.round((new Date(activity.endsAtUtc).getTime() - new Date(activity.startsAtUtc).getTime()) / 60000)) })}</span></p>}
      {activity.location && <p><strong>{phrase('Location:')}</strong> {activity.location}</p>}
      {activity.notes && <p><strong>{phrase('Notes:')}</strong> {activity.notes}</p>}
      <div className="record-actions"><button type="button" onClick={event => onEdit(event.currentTarget)}>{phrase('Edit activity')}</button><button type="button" className="danger-action" onClick={onDelete}>{phrase('Delete activity')}</button></div>
      <CommitmentsSection activityId={activity.id} activityTitle={activity.title} customerId={activity.customerId} customerLabel={referenceText(displayName(customer), customerLoading, phrase('Loading customer…'), phrase('Unavailable customer'))} currentUserId={currentUserId} role={role} activeUsers={activeUsers} activeUserSearchOptions={activeUserSearchOptions} onSearchUsers={onSearchUsers} readProblem={readProblem} onEditingChange={onEditingChange} onOperationPendingChange={onOperationPendingChange} />
    </div>}
  </li>
}

export function ActivityTimelinePage({ scope, customerId, customerName, groupId, groupName, currentUserId, role = 'MEMBER', readProblem, onEditingChange, onOperationPendingChange, onCreationLockChange, customerFilterId, directActivity, onDismissActivity, creationSeed, onCancelCreation, navigationError }: {
  scope: Scope
  customerId?: string
  customerName?: string
  groupId?: string
  groupName?: string
  currentUserId?: string
  role?: 'ADMIN' | 'MEMBER'
  readProblem: (response: Response) => Promise<string>
  onEditingChange: (editing: boolean) => void
  onOperationPendingChange?: (pending: boolean) => void
  onCreationLockChange?: (locked: boolean) => void
  customerFilterId?: string
  directActivity?: ActivityReference | null
  onDismissActivity?: () => boolean
  creationSeed?: ActivityCreationSeed | null
  onCancelCreation?: () => void
  navigationError?: string | null
}) {
  const { t, phrase, formatDate } = useLocalization()
  const cacheContext = cacheContextKey(currentUserId ?? 'anonymous', role)
  const [upcoming, setUpcoming] = useState<SectionState>(emptySection())
  const [history, setHistory] = useState<SectionState>(emptySection())
  const [timelineReference, setTimelineReference] = useState<string | null>(null)
  const [timelineError, setTimelineError] = useState<string | null>(null)
  const [type, setType] = useState('')
  const [status, setStatus] = useState('')
  const [fromUtc, setFromUtc] = useState('')
  const [toUtc, setToUtc] = useState('')
  const [selectedCustomerId, setSelectedCustomerId] = useState(customerId ?? customerFilterId ?? '')
  const [selectedGroupId, setSelectedGroupId] = useState(groupId ?? (scope === 'global' ? new URLSearchParams(window.location.search).get('commercialGroupId') ?? '' : ''))
  const [customers, setCustomers] = useState<CustomerOption[]>([])
  const [customerSearchOptions, setCustomerSearchOptions] = useState<CustomerOption[]>([])
  const [groups, setGroups] = useState<GroupOption[]>([])
  const [groupSearchOptions, setGroupSearchOptions] = useState<GroupOption[]>([])
  const [customerCatalogueLoading, setCustomerCatalogueLoading] = useState(false)
  const [groupCatalogueLoading, setGroupCatalogueLoading] = useState(false)
  const [customerSearchError, setCustomerSearchError] = useState<string | null>(null)
  const [groupSearchError, setGroupSearchError] = useState<string | null>(null)
  const [customerSearchLoading, setCustomerSearchLoading] = useState(false)
  const [groupSearchLoading, setGroupSearchLoading] = useState(false)
  const [activeUsers, setActiveUsers] = useState<ActiveUser[]>([])
  const [activeUserSearchOptions, setActiveUserSearchOptions] = useState<ActiveUser[]>([])
  const [contacts, setContacts] = useState<ContactOption[]>([])
  const [activityContactNames, setActivityContactNames] = useState<ContactNameMap>({})
  const [activityContactNamesLoading, setActivityContactNamesLoading] = useState(false)
  const [formOpen, setFormOpen] = useState(false)
  const [editingActivity, setEditingActivity] = useState<Activity | null>(null)
  const [draft, setDraft] = useState<ActivityDraft>(emptyDraft(customerId, currentUserId ?? ''))
  const [coordinateAddressOptions, setCoordinateAddressOptions] = useState<CustomerAddressCoordinate[]>([])
  const [coordinateAddressLoading, setCoordinateAddressLoading] = useState(false)
  const [coordinateAddressError, setCoordinateAddressError] = useState<string | null>(null)
  const [coordinateAddressAttempt, setCoordinateAddressAttempt] = useState(0)
  const [coordinateSourceId, setCoordinateSourceId] = useState('')
  const [coordinatesInputValid, setCoordinatesInputValid] = useState(true)
  const [formError, setFormError] = useState<string | null>(null)
  const [formSubmitting, setFormSubmitting] = useState(false)
  const [aiSummaryAvailable, setAiSummaryAvailable] = useState<boolean | null>(null)
  const [summaryLength, setSummaryLength] = useState<ActivitySummaryLength>('MEDIUM')
  const [summaryProposal, setSummaryProposal] = useState<ActivitySummaryProposal | null>(null)
  const [summaryError, setSummaryError] = useState<string | null>(null)
  const [summaryGenerating, setSummaryGenerating] = useState(false)
  const [summaryDialogOpen, setSummaryDialogOpen] = useState(false)
  const [replaceSummaryOpen, setReplaceSummaryOpen] = useState(false)
  const [discardFormOpen, setDiscardFormOpen] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<Activity | null>(null)
  const [deleteSubmitting, setDeleteSubmitting] = useState(false)
  const [deleteChecking, setDeleteChecking] = useState(false)
  const [deleteDependenciesChecked, setDeleteDependenciesChecked] = useState(false)
  const [deleteDependencyMessage, setDeleteDependencyMessage] = useState<string | null>(null)
  const [expandedId, setExpandedId] = useState<string | null>(null)
  const [focusedActivity, setFocusedActivity] = useState<Activity | null>(null)
  const [focusedActivityLoading, setFocusedActivityLoading] = useState(false)
  const [focusedActivityError, setFocusedActivityError] = useState<string | null>(null)
  const [focusedActivityAttempt, setFocusedActivityAttempt] = useState(0)
  const focusedActivityHeading = useSelectedRecordFocus(focusedActivity?.id)
  const directProblemReader = useRef(readProblem)
  directProblemReader.current = readProblem
  const [etagById, setEtagById] = useState<Record<string, string>>({})
  const createIdempotencyKey = useRef<string | null>(null)
  const createIdempotencyFingerprint = useRef<string | null>(null)
  const statusManuallySelected = useRef(false)
  const initialDraft = useRef<ActivityDraft>(emptyDraft())
  const formTriggerRef = useRef<HTMLElement | null>(null)
  const summaryTriggerRef = useRef<HTMLButtonElement | null>(null)
  const discardTrigger = useRef<HTMLButtonElement | null>(null)
  const generation = useRef(0)
  const abortRef = useRef<AbortController | null>(null)
  const loadingSections = useRef<Record<TimelineSection, number | null>>({ upcoming: null, history: null })
  const expiredRetry = useRef(false)
  const sentinelUpcoming = useRef<HTMLDivElement>(null)
  const sentinelHistory = useRef<HTMLDivElement>(null)
  const customerSearchGeneration = useRef(0)
  const groupSearchGeneration = useRef(0)
  const responsibleSearchGeneration = useRef(0)
  const contactSearchGeneration = useRef(0)
  const customerSearchAbort = useRef<AbortController | null>(null)
  const groupSearchAbort = useRef<AbortController | null>(null)
  const responsibleSearchAbort = useRef<AbortController | null>(null)
  const contactSearchAbort = useRef<AbortController | null>(null)
  const summaryAbort = useRef<AbortController | null>(null)
  const summaryRequest = useRef(0)
  const summaryContext = useRef(0)
  const focusedActivityRequest = useRef(0)
  const appliedCreationSeed = useRef<string | null>(null)
  const formOpenedFromSeed = useRef(false)
  const draftRef = useRef(draft)
  const summaryLengthRef = useRef(summaryLength)

  draftRef.current = draft
  summaryLengthRef.current = summaryLength

  const effectiveCustomerId = scope === 'customer' ? customerId ?? '' : selectedCustomerId
  const effectiveGroupId = scope === 'group' ? groupId ?? '' : selectedGroupId
  const formCustomerId = scope === 'customer' ? customerId ?? '' : draft.customerId
  const coordinateTiles = resolveMapTileConfiguration(import.meta.env.VITE_MAP_TILE_URL, import.meta.env.VITE_MAP_TILE_ATTRIBUTION)
  const queryKey = `${scope}|${customerId ?? ''}|${groupId ?? ''}|${selectedCustomerId}|${selectedGroupId}|${type}|${status}|${fromUtc}|${toUtc}`
  const activityContactCustomerKey = useMemo(() => {
    const customerIds = new Set<string>()
    for (const activity of [...upcoming.items, ...history.items, ...(focusedActivity ? [focusedActivity] : [])]) {
      if ((activity.contactIds?.length ?? 0) > 0) customerIds.add(activity.customerId)
    }
    return [...customerIds].sort().join('|')
  }, [focusedActivity, history.items, upcoming.items])

  const cancelSummaryGeneration = useCallback(() => {
    summaryRequest.current += 1
    summaryAbort.current?.abort()
    summaryAbort.current = null
    setSummaryGenerating(false)
  }, [])

  const markSummaryStale = useCallback(() => {
    cancelSummaryGeneration()
    setSummaryError(null)
    setSummaryProposal(current => current ? { ...current, stale: true } : null)
  }, [cancelSummaryGeneration])

  useEffect(() => { setSelectedCustomerId(customerId ?? customerFilterId ?? ''); setSelectedGroupId(groupId ?? '') }, [customerFilterId, customerId, groupId, scope])

  useEffect(() => {
    let cancelled = false
    const controller = new AbortController()
    const customerKey = buildCacheKey(cacheContext, 'customers:catalog', { pageSize: 100, sort: 'legalName', direction: 'asc' })
    const groupKey = buildCacheKey(cacheContext, 'commercial-groups:catalog', { pageSize: 100 })
    const cachedCustomers = serverStateCache.getState<CustomerOption[]>(customerKey)
    const cachedGroups = serverStateCache.getState<GroupOption[]>(groupKey)
    if (cachedCustomers.data) { setCustomers(cachedCustomers.data); setCustomerSearchOptions(cachedCustomers.data.slice(0, 25)); setCustomerCatalogueLoading(cachedCustomers.refreshing) }
    else setCustomerCatalogueLoading(true)
    if (cachedGroups.data) { setGroups(cachedGroups.data); setGroupSearchOptions(cachedGroups.data.slice(0, 25)); setGroupCatalogueLoading(cachedGroups.refreshing) }
    else setGroupCatalogueLoading(true)
    void serverStateCache.ensure(customerKey, signal => fetchPaged<CustomerOption>('/api/v1/customers?sort=legalName&direction=asc', 100, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 30_000, signal: controller.signal })
      .then(customerItems => {
        if (cancelled) return
        if (customerItems) { setCustomers(customerItems); setCustomerSearchOptions(customerItems.slice(0, 25)) }
      })
      .catch(reason => {
        if (isAccessFailure(reason)) { setCustomers([]); setCustomerSearchOptions([]) }
        /* The catalogue is optional; the form remains recoverable. */
      })
      .finally(() => { if (!cancelled) setCustomerCatalogueLoading(false) })
    void serverStateCache.ensure(groupKey, signal => fetchPaged<GroupOption>('/api/v1/commercial-groups', 100, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 30_000, signal: controller.signal })
      .then(groupItems => {
        if (cancelled) return
        if (groupItems) { setGroups(groupItems); setGroupSearchOptions(groupItems.slice(0, 25)) }
      })
      .catch(reason => {
        if (isAccessFailure(reason)) { setGroups([]); setGroupSearchOptions([]) }
        /* The catalogue is optional; the form remains recoverable. */
      })
      .finally(() => { if (!cancelled) setGroupCatalogueLoading(false) })
    return () => { cancelled = true; controller.abort(); setCustomerCatalogueLoading(false); setGroupCatalogueLoading(false) }
  }, [cacheContext, scope, t])

  useEffect(() => () => {
    customerSearchAbort.current?.abort()
    groupSearchAbort.current?.abort()
    responsibleSearchAbort.current?.abort()
    contactSearchAbort.current?.abort()
  }, [])

  const searchCustomers = useCallback((query: string) => {
    const request = ++customerSearchGeneration.current
    customerSearchAbort.current?.abort()
    const controller = new AbortController()
    customerSearchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'customers:search', { q: query.trim(), pageSize: 25, sort: 'legalName', direction: 'asc' })
    const cached = serverStateCache.getState<CustomerOption[]>(key)
    if (cached.data) { setCustomerSearchOptions(cached.data); setCustomerSearchLoading(cached.refreshing) }
    else setCustomerSearchLoading(true)
    setCustomerSearchError(null)
    void serverStateCache.ensure(key, signal => fetchFirstPage<CustomerOption>('/api/v1/customers?sort=legalName&direction=asc', 25, signal, query, t('error.referenceOptionsUnavailable')), { staleTimeMs: 15_000, signal: controller.signal })
      .then(value => {
        if (customerSearchGeneration.current !== request) return
        if (value) setCustomerSearchOptions(value)
        setCustomerSearchLoading(false)
      })
      .catch(reason => {
        if (customerSearchGeneration.current !== request || (reason instanceof DOMException && reason.name === 'AbortError')) return
        if (isAccessFailure(reason)) setCustomerSearchOptions([])
        setCustomerSearchLoading(false)
        setCustomerSearchError(localizedFailureMessage(reason, t))
      })
  }, [cacheContext, t])
  const searchActivityGroups = useCallback((query: string) => {
    const request = ++groupSearchGeneration.current
    groupSearchAbort.current?.abort()
    const controller = new AbortController()
    groupSearchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'commercial-groups:search', { q: query.trim(), pageSize: 25 })
    const cached = serverStateCache.getState<GroupOption[]>(key)
    if (cached.data) { setGroupSearchOptions(cached.data); setGroupSearchLoading(cached.refreshing) }
    else setGroupSearchLoading(true)
    setGroupSearchError(null)
    void serverStateCache.ensure(key, signal => fetchFirstPage<GroupOption>('/api/v1/commercial-groups', 25, signal, query, t('error.referenceOptionsUnavailable')), { staleTimeMs: 15_000, signal: controller.signal })
      .then(value => {
        if (groupSearchGeneration.current !== request) return
        if (value) setGroupSearchOptions(value)
        setGroupSearchLoading(false)
      })
      .catch(reason => {
        if (groupSearchGeneration.current !== request || (reason instanceof DOMException && reason.name === 'AbortError')) return
        if (isAccessFailure(reason)) setGroupSearchOptions([])
        setGroupSearchLoading(false)
        setGroupSearchError(localizedFailureMessage(reason, t))
      })
  }, [cacheContext, t])
  const searchResponsibleUsers = useCallback((query: string) => {
    const request = ++responsibleSearchGeneration.current
    responsibleSearchAbort.current?.abort()
    const controller = new AbortController()
    responsibleSearchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'users:search', { q: query.trim(), pageSize: 25 })
    const cached = serverStateCache.getState<ActiveUser[]>(key)
    if (cached.data) setActiveUserSearchOptions(cached.data)
    void serverStateCache.ensure(key, signal => fetchFirstPage<ActiveUser>('/api/v1/users/active', 25, signal, query, t('error.referenceOptionsUnavailable')), { staleTimeMs: 15_000, signal: controller.signal })
      .then(value => { if (responsibleSearchGeneration.current === request && value) setActiveUserSearchOptions(value) })
      .catch(reason => { if (isAccessFailure(reason)) setActiveUserSearchOptions([]) })
  }, [cacheContext, t])
  const searchContacts = useCallback((query: string) => {
    if (!formCustomerId) return
    const request = ++contactSearchGeneration.current
    contactSearchAbort.current?.abort()
    const controller = new AbortController()
    contactSearchAbort.current = controller
    const key = buildCacheKey(cacheContext, 'contacts:search', { customerId: formCustomerId, q: query.trim(), pageSize: 100 })
    const cached = serverStateCache.getState<ContactOption[]>(key)
    if (cached.data) setContacts(cached.data)
    void serverStateCache.ensure(key, signal => fetchPaged<ContactOption>(`/api/v1/customers/${formCustomerId}/contacts`, 100, signal, t('error.referenceOptionsUnavailable'), query), { staleTimeMs: 15_000, signal: controller.signal })
      .then(value => { if (contactSearchGeneration.current === request && value) setContacts(value) })
      .catch(reason => { if (isAccessFailure(reason)) setContacts([]) })
  }, [cacheContext, formCustomerId, t])

  const buildParams = (section: TimelineSection, cursor?: string, reference?: string) => {
    const params = new URLSearchParams({ section, limit: String(PAGE_SIZE) })
    if (effectiveCustomerId) params.set(scope === 'customer' ? 'customerId' : 'customerId', effectiveCustomerId)
    if (effectiveGroupId) params.set('commercialGroupId', effectiveGroupId)
    if (type) params.set('type', type)
    if (status) params.set('status', status)
    if (fromUtc) params.set('fromUtc', new Date(fromUtc).toISOString())
    if (toUtc) params.set('toUtc', new Date(toUtc).toISOString())
    if (cursor) params.set('cursor', cursor)
    else if (reference) params.set('timelineReference', reference)
    return params
  }

  const listUrl = (params: URLSearchParams) => scope === 'customer' && customerId
    ? `/api/v1/customers/${customerId}/activities?${params.toString()}`
    : `/api/v1/activities?${params.toString()}`

  const setSection = (section: TimelineSection, value: SectionState | ((current: SectionState) => SectionState)) => section === 'upcoming' ? setUpcoming(value) : setHistory(value)

  const loadSection = async (section: TimelineSection, requestGeneration: number, cursor?: string, reference?: string) => {
    if (loadingSections.current[section] === requestGeneration) return null
    loadingSections.current[section] = requestGeneration
    const setter = (update: (current: SectionState) => SectionState) => setSection(section, update)
    const params = buildParams(section, cursor, reference)
    const key = buildCacheKey(cacheContext, `activities:${scope}:${section}`, {
      customerId: effectiveCustomerId,
      groupId: effectiveGroupId,
      type,
      status,
      fromUtc,
      toUtc,
      cursor: cursor ?? '',
      timelineReference: reference ?? '',
    })
    const cached = !cursor ? serverStateCache.getState<TimelineResponse>(key) : undefined
    if (cached?.data) {
      setter(() => ({ items: cached.data?.items ?? [], nextCursor: cached.data?.nextCursor ?? null, hasMore: cached.data?.hasMore ?? false, loading: cached.refreshing, error: null }))
    } else {
      setter(current => ({ ...current, loading: true, error: null }))
    }
    try {
      const signal = abortRef.current?.signal
      const result = await serverStateCache.ensure(key, async requestSignal => {
        const response = await fetch(listUrl(params), { credentials: 'include', cache: 'no-store', signal: requestSignal })
        if (!response.ok) {
          if (!expiredRetry.current && await isExpiredReference(response)) throw new ServerQueryError(response.status, '__timeline_reference_expired__')
          throw new ServerQueryError(response.status, await readProblem(response))
        }
        return await response.json() as TimelineResponse
      }, { staleTimeMs: 15_000, signal })
      if (generation.current !== requestGeneration) return null
      if (!result) return null
      if (generation.current !== requestGeneration) return null
      setter(current => {
        const existing = new Set(current.items.map(item => item.id))
        const items = cursor ? [...current.items, ...result.items.filter(item => !existing.has(item.id))] : result.items
        return { items, nextCursor: result.nextCursor, hasMore: result.hasMore, loading: false, error: null }
      })
      return result
    } catch (reason) {
      if (generation.current !== requestGeneration || (reason instanceof DOMException && reason.name === 'AbortError')) return null
      if (reason instanceof ServerQueryError && reason.message === '__timeline_reference_expired__' && !expiredRetry.current) {
        expiredRetry.current = true
        restartTimeline(false)
        return null
      }
      if (reason instanceof ServerQueryError && (reason.status === 401 || reason.status === 403)) {
        serverStateCache.clear()
        setter(() => emptySection())
      }
      setter(current => ({ ...current, loading: false, error: localizedFailureMessage(reason, t) }))
      return null
    } finally {
      if (loadingSections.current[section] === requestGeneration) loadingSections.current[section] = null
    }
  }

  const restartTimeline = (resetExpiredRetry = true) => {
    abortRef.current?.abort()
    abortRef.current = new AbortController()
    const requestGeneration = ++generation.current
    if (resetExpiredRetry) expiredRetry.current = false
    const upcomingKey = buildCacheKey(cacheContext, `activities:${scope}:upcoming`, { customerId: effectiveCustomerId, groupId: effectiveGroupId, type, status, fromUtc, toUtc, cursor: '', timelineReference: '' })
    const cachedUpcoming = serverStateCache.getState<TimelineResponse>(upcomingKey).data
    setTimelineError(null); setTimelineReference(cachedUpcoming?.timelineReference ?? null)
    setUpcoming(cachedUpcoming ? { items: cachedUpcoming.items, nextCursor: cachedUpcoming.nextCursor, hasMore: cachedUpcoming.hasMore, loading: false, error: null } : emptySection())
    setHistory(emptySection())
    void (async () => {
      const first = await loadSection('upcoming', requestGeneration)
      if (!first || generation.current !== requestGeneration) return
      setTimelineReference(first.timelineReference)
      const second = await loadSection('history', requestGeneration, undefined, first.timelineReference)
      if (second && generation.current === requestGeneration) expiredRetry.current = false
    })()
  }

  useEffect(() => { restartTimeline(); return () => { generation.current += 1; abortRef.current?.abort() } }, [queryKey])

  const loadMore = (section: TimelineSection) => {
    const state = section === 'upcoming' ? upcoming : history
    if (!state.hasMore || state.loading || !state.nextCursor) return
    void loadSection(section, generation.current, state.nextCursor)
  }

  useEffect(() => {
    const observe = (element: HTMLDivElement | null, section: TimelineSection) => {
      if (!element || typeof IntersectionObserver === 'undefined') return undefined
      const observer = new IntersectionObserver(entries => { if (entries.some(entry => entry.isIntersecting)) loadMore(section) })
      observer.observe(element)
      return () => observer.disconnect()
    }
    const cleanUpcoming = observe(sentinelUpcoming.current, 'upcoming')
    const cleanHistory = observe(sentinelHistory.current, 'history')
    return () => { cleanUpcoming?.(); cleanHistory?.() }
  }, [upcoming.hasMore, upcoming.loading, upcoming.nextCursor, history.hasMore, history.loading, history.nextCursor])

  useEffect(() => {
    if (!formOpen || !formCustomerId) { setContacts([]); return }
    let cancelled = false
    const controller = new AbortController()
    const key = buildCacheKey(cacheContext, 'contacts:catalog', { customerId: formCustomerId, pageSize: 100 })
    const cached = serverStateCache.getState<ContactOption[]>(key)
    if (cached.data) setContacts(cached.data)
    void serverStateCache.ensure(key, signal => fetchPaged<ContactOption>(`/api/v1/customers/${formCustomerId}/contacts`, 100, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 30_000, signal: controller.signal })
      .then(value => { if (!cancelled && value) setContacts(value) }).catch(reason => { if (isAccessFailure(reason)) setContacts([]) })
    return () => { cancelled = true; controller.abort() }
  }, [cacheContext, formCustomerId, formOpen, t])

  useEffect(() => {
    setCoordinateSourceId('')
    if (!formOpen || !formCustomerId) {
      setCoordinateAddressOptions([])
      setCoordinateAddressError(null)
      setCoordinateAddressLoading(false)
      return
    }
    let current = true
    const controller = new AbortController()
    setCoordinateAddressOptions([])
    setCoordinateAddressError(null)
    setCoordinateAddressLoading(true)
    void fetch(`/api/v1/customers/${encodeURIComponent(formCustomerId)}`, { credentials: 'include', cache: 'no-store', signal: controller.signal })
      .then(async response => {
        if (!response.ok) throw new Error(t('error.customerAddressesUnavailable'))
        const result = await response.json() as { id: string; addresses?: Array<{ id: string; label: string | null; addressLine1: string | null; locality: string | null; coordinates?: CoordinatePair | null }> }
        if (result.id !== formCustomerId || !Array.isArray(result.addresses)) throw new Error(t('error.addressDataMismatch'))
        const options = result.addresses.flatMap(address => address.coordinates && address.id
          ? [{ id: address.id, customerId: result.id, label: [address.label || 'Address', address.addressLine1, address.locality].filter(Boolean).join(' · '), coordinates: address.coordinates }]
          : [])
        if (current) setCoordinateAddressOptions(options)
      })
      .catch(reason => {
        if (current && !(reason instanceof DOMException && reason.name === 'AbortError')) setCoordinateAddressError(localizedFailureMessage(reason, t))
      })
      .finally(() => { if (current) setCoordinateAddressLoading(false) })
    return () => { current = false; controller.abort() }
  }, [formCustomerId, formOpen, coordinateAddressAttempt])

  useEffect(() => {
    if (!formOpen || aiSummaryAvailable !== null) return
    let cancelled = false
    const controller = new AbortController()
    void fetch('/api/v1/ai/activity-summary/capability', { credentials: 'include', cache: 'no-store', signal: controller.signal })
      .then(async response => {
        if (cancelled) return
        if (!response.ok) { setAiSummaryAvailable(false); return }
        const capability = await response.json() as { available?: boolean }
        setAiSummaryAvailable(capability.available === true)
      })
      .catch(reason => {
        if (!cancelled && !(reason instanceof DOMException && reason.name === 'AbortError')) setAiSummaryAvailable(false)
      })
    return () => { cancelled = true; controller.abort() }
  }, [aiSummaryAvailable, formOpen])

  useEffect(() => () => {
    summaryAbort.current?.abort()
    summaryRequest.current += 1
  }, [])

  useEffect(() => {
    const customerIds = activityContactCustomerKey ? activityContactCustomerKey.split('|') : []
    if (customerIds.length === 0) { setActivityContactNames({}); setActivityContactNamesLoading(false); return }
    let cancelled = false
    const controller = new AbortController()
    setActivityContactNamesLoading(true)
    void Promise.all(customerIds.map(customerId => {
      const key = buildCacheKey(cacheContext, 'contacts:catalog', { customerId, pageSize: 100 })
      return serverStateCache.ensure(key, signal => fetchPaged<ContactOption>(`/api/v1/customers/${customerId}/contacts`, 100, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 30_000, signal: controller.signal })
    }))
      .then(results => {
        if (cancelled) return
        const names: ContactNameMap = {}
        for (const contact of results.flatMap(result => result ?? [])) names[contact.id] = contact.name
        setActivityContactNames(current => ({ ...current, ...names }))
        setActivityContactNamesLoading(false)
      })
      .catch(reason => {
        if (!cancelled && !(reason instanceof DOMException && reason.name === 'AbortError')) {
          setActivityContactNamesLoading(false)
        }
      })
    return () => { cancelled = true; controller.abort() }
  }, [activityContactCustomerKey, cacheContext, t])

  useEffect(() => {
    if (!formOpen) return
    let cancelled = false
    const controller = new AbortController()
    const key = buildCacheKey(cacheContext, 'users:active', { pageSize: 100 })
    const cached = serverStateCache.getState<ActiveUser[]>(key)
    if (cached.data) { setActiveUsers(cached.data); setActiveUserSearchOptions(cached.data) }
    void serverStateCache.ensure(key, signal => fetchPaged<ActiveUser>('/api/v1/users/active', 100, signal, t('error.referenceOptionsUnavailable')), { staleTimeMs: 30_000, signal: controller.signal })
      .then(value => { if (!cancelled && value) { setActiveUsers(value); setActiveUserSearchOptions(value) } }).catch(reason => { if (isAccessFailure(reason)) { setActiveUsers([]); setActiveUserSearchOptions([]) } })
    return () => { cancelled = true; controller.abort() }
  }, [cacheContext, formOpen, t])

  useEffect(() => {
    const dirtyEdit = formOpen && (!editingActivity || draftIsDirty() || Boolean(summaryProposal))
    onEditingChange(dirtyEdit || formSubmitting || deleteSubmitting || summaryGenerating)
    onOperationPendingChange?.(formSubmitting || deleteSubmitting || summaryGenerating)
  }, [draft, editingActivity, formOpen, formSubmitting, deleteSubmitting, summaryGenerating, summaryProposal, onEditingChange, onOperationPendingChange])

  // Creation is a strict navigation lock from the moment the form is opened;
  // editing keeps the existing discard-confirmation policy instead.
  useEffect(() => {
    onCreationLockChange?.(formOpen && !editingActivity)
  }, [formOpen, editingActivity, onCreationLockChange])

  useEffect(() => () => onCreationLockChange?.(false), [onCreationLockChange])

  const resetSummaryState = useCallback(() => {
    summaryContext.current += 1
    cancelSummaryGeneration()
    setSummaryProposal(null)
    setSummaryError(null)
    setSummaryDialogOpen(false)
    setReplaceSummaryOpen(false)
    setSummaryLength('MEDIUM')
  }, [cancelSummaryGeneration])

  const openCreate = (trigger?: HTMLElement | null, seed?: ActivityCreationSeed | null) => {
    formOpenedFromSeed.current = Boolean(seed)
    onEditingChange(true)
    setCoordinatesInputValid(true)
    resetSummaryState()
    formTriggerRef.current = trigger ?? null
    createIdempotencyKey.current = null
    createIdempotencyFingerprint.current = null
    statusManuallySelected.current = false
    const baseDraft = emptyDraft(scope === 'customer' ? customerId ?? '' : customerFilterId ?? '', currentUserId ?? '')
    const currentTime = baseDraft.startsAtLocal.split('T')[1] ?? '09:00'
    const nextDraft = seed
      ? { ...baseDraft, startsAtLocal: seed.localDate + 'T' + (seed.localTime ?? currentTime), originalStartsAtUtc: seed.startAtUtc ?? null, startTimeNeedsConfirmation: !seed.localTime }
      : baseDraft
    initialDraft.current = nextDraft
    setEditingActivity(null)
    setDraft(nextDraft)
    setFormError(null)
    setFormOpen(true)
  }
  const openEditById = async (targetCustomerId: string, targetActivityId: string, trigger?: HTMLElement | null) => {
    setCoordinatesInputValid(true)
    onEditingChange(true); resetSummaryState(); setFormError(null); setFormSubmitting(true)
    statusManuallySelected.current = true
    formTriggerRef.current = trigger ?? null
    try {
      const response = await fetch('/api/v1/customers/' + targetCustomerId + '/activities/' + targetActivityId, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { onEditingChange(false); setFormError(await readProblem(response)); return }
      const detail = await response.json() as Activity
      if (detail.customerId !== targetCustomerId || detail.id !== targetActivityId) {
        onEditingChange(false)
        setFormError(t('error.activityResponseMismatch'))
        return
      }
      const etag = response.headers.get('ETag')
      if (etag) setEtagById(current => ({ ...current, [detail.id]: etag }))
      const nextDraft = draftFromActivity(detail)
      initialDraft.current = nextDraft
      setEditingActivity(detail); setDraft(nextDraft); setFormOpen(true)
    } catch (reason) { onEditingChange(false); setFormError(localizedFailureMessage(reason, t)) }
    finally { setFormSubmitting(false) }
  }
  const openEdit = (activity: Activity, trigger?: HTMLElement | null) => {
    void openEditById(activity.customerId, activity.id, trigger)
  }

  useEffect(() => {
    if (!creationSeed) {
      appliedCreationSeed.current = null
      return
    }
    const key = creationSeed.localDate + '|' + (creationSeed.localTime ?? '')
    if (appliedCreationSeed.current === key) return
    appliedCreationSeed.current = key
    openCreate(null, creationSeed)
  }, [creationSeed?.localDate, creationSeed?.localTime])

  useEffect(() => {
    const requestId = ++focusedActivityRequest.current
    if (!directActivity) {
      setFocusedActivity(null)
      setFocusedActivityLoading(false)
      setFocusedActivityError(null)
      return
    }
    const controller = new AbortController()
    setFocusedActivity(null)
    setFocusedActivityError(null)
    setFocusedActivityLoading(true)
    void fetch('/api/v1/customers/' + directActivity.customerId + '/activities/' + directActivity.activityId, {
      credentials: 'include', cache: 'no-store', signal: controller.signal
    })
      .then(async response => {
        if (controller.signal.aborted) return
        if (!response.ok) {
          if (response.status === 403 || response.status === 404) throw new Error(t('assistant.recordUnavailable'))
          throw new Error(await directProblemReader.current(response))
        }
        const activity = await response.json() as Activity
        if (activity.customerId !== directActivity.customerId || activity.id !== directActivity.activityId) {
          throw new Error(t('error.activityResponseMismatch'))
        }
        if (focusedActivityRequest.current === requestId) {
          setFocusedActivity(activity)
          setExpandedId(activity.id)
        }
      })
      .catch(reason => {
        if (focusedActivityRequest.current === requestId && !(reason instanceof DOMException && reason.name === 'AbortError')) {
          setFocusedActivityError(localizedFailureMessage(reason, t))
        }
      })
      .finally(() => {
        if (focusedActivityRequest.current === requestId) setFocusedActivityLoading(false)
      })
    return () => {
      controller.abort()
      focusedActivityRequest.current += 1
    }
  }, [directActivity?.customerId, directActivity?.activityId, focusedActivityAttempt])
  const closeSummaryDialog = () => {
    if (summaryGenerating) return
    setSummaryDialogOpen(false)
    setSummaryProposal(null)
    setSummaryError(null)
  }
  const openSummaryDialog = (trigger: HTMLButtonElement) => {
    if (!draft.notes.trim()) {
      setSummaryError('Enter Notes before generating an AI summary.')
      return
    }
    if (aiSummaryAvailable !== true) {
      setSummaryError('AI summary generation is not available. Enter a Summary manually.')
      return
    }
    summaryTriggerRef.current = trigger
    setSummaryError(null)
    setSummaryDialogOpen(true)
  }
  const closeForm = (force = false) => {
    if (formSubmitting && !force) return
    formOpenedFromSeed.current = false
    resetSummaryState()
    setDiscardFormOpen(false)
    onEditingChange(false)
    onCreationLockChange?.(false)
    setFormOpen(false)
    setCoordinatesInputValid(true)
    setEditingActivity(null)
    setFormError(null)
  }
  const draftIsDirty = () => JSON.stringify(draft) !== JSON.stringify(initialDraft.current) || Boolean(summaryProposal)
  const discardForm = () => {
    const returnToOrigin = !editingActivity && formOpenedFromSeed.current ? onCancelCreation : undefined
    closeForm(true)
    returnToOrigin?.()
  }
  const cancelForm = (trigger: HTMLElement | null) => {
    if (formSubmitting) return
    if (summaryGenerating) cancelSummaryGeneration()
    if (!draftIsDirty()) { discardForm(); return }
    discardTrigger.current = trigger instanceof HTMLButtonElement ? trigger : null
    setDiscardFormOpen(true)
  }
  const updateDraft = <K extends keyof ActivityDraft>(key: K, value: ActivityDraft[K]) => setDraft(current => ({ ...current, [key]: value }))
  const updateNotes = (value: string) => {
    if (value !== draft.notes) markSummaryStale()
    updateDraft('notes', value)
  }
  const updateStart = (value: string) => setDraft(current => ({ ...current, startsAtLocal: value, originalStartsAtUtc: null, startTimeNeedsConfirmation: false, temporalDirty: true }))
  const updateDuration = (valueMinutes: number | null) => setDraft(current => ({ ...current, durationMinutes: valueMinutes, temporalDirty: true }))
  const updateType = (value: ActivityDraft['type']) => {
    if (value !== draft.type) markSummaryStale()
    setDraft(current => {
      if (editingActivity || statusManuallySelected.current || !value) return { ...current, type: value }
      return { ...current, type: value, status: value === 'EMAIL' || value === 'MESSAGE' ? 'COMPLETED' : 'PLANNED' }
    })
  }
  const updateStatus = (value: Activity['status']) => {
    statusManuallySelected.current = true
    setDraft(current => {
      if (value !== 'COMPLETED' || current.durationMinutes !== null || editingActivity || !['VISIT', 'CALL', 'MEETING'].includes(current.type)) return { ...current, status: value }
      if (current.startsAtLocal && new Date(current.startsAtLocal).getTime() > Date.now()) {
        setFormError(t('error.activityCompletionNeedsEnd'))
        return { ...current, status: value }
      }
      const startsAtUtc = utcFromLocalDateTime(current.startsAtLocal)
      const elapsed = startsAtUtc ? Math.max(0, Math.round((Date.now() - new Date(startsAtUtc).getTime()) / 60000)) : null
      return { ...current, status: value, durationMinutes: elapsed, temporalDirty: true }
    })
  }

  const generateSummary = async (requestedLength?: ActivitySummaryLength) => {
    if (summaryGenerating) return
    const notesSnapshot = draft.notes
    const activityTypeSnapshot = draft.type
    const lengthSnapshot = requestedLength ?? summaryLength
    if (requestedLength) {
      summaryLengthRef.current = requestedLength
      setSummaryLength(requestedLength)
    }
    if (!notesSnapshot.trim()) {
      setSummaryError('Enter Notes before generating an AI summary.')
      return
    }
    if (notesSnapshot.length > 20_000) {
      setSummaryError('Notes must not exceed 20000 characters.')
      return
    }
    if (aiSummaryAvailable !== true) {
      setSummaryError('AI summary generation is not available. Enter a Summary manually.')
      return
    }

    summaryAbort.current?.abort()
    const controller = new AbortController()
    summaryAbort.current = controller
    const requestId = ++summaryRequest.current
    const contextId = summaryContext.current
    setSummaryGenerating(true)
    setSummaryError(null)
    try {
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include', signal: controller.signal })
      if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const response = await fetch('/api/v1/ai/activity-summary', {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token },
        body: JSON.stringify({ notes: notesSnapshot, ...(activityTypeSnapshot ? { activityType: activityTypeSnapshot } : {}), length: lengthSnapshot }),
        cache: 'no-store',
        signal: controller.signal,
      })
      if (!response.ok) {
        if (summaryContext.current === contextId && summaryRequest.current === requestId)
          setSummaryError(await readProblem(response))
        return
      }
      const result = await response.json() as { summary?: string }
      const currentDraft = draftRef.current
      const stillRelevant = summaryContext.current === contextId &&
        summaryRequest.current === requestId &&
        currentDraft.notes === notesSnapshot &&
        currentDraft.type === activityTypeSnapshot &&
        summaryLengthRef.current === lengthSnapshot
      if (!stillRelevant || typeof result.summary !== 'string' || !result.summary.trim()) {
        if (summaryContext.current === contextId && summaryRequest.current === requestId)
          setSummaryError('The activity changed while the summary was generating. Generate again.')
        return
      }
      onEditingChange(true)
      setSummaryProposal({ text: result.summary.trim(), length: lengthSnapshot, notesSnapshot, activityTypeSnapshot, stale: false })
    } catch (reason) {
      if (summaryContext.current === contextId && summaryRequest.current === requestId && !(reason instanceof DOMException && reason.name === 'AbortError'))
        setSummaryError(localizedFailureMessage(reason, t))
    } finally {
      if (summaryRequest.current === requestId) {
        onOperationPendingChange?.(false)
        setSummaryGenerating(false)
        summaryAbort.current = null
      }
    }
  }

  const applySummaryProposal = () => {
    if (!summaryProposal || summaryProposal.stale) return
    setDraft(current => ({ ...current, summary: summaryProposal.text }))
    setSummaryProposal(null)
    setSummaryDialogOpen(false)
    setReplaceSummaryOpen(false)
    setSummaryError(null)
  }

  const acceptSummary = () => {
    if (!summaryProposal || summaryProposal.stale || summaryGenerating) return
    if (draft.summary.trim()) setReplaceSummaryOpen(true)
    else applySummaryProposal()
  }

  const discardSummaryProposal = () => {
    if (summaryGenerating) return
    setSummaryProposal(null)
    setSummaryError(null)
    setSummaryDialogOpen(false)
  }

  const openDelete = (activity: Activity) => {
    setDeleteTarget(activity)
    setDeleteChecking(true)
    setDeleteDependenciesChecked(false)
    setDeleteDependencyMessage(null)
    void (async () => {
      try {
        const query = new URLSearchParams({ activityId: activity.id, page: '1', pageSize: '1' })
        const response = await fetch(`/api/v1/commitments?${query}`, { credentials: 'include', cache: 'no-store' })
        if (!response.ok) {
          setDeleteDependencyMessage(await readProblem(response))
          return
        }
        const result = await response.json() as { items?: unknown[]; total?: number }
        if (!Array.isArray(result.items) || typeof result.total !== 'number') {
          setDeleteDependencyMessage(t('error.activityDependencyCheckFailed'))
          return
        }
        if (result.total > 0 || result.items.length > 0) {
          setDeleteDependencyMessage(t('error.activityHasCommitments'))
          return
        }
        setDeleteDependenciesChecked(true)
      } catch {
        setDeleteDependencyMessage(t('error.activityDependencyCheckFailed'))
      } finally {
        setDeleteChecking(false)
      }
    })()
  }

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); setFormError(null)
    if (draft.startTimeNeedsConfirmation) { setFormError(t('error.activityStartTimeRequired')); return }
    if (!coordinatesInputValid) { setFormError(t('error.coordinatesPairInvalid')); return }
    if (!draft.customerId || !draft.type || !draft.startsAtLocal) { setFormError(t('error.activityCustomerTypeStartRequired')); return }
    const startsAtUtc = draft.originalStartsAtUtc && !draft.temporalDirty ? draft.originalStartsAtUtc : utcFromLocalDateTime(draft.startsAtLocal)
    const endsAtUtc = startsAtUtc ? endsAtUtcForDraft(draft, startsAtUtc) : null
    if (!startsAtUtc) { setFormError(t('error.activityLocalDateInvalid')); return }
    if (endsAtUtc && new Date(endsAtUtc).getTime() < new Date(startsAtUtc).getTime()) { setFormError(t('error.activityEndBeforeStart')); return }
    if (!draft.title.trim() || draft.title.trim().length > 200) { setFormError(t('error.activityTitleRequired')); return }
    const body = { title: draft.title.trim(), type: draft.type, status: draft.status, startsAtUtc, endsAtUtc, location: draft.location || null, coordinates: draft.coordinates, notes: draft.notes || null, summary: draft.summary || null, responsibleUserId: draft.responsibleUserId || null, contactIds: draft.contactIds }
    setFormSubmitting(true)
    try {
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
      if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const customerTarget = draft.customerId
      const path = `/api/v1/customers/${customerTarget}/activities${editingActivity ? `/${editingActivity.id}` : ''}`
      const fingerprint = JSON.stringify(body)
      if (!editingActivity && (!createIdempotencyKey.current || createIdempotencyFingerprint.current !== fingerprint)) {
        createIdempotencyKey.current = crypto.randomUUID()
        createIdempotencyFingerprint.current = fingerprint
      }
      const response = await fetch(path, { method: editingActivity ? 'PATCH' : 'POST', credentials: 'include', headers: { 'Content-Type': editingActivity ? 'application/merge-patch+json' : 'application/json', 'X-CSRF-TOKEN': csrf.token, ...(editingActivity ? { 'If-Match': etagById[editingActivity.id] ?? '' } : { 'Idempotency-Key': createIdempotencyKey.current ?? crypto.randomUUID() }) }, body: JSON.stringify(body), cache: 'no-store' })
      if (!response.ok) { setFormError(activityErrorMessage(response, await readProblem(response), t)); return }
      const savedActivity = await response.json() as Activity
      setFocusedActivity(current => current?.id === savedActivity.id ? savedActivity : current)
      createIdempotencyKey.current = null; createIdempotencyFingerprint.current = null; closeForm(true); serverStateCache.invalidate(buildCacheKey(cacheContext, 'activities:')); serverStateCache.invalidate(buildCacheKey(cacheContext, 'activity:detail')); restartTimeline()
    } catch (reason) { setFormError(localizedFailureMessage(reason, t)) }
    finally { setFormSubmitting(false) }
  }

  const confirmDelete = async () => {
    if (!deleteTarget || deleteChecking || !deleteDependenciesChecked || deleteDependencyMessage) return
    setDeleteSubmitting(true)
    try {
      let etag: string | undefined = etagById[deleteTarget.id]
      if (!etag) {
        const detailResponse = await fetch(`/api/v1/customers/${deleteTarget.customerId}/activities/${deleteTarget.id}`, { credentials: 'include', cache: 'no-store' })
        if (!detailResponse.ok) { setDeleteDependencyMessage(await readProblem(detailResponse)); setDeleteDependenciesChecked(false); return }
        etag = detailResponse.headers.get('ETag') ?? undefined
      }
      if (!etag) { setDeleteDependencyMessage(t('error.preconditionRequired')); setDeleteDependenciesChecked(false); return }
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
      if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
      const csrf = await csrfResponse.json() as { token: string }
      const currentEtag = etag
      const response = await fetch(`/api/v1/customers/${deleteTarget.customerId}/activities/${deleteTarget.id}`, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf.token, 'If-Match': currentEtag } })
      if (!response.ok) {
        setDeleteDependencyMessage(activityErrorMessage(response, await readProblem(response), t))
        setDeleteDependenciesChecked(false)
        return
      }
      if (directActivity?.activityId === deleteTarget.id) setFocusedActivityError(t('assistant.recordUnavailable'))
      setFocusedActivity(current => current?.id === deleteTarget.id ? null : current)
      setDeleteTarget(null); setDeleteDependenciesChecked(false); setDeleteDependencyMessage(null); serverStateCache.invalidate(buildCacheKey(cacheContext, 'activities:')); serverStateCache.invalidate(buildCacheKey(cacheContext, 'activity:detail')); restartTimeline()
    } catch (reason) { setTimelineError(localizedFailureMessage(reason, t)) }
    finally { setDeleteSubmitting(false) }
  }

  const activeUserOptions = useMemo(() => {
    if (draft.responsibleUserId && !activeUsers.some(user => user.id === draft.responsibleUserId)) return [...activeUsers, { id: draft.responsibleUserId, displayName: 'Unknown user', email: '' }]
    return activeUsers
  }, [activeUsers, draft.responsibleUserId])
  const typeOptions = [
    { value: 'VISIT', label: t('activityType.visit') }, { value: 'CALL', label: t('activityType.call') },
    { value: 'EMAIL', label: t('activityType.email') }, { value: 'MEETING', label: t('activityType.meeting') },
    { value: 'MESSAGE', label: t('activityType.message') },
  ]
  const statusOptions = [
    { value: 'PLANNED', label: t('activityStatus.planned') }, { value: 'COMPLETED', label: t('activityStatus.completed') },
    { value: 'CANCELLED', label: t('activityStatus.cancelled') },
  ]
  const activityFilterTypeOptions = [{ value: '', label: t('calendar.allTypes') }, ...typeOptions]
  const activityFilterStatusOptions = [{ value: '', label: t('calendar.allStatuses') }, ...statusOptions]
  const derivedEndUtc = draft.startsAtLocal ? (() => {
    const startsAtUtc = utcFromLocalDateTime(draft.startsAtLocal)
    return startsAtUtc ? endsAtUtcForDraft(draft, startsAtUtc) : null
  })() : null
  const durationActivity = draft.type === 'VISIT' || draft.type === 'CALL' || draft.type === 'MEETING'
  const focusedActivitySection: TimelineSection = focusedActivity?.status === 'PLANNED' && new Date(focusedActivity.startsAtUtc).getTime() >= Date.now()
    ? 'upcoming'
    : 'history'

  const renderSection = (section: TimelineSection, state: SectionState, sentinel: React.RefObject<HTMLDivElement | null>) => {
    const visibleItems = state.items.filter(activity => activity.id !== focusedActivity?.id)
    const sectionLabel = t(section === 'upcoming' ? 'activity.section.upcoming' : 'activity.section.history')
    return <section className="activity-section" aria-labelledby={'activity-' + section + '-title'}>
      <div className="section-heading"><div><h3 id={'activity-' + section + '-title'}>{sectionLabel}</h3><p className="page-description">{t(section === 'upcoming' ? 'activity.section.upcomingDescription' : 'activity.section.historyDescription')}</p></div></div>
      {state.loading && <p role="status">{t('activity.section.loading', { section: sectionLabel.toLowerCase() })}</p>}
      {state.error && <p role="alert" className="feedback error-feedback">{state.error} <button type="button" className="link-button inline-action" onClick={() => {
        if (section === 'upcoming' || !timelineReference) restartTimeline()
        else void loadSection(section, generation.current, undefined, timelineReference)
      }}>{t('activity.section.retry', { section: sectionLabel.toLowerCase() })}</button></p>}
      {!state.loading && visibleItems.length === 0 && !state.error && <p role="status" className="empty-state">{t('activity.section.empty', { section: sectionLabel.toLowerCase() })}</p>}
      {visibleItems.length > 0 && <ul className="record-list">{visibleItems.map(activity => <ActivityCard key={activity.id} activity={activity} section={section} customer={customers.find(item => item.id === activity.customerId) ?? (customerId === activity.customerId && customerName ? { id: activity.customerId, legalName: customerName, tradeName: null } : undefined)} customerLoading={!customers.some(item => item.id === activity.customerId) && !customerName && customerCatalogueLoading} responsible={activeUsers.find(user => user.id === activity.responsibleUserId)} contactNames={activityContactNames} contactNamesLoading={activityContactNamesLoading} expanded={expandedId === activity.id} onToggle={() => {
        if (directActivity && onDismissActivity?.() === false) return
        setExpandedId(current => current === activity.id ? null : activity.id)
      }} onEdit={trigger => openEdit(activity, trigger)} onDelete={() => openDelete(activity)} currentUserId={currentUserId} role={role} activeUsers={activeUsers} activeUserSearchOptions={activeUserSearchOptions} onSearchUsers={searchResponsibleUsers} readProblem={readProblem} onEditingChange={onEditingChange} onOperationPendingChange={onOperationPendingChange} />)}</ul>}
      <div ref={sentinel} aria-hidden="true" className="activity-load-sentinel" />
      {state.hasMore && <button type="button" className="secondary-button activity-load-more" disabled={state.loading} onClick={() => loadMore(section)}>{t('activity.section.loadMore', { section: sectionLabel.toLowerCase() })}</button>}
    </section>
  }

  const selectedCustomer = selectedCustomerId
    ? customers.find(customer => customer.id === selectedCustomerId) ?? customerSearchOptions.find(customer => customer.id === selectedCustomerId)
    : undefined
  const selectedCustomerOption = referenceOption(selectedCustomerId, displayName(selectedCustomer), customerCatalogueLoading || customerSearchLoading, phrase('Loading customer…'), phrase('Unavailable customer'))
  const selectedGroup = selectedGroupId
    ? groups.find(group => group.id === selectedGroupId) ?? groupSearchOptions.find(group => group.id === selectedGroupId)
    : undefined
  const selectedGroupOption = referenceOption(selectedGroupId, selectedGroup?.name ?? groupName, groupCatalogueLoading || groupSearchLoading, phrase('Loading commercial group…'), phrase('Unavailable commercial group'))

  return <section className="page-section activities-page" aria-labelledby="activities-title">
    <div className="page-header"><div><p className="eyebrow">{phrase('Workspace / Activities')}</p><h2 id="activities-title">{t('activity.activities')}</h2><p className="page-description">{t('activity.sharedSummary')}</p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={formSubmitting || deleteSubmitting}>{t('activity.new')}</button></div>
    <div className="customer-filters activity-filters">
      {scope !== 'customer' && <SearchableSelect label={phrase('Customer')} ariaLabel={phrase('Filter activities by customer')} value={selectedCustomerId} selectedOption={selectedCustomerOption} options={[{ value: '', label: phrase('All customers') }, ...customerSearchOptions.map(customer => ({ value: customer.id, label: displayName(customer) ?? phrase('Unavailable customer') }))]} loading={customerSearchLoading} error={customerSearchError} placeholder={phrase('Search customers')} emptyLabel={phrase('No matching customers.')} onQueryChange={searchCustomers} onChange={value => { setSelectedCustomerId(value); if (value) setSelectedGroupId('') }} disabled={formOpen || formSubmitting || deleteSubmitting} />}
      {scope !== 'customer' && <SearchableSelect label={phrase('Commercial group')} ariaLabel={phrase('Filter activities by commercial group')} value={selectedGroupId} selectedOption={selectedGroupOption} options={[{ value: '', label: phrase('All groups') }, ...groupSearchOptions.map(group => ({ value: group.id, label: group.name }))]} loading={groupSearchLoading} error={groupSearchError} placeholder={phrase('Search groups')} emptyLabel={phrase('No matching groups.')} onQueryChange={searchActivityGroups} onChange={value => { setSelectedGroupId(value); if (value) setSelectedCustomerId('') }} disabled={Boolean(selectedCustomerId) || formOpen || formSubmitting || deleteSubmitting} />}
      <SearchableSelect label={phrase('Type')} ariaLabel={phrase('Filter activities by type')} value={type} options={activityFilterTypeOptions} onChange={setType} disabled={formOpen || formSubmitting || deleteSubmitting} />
      <SearchableSelect label={phrase('Status')} ariaLabel={phrase('Filter activities by status')} value={status} options={activityFilterStatusOptions} onChange={setStatus} disabled={formOpen || formSubmitting || deleteSubmitting} />
      <label>{t('activity.filterFrom')}<input aria-label={t('activity.filterFrom')} type="datetime-local" value={fromUtc} onChange={event => setFromUtc(event.target.value)} disabled={formOpen || formSubmitting || deleteSubmitting} /></label><label>{t('activity.filterTo')}<input aria-label={t('activity.filterTo')} type="datetime-local" value={toUtc} onChange={event => setToUtc(event.target.value)} disabled={formOpen || formSubmitting || deleteSubmitting} /></label>
    </div>
    {scope === 'customer' && <p className="activity-scope-note">{phrase('Customer:')} <ReferenceLabel label={customerName} loading={!customerName} loadingLabel={phrase('Loading customer…')} unavailableLabel={phrase('Unavailable customer')} /></p>}
    {navigationError && <p role="alert" className="feedback error-feedback">{navigationError}</p>}
    {timelineError && <p role="alert" className="feedback error-feedback">{timelineError} <button type="button" className="link-button inline-action" onClick={() => restartTimeline()}>{phrase('Retry timeline')}</button></p>}
    {focusedActivityLoading && <p role="status">{phrase('Loading the selected Activity…')}</p>}
    {focusedActivityError && <p role="alert" className="feedback error-feedback">{focusedActivityError} <button type="button" className="link-button inline-action" onClick={() => setFocusedActivityAttempt(value => value + 1)}>{phrase('Retry selected Activity')}</button></p>}
    {focusedActivity && <section className="focused-activity" aria-labelledby="focused-activity-title">
      <div className="selected-record-heading">
        <h3 id="focused-activity-title" tabIndex={-1} ref={focusedActivityHeading}>{phrase('Selected Activity')}</h3>
        {onDismissActivity && <button type="button" className="link-button" onClick={onDismissActivity}>{t('assistant.clearSelection')}</button>}
      </div>
      <ul className="record-list"><ActivityCard activity={focusedActivity} section={focusedActivitySection} customer={customers.find(item => item.id === focusedActivity.customerId)} customerLoading={!customers.some(item => item.id === focusedActivity.customerId) && customerCatalogueLoading} responsible={activeUsers.find(user => user.id === focusedActivity.responsibleUserId)} contactNames={activityContactNames} contactNamesLoading={activityContactNamesLoading} expanded={expandedId === focusedActivity.id} onToggle={() => setExpandedId(current => current === focusedActivity.id ? null : focusedActivity.id)} onEdit={trigger => openEdit(focusedActivity, trigger)} onDelete={() => openDelete(focusedActivity)} currentUserId={currentUserId} role={role} activeUsers={activeUsers} activeUserSearchOptions={activeUserSearchOptions} onSearchUsers={searchResponsibleUsers} readProblem={readProblem} onEditingChange={onEditingChange} onOperationPendingChange={onOperationPendingChange} /></ul>
    </section>}
    <div className="activity-timeline-columns">{renderSection('upcoming', upcoming, sentinelUpcoming)}{renderSection('history', history, sentinelHistory)}</div>
    <EntityFormDialog open={formOpen} size="lg" className="activity-form-dialog" title={editingActivity ? t('activity.edit') : t('activity.new')} description={phrase('Shared activity details for the workspace.')} isSubmitting={formSubmitting} returnFocus={formTriggerRef.current} onRequestClose={() => cancelForm(formTriggerRef.current)}>
      {formOpen && <form className="customer-form activity-form" onSubmit={submit}>
        <fieldset className="activity-form-block activity-form-primary"><legend>{editingActivity ? t('activity.editDetails') : t('activity.new')}</legend><div className="form-grid activity-details-grid">
          <label>{phrase('Title *')}<input required maxLength={200} value={draft.title} data-dialog-autofocus onChange={event => updateDraft('title', event.target.value)} /></label>
          {scope !== 'customer' ? <SearchableSelect label={t('activity.customerRequired')} value={draft.customerId} required placeholder={phrase('Search customers')} selectedOption={referenceOption(draft.customerId, displayName(customers.find(customer => customer.id === draft.customerId)), customerSearchLoading || customerCatalogueLoading, phrase('Loading customer…'), phrase('Unavailable customer'))} options={customerSearchOptions.map(customer => ({ value: customer.id, label: displayName(customer) ?? phrase('Unavailable customer') }))} loading={customerSearchLoading} error={customerSearchError} onQueryChange={searchCustomers} onChange={value => updateDraft('customerId', value)} /> : <label>{phrase('Customer')}<input value={customerName ?? phrase('Loading customer…')} readOnly /></label>}
          <SearchableSelect label={t('activity.typeRequired')} value={draft.type} required placeholder={phrase('Search types')} options={typeOptions} onChange={value => updateType(value as ActivityDraft['type'])} />
          <SearchableSelect label={phrase('Status')} value={draft.status} placeholder={phrase('Search statuses')} options={statusOptions} onChange={value => updateStatus(value as Activity['status'])} />
          <label>{t('activity.startsRequired')}<input required type="datetime-local" value={draft.startsAtLocal} onChange={event => updateStart(event.target.value)} /></label>
          {draft.startTimeNeedsConfirmation && <p role="status" className="activity-start-time-confirmation">{t('activity.timeNeedsConfirmation')}</p>}
          {durationActivity && <DurationInput valueMinutes={draft.durationMinutes} onChange={updateDuration} />}
          <label className="activity-derived-end">{phrase('Ends')}<input aria-label={phrase('Ends')} type="datetime-local" value={localDateTimeFromUtc(derivedEndUtc)} readOnly /></label>
          <label>{phrase('Location')}<input maxLength={500} value={draft.location} onChange={event => updateDraft('location', event.target.value)} /></label>
          <div className="activity-coordinate-editor">
            <SearchableSelect label={t('activity.copyCoordinates')} value={coordinateSourceId} placeholder={phrase('Choose a located address')} selectedOption={referenceOption(coordinateSourceId, coordinateAddressOptions.find(address => address.id === coordinateSourceId)?.label, coordinateAddressLoading, phrase('Loading customer addresses…'), phrase('Address unavailable'))} options={coordinateAddressOptions.map(address => ({ value: address.id, label: address.label }))} loading={coordinateAddressLoading} error={coordinateAddressError} onChange={addressId => {
              setCoordinateSourceId(addressId)
              const source = coordinateAddressOptions.find(address => address.id === addressId && address.customerId === draft.customerId)
              if (source) { setCoordinatesInputValid(true); updateDraft('coordinates', { ...source.coordinates }) }
            }} />
            {!coordinateAddressLoading && !coordinateAddressError && formCustomerId && coordinateAddressOptions.length === 0 && <p className="field-hint" role="status">{phrase('This Customer has no saved address coordinates to copy.')}</p>}
            {coordinateAddressError && <button type="button" className="link-button inline-action" onClick={() => setCoordinateAddressAttempt(value => value + 1)}>{t('activity.retryAddressLookup')}</button>}
            <Suspense fallback={<p role="status">{phrase('Loading coordinate editor…')}</p>}><CoordinateEditor value={draft.coordinates} onChange={coordinates => { setCoordinatesInputValid(true); updateDraft('coordinates', coordinates) }} onValidityChange={setCoordinatesInputValid} tileLayerUrl={coordinateTiles.tileLayerUrl} tileAttribution={coordinateTiles.tileAttribution} idPrefix="activity-coordinates" /></Suspense>
          </div>
          <SearchableSelect label={t('activity.responsible')} value={draft.responsibleUserId} placeholder={phrase('Search responsible users')} selectedOption={referenceOption(draft.responsibleUserId, editingActivity?.responsibleUserId === draft.responsibleUserId ? editingActivity.responsibleUserDisplayName : activeUserSearchOptions.find(user => user.id === draft.responsibleUserId)?.displayName, false, phrase('Loading user…'), phrase('Unknown user'))} options={[{ value: '', label: phrase('No responsible user') }, ...activeUserSearchOptions.map(user => ({ value: user.id, label: user.displayName || phrase('Unknown user') }))]} onQueryChange={searchResponsibleUsers} onChange={value => updateDraft('responsibleUserId', value)} />
          <SearchableMultiSelect label={phrase('Contacts')} values={draft.contactIds} options={contacts.map(contact => ({ value: contact.id, label: `${contact.name}${contact.email ? ` (${contact.email})` : ''}` }))} onQueryChange={searchContacts} onChange={values => updateDraft('contactIds', values)} />
        </div></fieldset>
        <fieldset className="activity-form-block activity-form-notes"><legend>{t('activity.notes')}</legend><label>{t('activity.notes')}<textarea className="activity-notes-field" maxLength={20000} value={draft.notes} onChange={event => updateNotes(event.target.value)} /></label></fieldset>
        <fieldset className="activity-form-block activity-form-summary"><legend>{t('activity.summary')}</legend>
          <div className="activity-summary-tools">
            <button ref={summaryTriggerRef} type="button" className="secondary-button" onClick={event => openSummaryDialog(event.currentTarget)} disabled={aiSummaryAvailable !== true || summaryGenerating || formSubmitting || !draft.notes.trim()}>{summaryGenerating ? t('activity.summaryGenerating') : t('activity.generateWithAi')}</button>
          </div>
          <label>{t('activity.summary')}<textarea className="activity-summary-field" maxLength={2000} value={draft.summary} onChange={event => updateDraft('summary', event.target.value)} /></label>
          {aiSummaryAvailable === null && <p role="status" className="activity-summary-status">{phrase('Checking AI summary availability...')}</p>}
          {aiSummaryAvailable === false && <p role="status" className="activity-summary-status">{t('error.activityAiUnavailable')}</p>}
        </fieldset>
        {formError && <p role="alert" className="feedback error-feedback">{formError}</p>}<div className="record-actions"><button type="submit" disabled={formSubmitting}>{formSubmitting ? t('activity.saving') : t('activity.save')}</button><button type="button" className="secondary-button" disabled={formSubmitting} onClick={() => cancelForm(formTriggerRef.current)}>{t('common.cancel')}</button></div></form>}
    </EntityFormDialog>
    {summaryDialogOpen && <EntityFormDialog open size="md" className="activity-summary-dialog" title={t('activity.generateSummary')} description={t('activity.summaryDialogDescription')} isSubmitting={summaryGenerating} returnFocus={summaryTriggerRef.current} onRequestClose={closeSummaryDialog}>
      <div className="activity-summary-dialog-content">
        <div className="activity-summary-lengths" role="group" aria-label={t('activity.summaryLength')}>
          {SUMMARY_LENGTH_VALUES.map(value => <button key={value} type="button" className={summaryLength === value ? 'summary-length-active' : 'secondary-button'} aria-pressed={summaryLength === value} data-dialog-autofocus={summaryLength === value ? true : undefined} onClick={() => void generateSummary(value)} disabled={summaryGenerating || formSubmitting}>{t(value === 'SHORT' ? 'activity.summaryLength.short' : value === 'MEDIUM' ? 'activity.summaryLength.medium' : 'activity.summaryLength.long')}</button>)}
        </div>
        {summaryGenerating && <p role="status" className="activity-summary-status activity-summary-status-generating"><span className="activity-summary-spinner" aria-hidden="true" />{phrase('Generating summary...')}</p>}
        {summaryGenerating && <button type="button" className="link-button" onClick={cancelSummaryGeneration}>{phrase('Cancel generation')}</button>}
        {summaryError && <p role="alert" className="feedback error-feedback">{summaryError}</p>}
        {!summaryProposal && !summaryGenerating && !summaryError && <p className="activity-summary-status">{t('activity.summaryDraftHint')}</p>}
        {summaryProposal && <div className={`activity-summary-proposal${summaryProposal.stale ? ' is-stale' : ''}`} role="region" aria-label={t('activity.summaryProposal')}>
          <div className="activity-summary-proposal-header"><strong>{t('activity.summaryProposal')} ({t(summaryProposal.length === 'SHORT' ? 'activity.summaryLength.short' : summaryProposal.length === 'MEDIUM' ? 'activity.summaryLength.medium' : 'activity.summaryLength.long')})</strong>{summaryProposal.stale && <span role="status">{t('activity.summaryStale')}</span>}</div>
          <label>{t('activity.proposedSummary')}<textarea className="activity-summary-proposal-field" aria-label={t('activity.proposedSummary')} maxLength={2000} value={summaryProposal.text} disabled={summaryProposal.stale || summaryGenerating} onChange={event => setSummaryProposal(current => current ? { ...current, text: event.target.value } : current)} /></label>
          <div className="record-actions"><button type="button" onClick={acceptSummary} disabled={summaryProposal.stale || summaryGenerating}>{t('activity.acceptProposal')}</button><button type="button" className="secondary-button" onClick={discardSummaryProposal} disabled={summaryGenerating}>{phrase('Discard')}</button><button type="button" className="secondary-button" onClick={() => void generateSummary(summaryProposal.length)} disabled={summaryGenerating || formSubmitting}>{phrase('Regenerate')}</button></div>
        </div>}
      </div>
    </EntityFormDialog>}
    {deleteTarget && <ConfirmationDialog
      title={t('activity.deleteTitle')}
      description={<><p>{t('activity.deleteDescription')}</p><p>{t('activity.deleteDependencyInstruction')}</p>{deleteChecking && <p role="status">{t('activity.deleteCheckingDependencies')}</p>}</>}
      error={deleteDependencyMessage}
      confirmLabel={t('activity.delete')}
      confirmDisabled={!deleteDependenciesChecked || Boolean(deleteDependencyMessage)}
      confirmClassName="danger-action"
      busyLabel={deleteChecking ? t('activity.deleteCheckingDependencies') : t('activity.deleting')}
      returnFocus={null}
      isSubmitting={deleteSubmitting || deleteChecking}
      onCancel={() => { if (!deleteSubmitting && !deleteChecking) { setDeleteTarget(null); setDeleteDependencyMessage(null); setDeleteDependenciesChecked(false) } }}
      onConfirm={() => void confirmDelete()}
    />}
    {replaceSummaryOpen && <ConfirmationDialog title={t('activity.replaceTitle')} description={t('activity.replaceDescription')} confirmLabel={t('activity.replaceSummary')} returnFocus={null} onCancel={() => setReplaceSummaryOpen(false)} onConfirm={applySummaryProposal} />}
    {discardFormOpen && <ConfirmationDialog title={t('activity.discardTitle')} description={t('activity.discardDescription')} confirmLabel={t('common.discardChanges')} returnFocus={discardTrigger.current} onCancel={() => setDiscardFormOpen(false)} onConfirm={discardForm} />}
  </section>
}

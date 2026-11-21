import { useCallback, useEffect, useMemo, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import FullCalendar, { type CalendarRef } from '@fullcalendar/react'
import dayGridPlugin from '@fullcalendar/react/daygrid'
import interactionPlugin from '@fullcalendar/react/interaction'
import listPlugin from '@fullcalendar/react/list'
import timeGridPlugin from '@fullcalendar/react/timegrid'
import '@fullcalendar/react/skeleton.css'
import './CalendarPage.css'

type CalendarActivity = {
  id: string
  customerId: string
  title: string
  type: 'VISIT' | 'CALL' | 'EMAIL' | 'MEETING' | 'MESSAGE'
  status: 'PLANNED' | 'COMPLETED' | 'CANCELLED'
  startsAtUtc: string
  endsAtUtc: string | null
  responsibleUserId: string | null
  responsibleUserDisplayName: string | null
}

type CalendarPageResponse = {
  items: CalendarActivity[]
  nextCursor: string | null
  hasMore: boolean
}

type CalendarCommitment = {
  id: string
  customerId: string | null
  description: string
  category: 'TASK' | 'FOLLOW_UP' | 'DELIVERABLE' | 'OTHER'
  status: 'OPEN' | 'COMPLETED' | 'CANCELLED'
  dueDate: string
  assignedUserId: string
  assignedUserDisplayName: string | null
}

type CalendarCommitmentPageResponse = {
  items: CalendarCommitment[]
  nextCursor: string | null
  hasMore: boolean
}

type CustomerOption = { id: string; legalName: string; tradeName: string | null }
type ActiveUserOption = { id: string; displayName: string }
type CalendarRange = { fromUtc: string; toUtc: string; fromDate: string; toDate: string }
type CalendarQuery = {
  fromUtc: string
  toUtc: string
  customerId: string
  type: string
  status: string
  responsibleUserId: string
}
type CalendarEvent = {
  id: string
  title: string
  start: string
  end?: string
  allDay?: boolean
  extendedProps: {
    eventKind: 'ACTIVITY' | 'COMMITMENT'
    resourceId: string
    customerId: string | null
    activityType?: CalendarActivity['type']
    commitmentCategory?: CalendarCommitment['category']
    status: CalendarActivity['status'] | CalendarCommitment['status']
    dueDate?: string
    responsibleUserDisplayName?: string | null
    assignedUserDisplayName?: string | null
  }
}

type CalendarEventApi = {
  id: string
  title: string
  startStr: string
  endStr: string
  extendedProps: CalendarEvent['extendedProps']
}

type EventPreview = {
  id: string
  kind: 'Activity' | 'Commitment'
  title: string
  date: string
  status: string
  category: string | null
  owner: string | null
  left: number
  top: number
  pinned: boolean
}

export type CalendarPageProps = {
  onOpenActivity: (customerId: string, activityId: string) => void
  onCreateActivity: (localDate: string, optionalLocalTime?: string, startsAtUtc?: string) => void
}

const PAGE_SIZE = 100
const VIEW_OPTIONS = [
  { value: 'dayGridMonth', label: 'Month' },
  { value: 'timeGridWeek', label: 'Week' },
  { value: 'timeGridDay', label: 'Day' },
  { value: 'listWeek', label: 'Agenda' },
] as const

function initialCalendarView() {
  return window.matchMedia?.('(max-width: 680px)').matches ? 'listWeek' : 'dayGridMonth'
}

function activityToEvent(activity: CalendarActivity): CalendarEvent {
  return {
    id: `activity:${activity.id}`,
    title: activity.title,
    start: activity.startsAtUtc,
    ...(activity.endsAtUtc === null ? {} : { end: activity.endsAtUtc }),
    extendedProps: {
      eventKind: 'ACTIVITY',
      resourceId: activity.id,
      customerId: activity.customerId,
      activityType: activity.type,
      status: activity.status,
      responsibleUserDisplayName: activity.responsibleUserDisplayName,
    },
  }
}

function commitmentToEvent(commitment: CalendarCommitment): CalendarEvent {
  return {
    id: `commitment:${commitment.id}`,
    title: commitment.description,
    start: commitment.dueDate,
    allDay: true,
    extendedProps: {
      eventKind: 'COMMITMENT',
      resourceId: commitment.id,
      customerId: commitment.customerId,
      commitmentCategory: commitment.category,
      status: commitment.status,
      dueDate: commitment.dueDate,
      assignedUserDisplayName: commitment.assignedUserDisplayName,
    },
  }
}

export function toLocalDateSeed(value: Date) {
  const year = value.getFullYear()
  const month = String(value.getMonth() + 1).padStart(2, '0')
  const day = String(value.getDate()).padStart(2, '0')
  return `${year}-${month}-${day}`
}

export function toLocalTimeSeed(value: Date) {
  const hour = String(value.getHours()).padStart(2, '0')
  const minute = String(value.getMinutes()).padStart(2, '0')
  return `${hour}:${minute}`
}

function formatLocalCalendarDate(value: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  if (!match) return value
  return new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3])).toLocaleDateString()
}

function requestUrl(query: CalendarQuery, cursor?: string | null) {
  const parameters = new URLSearchParams({
    fromUtc: query.fromUtc,
    toUtc: query.toUtc,
    limit: String(PAGE_SIZE),
  })
  if (query.customerId) parameters.set('customerId', query.customerId)
  if (query.type) parameters.set('type', query.type)
  if (query.status) parameters.set('status', query.status)
  if (query.responsibleUserId) parameters.set('responsibleUserId', query.responsibleUserId)
  if (cursor) parameters.set('cursor', cursor)
  return `/api/v1/calendar/activities?${parameters.toString()}`
}

async function readCalendarPage(query: CalendarQuery, signal: AbortSignal, cursor?: string | null) {
  const response = await fetch(requestUrl(query, cursor), {
    credentials: 'same-origin',
    cache: 'no-store',
    signal,
  })
  if (!response.ok) throw new Error(`Calendar request failed (${response.status}).`)
  const body = await response.json() as CalendarPageResponse
  if (!Array.isArray(body.items) || typeof body.hasMore !== 'boolean' ||
      (body.nextCursor !== null && typeof body.nextCursor !== 'string')) {
    throw new Error('Calendar response is incomplete. Retry the request.')
  }
  if (body.hasMore && !body.nextCursor) {
    throw new Error('The calendar has more results but did not provide a continuation cursor.')
  }
  return body
}

function commitmentRequestUrl(range: CalendarRange, customerId: string, assignedUserId: string, cursor?: string | null) {
  const parameters = new URLSearchParams({ fromDate: range.fromDate, toDate: range.toDate, limit: String(PAGE_SIZE) })
  if (customerId) parameters.set('customerId', customerId)
  if (assignedUserId) parameters.set('assignedUserId', assignedUserId)
  if (cursor) parameters.set('cursor', cursor)
  return `/api/v1/calendar/commitments?${parameters.toString()}`
}

async function readCalendarCommitmentPage(
  range: CalendarRange,
  customerId: string,
  assignedUserId: string,
  signal: AbortSignal,
  cursor?: string | null,
) {
  const response = await fetch(commitmentRequestUrl(range, customerId, assignedUserId, cursor), {
    credentials: 'same-origin',
    cache: 'no-store',
    signal,
  })
  if (!response.ok) throw new Error(`Commitment calendar request failed (${response.status}).`)
  const body = await response.json() as CalendarCommitmentPageResponse
  if (!Array.isArray(body.items) || typeof body.hasMore !== 'boolean' ||
      (body.nextCursor !== null && typeof body.nextCursor !== 'string')) {
    throw new Error('The Commitment calendar response is incomplete. Retry the request.')
  }
  if (body.hasMore && !body.nextCursor) {
    throw new Error('The Commitment calendar has more results but did not provide a continuation cursor.')
  }
  return body
}

export function CalendarPage({ onOpenActivity, onCreateActivity }: CalendarPageProps) {
  const calendarRef = useRef<CalendarRef>(null)
  const activeController = useRef<AbortController | null>(null)
  const commitmentController = useRef<AbortController | null>(null)
  const generation = useRef(0)
  const commitmentGeneration = useRef(0)
  const loadingMoreRef = useRef(false)
  const loadingMoreCommitmentsRef = useRef(false)
  const [range, setRange] = useState<CalendarRange | null>(null)
  const [title, setTitle] = useState('Calendar')
  const [initialView] = useState(initialCalendarView)
  const [view, setView] = useState<string>(initialView)
  const [activities, setActivities] = useState<CalendarActivity[]>([])
  const [commitments, setCommitments] = useState<CalendarCommitment[]>([])
  const [includeCommitments, setIncludeCommitments] = useState(true)
  const [nextCursor, setNextCursor] = useState<string | null>(null)
  const [hasMore, setHasMore] = useState(false)
  const [commitmentNextCursor, setCommitmentNextCursor] = useState<string | null>(null)
  const [commitmentsHaveMore, setCommitmentsHaveMore] = useState(false)
  const [loading, setLoading] = useState(false)
  const [loadingMore, setLoadingMore] = useState(false)
  const [loadingCommitments, setLoadingCommitments] = useState(false)
  const [loadingMoreCommitments, setLoadingMoreCommitments] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [commitmentError, setCommitmentError] = useState<string | null>(null)
  const [moreError, setMoreError] = useState<string | null>(null)
  const [moreCommitmentError, setMoreCommitmentError] = useState<string | null>(null)
  const [retryVersion, setRetryVersion] = useState(0)
  const [commitmentRetryVersion, setCommitmentRetryVersion] = useState(0)
  const [customerSearch, setCustomerSearch] = useState('')
  const [customerOptions, setCustomerOptions] = useState<CustomerOption[]>([])
  const [customerOptionTotal, setCustomerOptionTotal] = useState(0)
  const [customerFilter, setCustomerFilter] = useState('')
  const [customerLookupError, setCustomerLookupError] = useState<string | null>(null)
  const [typeFilter, setTypeFilter] = useState('')
  const [statusFilter, setStatusFilter] = useState('')
  const [responsibleFilter, setResponsibleFilter] = useState('')
  const [activeUsers, setActiveUsers] = useState<ActiveUserOption[]>([])
  const [activeUsersIncomplete, setActiveUsersIncomplete] = useState(false)
  const [activeUsersError, setActiveUsersError] = useState<string | null>(null)

  const query = useMemo<CalendarQuery | null>(() => range === null ? null : ({
    fromUtc: range.fromUtc,
    toUtc: range.toUtc,
    customerId: customerFilter,
    type: typeFilter,
    status: statusFilter,
    responsibleUserId: responsibleFilter,
  }), [range, customerFilter, typeFilter, statusFilter, responsibleFilter])

  useEffect(() => {
    const controller = new AbortController()
    const currentGeneration = ++generation.current
    activeController.current?.abort()
    activeController.current = controller
    setActivities([])
    setNextCursor(null)
    setHasMore(false)
    setLoadingMore(false)
    loadingMoreRef.current = false
    setMoreError(null)
    setError(null)
    if (!query) return () => controller.abort()

    setLoading(true)
    void readCalendarPage(query, controller.signal).then(page => {
      if (generation.current !== currentGeneration) return
      setActivities(page.items)
      setNextCursor(page.nextCursor)
      setHasMore(page.hasMore)
    }).catch(requestError => {
      if (controller.signal.aborted || generation.current !== currentGeneration) return
      setError(requestError instanceof Error ? requestError.message : 'Could not load the calendar.')
    }).finally(() => {
      if (generation.current === currentGeneration) setLoading(false)
    })

    return () => controller.abort()
  }, [query, retryVersion])

  useEffect(() => {
    commitmentController.current?.abort()
    const controller = new AbortController()
    const currentGeneration = ++commitmentGeneration.current
    commitmentController.current = controller
    loadingMoreCommitmentsRef.current = false
    setLoadingMoreCommitments(false)
    setCommitments([])
    setCommitmentNextCursor(null)
    setCommitmentsHaveMore(false)
    setCommitmentError(null)
    if (!includeCommitments || !range) {
      setLoadingCommitments(false)
      return () => controller.abort()
    }

    setLoadingCommitments(true)
    void readCalendarCommitmentPage(range, customerFilter, responsibleFilter, controller.signal).then(page => {
      if (controller.signal.aborted || commitmentGeneration.current !== currentGeneration) return
      setCommitments(page.items)
      setCommitmentNextCursor(page.nextCursor)
      setCommitmentsHaveMore(page.hasMore)
    }).catch(requestError => {
      if (controller.signal.aborted || commitmentGeneration.current !== currentGeneration) return
      setCommitmentError(requestError instanceof Error ? requestError.message : 'Could not load calendar Commitments.')
    }).finally(() => {
      if (commitmentGeneration.current === currentGeneration) setLoadingCommitments(false)
    })

    return () => controller.abort()
  }, [range, includeCommitments, customerFilter, responsibleFilter, commitmentRetryVersion])

  useEffect(() => {
    let active = true
    const timer = window.setTimeout(async () => {
      const search = customerSearch.trim()
      if (search.length < 2) {
        setCustomerOptions([])
        setCustomerOptionTotal(0)
        setCustomerLookupError(null)
        return
      }
      const controller = new AbortController()
      try {
        const parameters = new URLSearchParams({ q: search, page: '1', pageSize: '25', sort: 'relevance' })
        const response = await fetch(`/api/v1/customers?${parameters}`, {
          credentials: 'same-origin',
          cache: 'no-store',
          signal: controller.signal,
        })
        if (!response.ok) throw new Error(`Customer search failed (${response.status}).`)
        const result = await response.json() as { items?: CustomerOption[]; total?: number }
        if (active) {
          setCustomerOptions(Array.isArray(result.items) ? result.items : [])
          setCustomerOptionTotal(typeof result.total === 'number' ? result.total : 0)
          setCustomerLookupError(null)
        }
      } catch (searchError) {
        if (active && !controller.signal.aborted) {
          setCustomerOptions([])
          setCustomerOptionTotal(0)
          setCustomerLookupError(searchError instanceof Error ? searchError.message : 'Customer search is unavailable.')
        }
      }
    }, 250)
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [customerSearch])

  useEffect(() => {
    const controller = new AbortController()
    void fetch('/api/v1/users/active?page=1&pageSize=100', {
      credentials: 'same-origin',
      cache: 'no-store',
      signal: controller.signal,
    }).then(async response => {
      if (!response.ok) throw new Error(`Responsible-user filter failed (${response.status}).`)
      return await response.json() as { items?: ActiveUserOption[]; total?: number }
    }).then(result => {
      if (controller.signal.aborted) return
      setActiveUsers(Array.isArray(result.items) ? result.items : [])
      setActiveUsersIncomplete(typeof result.total === 'number' && result.total > 100)
    }).catch(requestError => {
      if (!controller.signal.aborted) setActiveUsersError(requestError instanceof Error ? requestError.message : 'Responsible-user filter is unavailable.')
    })
    return () => controller.abort()
  }, [])

  const handleDatesSet = useCallback((info: { start: Date; end: Date; view: { title: string; type: string } }) => {
    setTitle(info.view.title)
    setView(info.view.type)
    const nextRange = {
      fromUtc: info.start.toISOString(),
      toUtc: info.end.toISOString(),
      fromDate: toLocalDateSeed(info.start),
      toDate: toLocalDateSeed(info.end),
    }
    setRange(current => current?.fromUtc === nextRange.fromUtc && current.toUtc === nextRange.toUtc &&
      current.fromDate === nextRange.fromDate && current.toDate === nextRange.toDate ? current : nextRange)
  }, [])

  const loadNextPage = useCallback(async () => {
    if (!query || !nextCursor || loadingMoreRef.current) return
    const currentGeneration = generation.current
    const controller = new AbortController()
    activeController.current?.abort()
    activeController.current = controller
    loadingMoreRef.current = true
    setLoadingMore(true)
    setMoreError(null)
    try {
      const page = await readCalendarPage(query, controller.signal, nextCursor)
      if (controller.signal.aborted || generation.current !== currentGeneration) return
      setActivities(current => {
        const seen = new Set(current.map(item => item.id))
        return [...current, ...page.items.filter(item => !seen.has(item.id))]
      })
      setNextCursor(page.nextCursor)
      setHasMore(page.hasMore)
    } catch (requestError) {
      if (!controller.signal.aborted && generation.current === currentGeneration) {
        setMoreError(requestError instanceof Error ? requestError.message : 'Could not load more activities.')
      }
    } finally {
      loadingMoreRef.current = false
      if (generation.current === currentGeneration) setLoadingMore(false)
    }
  }, [query, nextCursor])

  const loadNextCommitmentPage = useCallback(async () => {
    if (!includeCommitments || !range || !commitmentNextCursor || loadingMoreCommitmentsRef.current) return
    const currentGeneration = commitmentGeneration.current
    const controller = new AbortController()
    commitmentController.current?.abort()
    commitmentController.current = controller
    loadingMoreCommitmentsRef.current = true
    setLoadingMoreCommitments(true)
    setMoreCommitmentError(null)
    try {
      const page = await readCalendarCommitmentPage(range, customerFilter, responsibleFilter, controller.signal, commitmentNextCursor)
      if (controller.signal.aborted || commitmentGeneration.current !== currentGeneration) return
      setCommitments(current => {
        const seen = new Set(current.map(item => item.id))
        return [...current, ...page.items.filter(item => !seen.has(item.id))]
      })
      setCommitmentNextCursor(page.nextCursor)
      setCommitmentsHaveMore(page.hasMore)
    } catch (requestError) {
      if (!controller.signal.aborted && commitmentGeneration.current === currentGeneration) {
        setMoreCommitmentError(requestError instanceof Error ? requestError.message : 'Could not load more Commitments.')
      }
    } finally {
      loadingMoreCommitmentsRef.current = false
      if (commitmentGeneration.current === currentGeneration) setLoadingMoreCommitments(false)
    }
  }, [includeCommitments, range, customerFilter, responsibleFilter, commitmentNextCursor])

  const events = useMemo(() => [
    ...activities.map(activityToEvent),
    ...(includeCommitments ? commitments.map(commitmentToEvent) : []),
  ], [activities, commitments, includeCommitments])
  const [eventPreview, setEventPreview] = useState<EventPreview | null>(null)
  const previewCloseTimer = useRef<number | undefined>(undefined)
  const longPressTimer = useRef<number | undefined>(undefined)
  const longPressStart = useRef<{ x: number; y: number } | null>(null)
  const suppressNextEventClick = useRef(false)
  const clearSuppressionTimer = useRef<number | undefined>(undefined)
  const timezone = useMemo(() => Intl.DateTimeFormat().resolvedOptions().timeZone || 'Local browser time', [])

  function showEventPreview(event: CalendarEventApi, target: HTMLElement, pinned: boolean) {
    window.clearTimeout(previewCloseTimer.current)
    const rectangle = target.getBoundingClientRect()
    const width = Math.min(320, Math.max(240, window.innerWidth - 16))
    const estimatedHeight = 210
    const left = Math.max(8, Math.min(rectangle.left, window.innerWidth - width - 8))
    const top = rectangle.bottom + estimatedHeight + 8 <= window.innerHeight
      ? rectangle.bottom + 8
      : Math.max(8, rectangle.top - estimatedHeight - 8)
    const props = event.extendedProps
    const isCommitment = props.eventKind === 'COMMITMENT'
    const eventDate = isCommitment
      ? formatLocalCalendarDate(props.dueDate ?? event.startStr)
      : `${new Date(event.startStr).toLocaleString()}${event.endStr ? ` – ${new Date(event.endStr).toLocaleTimeString()}` : ''}`
    setEventPreview({
      id: event.id,
      kind: isCommitment ? 'Commitment' : 'Activity',
      title: event.title,
      date: eventDate,
      status: props.status,
      category: isCommitment ? (props.commitmentCategory ?? null) : (props.activityType ?? null),
      owner: isCommitment ? (props.assignedUserDisplayName ?? null) : (props.responsibleUserDisplayName ?? null),
      left,
      top,
      pinned,
    })
  }

  function schedulePreviewClose(eventId: string) {
    window.clearTimeout(previewCloseTimer.current)
    previewCloseTimer.current = window.setTimeout(() => {
      setEventPreview(current => current?.id === eventId && !current.pinned ? null : current)
    }, 180)
  }

  function beginTouchPreview(event: CalendarEventApi, target: HTMLElement, pointerType: string, clientX: number, clientY: number) {
    if (pointerType !== 'touch') return
    window.clearTimeout(longPressTimer.current)
    longPressStart.current = { x: clientX, y: clientY }
    longPressTimer.current = window.setTimeout(() => {
      suppressNextEventClick.current = true
      window.clearTimeout(clearSuppressionTimer.current)
      clearSuppressionTimer.current = window.setTimeout(() => { suppressNextEventClick.current = false }, 1200)
      showEventPreview(event, target, true)
    }, 550)
  }

  function moveTouchPreview(pointerType: string, clientX: number, clientY: number) {
    if (pointerType !== 'touch' || !longPressStart.current) return
    if (Math.hypot(clientX - longPressStart.current.x, clientY - longPressStart.current.y) > 10) {
      window.clearTimeout(longPressTimer.current)
      longPressStart.current = null
    }
  }

  function endTouchPreview() {
    window.clearTimeout(longPressTimer.current)
    longPressStart.current = null
  }

  function changeView(nextView: string) {
    calendarRef.current?.getApi().changeView(nextView)
  }

  function moveCalendar(action: 'prev' | 'next' | 'today') {
    calendarRef.current?.getApi()[action]()
  }

  return (
    <main className="calendar-page" aria-labelledby="calendar-heading">
      <header className="calendar-heading-row">
        <div>
          <h1 id="calendar-heading">Calendar</h1>
          <p>Shared Activities and Commitments in your local time zone: <strong>{timezone}</strong>.</p>
          <button type="button" onClick={() => onCreateActivity(toLocalDateSeed(new Date()))}>Create activity</button>
        </div>
        <div className="calendar-navigation" aria-label="Calendar navigation">
          <button type="button" onClick={() => moveCalendar('prev')} aria-label="Previous period">‹</button>
          <button type="button" onClick={() => moveCalendar('today')}>Today</button>
          <button type="button" onClick={() => moveCalendar('next')} aria-label="Next period">›</button>
          <strong aria-live="polite">{title}</strong>
        </div>
      </header>

      <section className="calendar-filters" aria-label="Calendar filters">
        <div className="calendar-customer-filter">
          <label htmlFor="calendar-customer-search">Customer</label>
          <input
            id="calendar-customer-search"
            type="search"
            value={customerSearch}
            onChange={event => {
              setCustomerSearch(event.target.value)
              setCustomerFilter('')
            }}
            placeholder="Search by customer name"
            autoComplete="off"
          />
          {customerOptions.length > 0 && (
            <label className="calendar-search-results" htmlFor="calendar-customer-result">
              <span className="sr-only">Customer search results</span>
              <select
                id="calendar-customer-result"
                value={customerFilter}
                onChange={event => {
                  const selected = customerOptions.find(option => option.id === event.target.value)
                  setCustomerFilter(selected?.id ?? '')
                  if (selected) setCustomerSearch(selected.tradeName ? `${selected.legalName} (${selected.tradeName})` : selected.legalName)
                }}
              >
                <option value="">Choose a customer</option>
                {customerOptions.map(customer => (
                  <option key={customer.id} value={customer.id}>
                    {customer.tradeName ? `${customer.legalName} (${customer.tradeName})` : customer.legalName}
                  </option>
                ))}
              </select>
            </label>
          )}
          {customerOptionTotal > customerOptions.length && (
            <span className="calendar-filter-help" role="status">
              Showing {customerOptions.length} of {customerOptionTotal} matches; refine the search to narrow results.
            </span>
          )}
          {customerFilter && <button type="button" onClick={() => { setCustomerFilter(''); setCustomerSearch('') }}>Clear customer</button>}
          {customerLookupError && <span className="calendar-filter-help" role="status">{customerLookupError}</span>}
        </div>

        <label>
          Activity type
          <select value={typeFilter} onChange={event => setTypeFilter(event.target.value)}>
            <option value="">All types</option>
            <option value="VISIT">Visit</option>
            <option value="CALL">Call</option>
            <option value="EMAIL">Email</option>
            <option value="MEETING">Meeting</option>
            <option value="MESSAGE">Message</option>
          </select>
        </label>
        <label>
          Activity status
          <select value={statusFilter} onChange={event => setStatusFilter(event.target.value)}>
            <option value="">All statuses</option>
            <option value="PLANNED">Planned</option>
            <option value="COMPLETED">Completed</option>
            <option value="CANCELLED">Cancelled</option>
          </select>
        </label>
        <label className="calendar-commitment-toggle">
          <input type="checkbox" checked={includeCommitments} onChange={event => setIncludeCommitments(event.target.checked)} />
          Show Commitments
        </label>
        <label>
          Responsible user
          <select value={responsibleFilter} onChange={event => setResponsibleFilter(event.target.value)}>
            <option value="">All responsible users</option>
            {activeUsers.map(user => <option key={user.id} value={user.id}>{user.displayName}</option>)}
          </select>
          {activeUsersIncomplete && <span className="calendar-filter-help">Showing the first 100 active users.</span>}
          {activeUsersError && <span className="calendar-filter-help" role="status">{activeUsersError}</span>}
        </label>
        <div className="calendar-view-switcher" role="group" aria-label="Calendar view">
          {VIEW_OPTIONS.map(option => (
            <button key={option.value} type="button" aria-pressed={view === option.value} onClick={() => changeView(option.value)}>
              {option.label}
            </button>
          ))}
        </div>
      </section>

      {(loading || loadingCommitments) && <p className="calendar-status" role="status">Updating calendar events…</p>}
      {error && <div className="calendar-error" role="alert"><span>{error}</span><button type="button" onClick={() => setRetryVersion(value => value + 1)}>Retry</button></div>}
      {commitmentError && <div className="calendar-error" role="alert"><span>{commitmentError}</span><button type="button" onClick={() => setCommitmentRetryVersion(value => value + 1)}>Retry Commitments</button></div>}
      {!loading && !loadingCommitments && !error && !commitmentError && activities.length === 0 && commitments.length === 0 &&
        <p className="calendar-status" role="status">No calendar events in this period.</p>}

      <div className="calendar-grid" aria-label="Shared calendar">
        <FullCalendar
          ref={calendarRef}
          plugins={[dayGridPlugin, timeGridPlugin, listPlugin, interactionPlugin]}
          initialView={initialView}
          timeZone="local"
          headerToolbar={false}
          height="auto"
          events={events}
          editable={false}
          selectable={false}
          datesSet={handleDatesSet}
          dateClick={info => {
            const localDate = toLocalDateSeed(info.date)
            const isTimedView = info.view.type === 'timeGridWeek' || info.view.type === 'timeGridDay'
            const hasTimedSlot = isTimedView && !info.allDay
            onCreateActivity(
              localDate,
              hasTimedSlot ? toLocalTimeSeed(info.date) : undefined,
              hasTimedSlot ? info.date.toISOString() : undefined,
            )
          }}
          eventClick={info => {
            if (suppressNextEventClick.current) {
              suppressNextEventClick.current = false
              window.clearTimeout(clearSuppressionTimer.current)
              info.jsEvent.preventDefault()
              return
            }
            const event = info.event as unknown as CalendarEventApi
            const props = event.extendedProps
            if (props.eventKind === 'ACTIVITY' && typeof props.customerId === 'string' && props.customerId.length > 0) {
              onOpenActivity(props.customerId, props.resourceId)
              return
            }
            showEventPreview(event, info.el, true)
          }}
          eventClass={arg => `calendar-event-${String(arg.event.extendedProps.eventKind ?? 'activity').toLowerCase()} calendar-event-${String(arg.event.extendedProps.status ?? 'unknown').toLowerCase()}`}
          eventContent={arg => (
            (() => {
              const event = arg.event as unknown as CalendarEventApi
              const props = event.extendedProps
              const isCommitment = props.eventKind === 'COMMITMENT'
              return <div
                className={`calendar-mini-card ${isCommitment ? 'calendar-mini-card-commitment' : 'calendar-mini-card-activity'}`}
                role="group"
                tabIndex={0}
                aria-label={`${isCommitment ? 'Commitment' : 'Activity'}: ${event.title}`}
                onMouseEnter={event => showEventPreview(arg.event as unknown as CalendarEventApi, event.currentTarget, false)}
                onMouseLeave={() => schedulePreviewClose(arg.event.id)}
                onFocus={event => showEventPreview(arg.event as unknown as CalendarEventApi, event.currentTarget, false)}
                onBlur={() => schedulePreviewClose(arg.event.id)}
                onPointerDown={event => beginTouchPreview(arg.event as unknown as CalendarEventApi, event.currentTarget, event.pointerType, event.clientX, event.clientY)}
                onPointerMove={event => moveTouchPreview(event.pointerType, event.clientX, event.clientY)}
                onPointerUp={endTouchPreview}
                onPointerCancel={endTouchPreview}
                onTouchStart={event => {
                  const touch = event.touches[0]
                  if (touch) beginTouchPreview(arg.event as unknown as CalendarEventApi, event.currentTarget, 'touch', touch.clientX, touch.clientY)
                }}
                onTouchMove={event => {
                  const touch = event.touches[0]
                  if (touch) moveTouchPreview('touch', touch.clientX, touch.clientY)
                }}
                onTouchEnd={endTouchPreview}
                onTouchCancel={endTouchPreview}
                onContextMenu={event => event.preventDefault()}
              >
                <span className="calendar-mini-card-kind">{isCommitment ? 'Commitment' : (props.activityType ?? 'Activity')}</span>
                {arg.timeText && <span className="calendar-mini-card-time">{arg.timeText}</span>}
                <strong>{event.title}</strong>
                <span className="calendar-mini-card-status">{props.status}</span>
              </div>
            })()
          )}
        />
      </div>

      {eventPreview && <aside
        className="calendar-event-preview"
        role={eventPreview.pinned ? 'dialog' : 'tooltip'}
        aria-label={`${eventPreview.kind} details`}
        style={{ left: eventPreview.left, top: eventPreview.top }}
        onMouseEnter={() => window.clearTimeout(previewCloseTimer.current)}
        onMouseLeave={() => schedulePreviewClose(eventPreview.id)}
      >
        {eventPreview.pinned && <button type="button" className="calendar-event-preview-close" aria-label="Close event preview" onClick={() => setEventPreview(null)}>×</button>}
        <strong className="calendar-event-preview-title">{eventPreview.title}</strong>
        <p>{eventPreview.kind}{eventPreview.category ? ` · ${eventPreview.category}` : ''} · {eventPreview.status}</p>
        <p>{eventPreview.kind === 'Commitment' ? 'Due' : 'When'}: {eventPreview.date}</p>
        {eventPreview.owner && <p>{eventPreview.kind === 'Commitment' ? 'Assigned to' : 'Responsible'}: {eventPreview.owner}</p>}
      </aside>}

      {hasMore && (
        <div className="calendar-pagination">
          <p>{activities.length} activities loaded. More activities are available.</p>
          <button type="button" onClick={() => void loadNextPage()} disabled={loadingMore || !nextCursor}>
            {loadingMore ? 'Loading…' : 'Load more activities'}
          </button>
          {moreError && <span role="alert">{moreError}</span>}
        </div>
      )}
      {includeCommitments && commitmentsHaveMore && (
        <div className="calendar-pagination">
          <p>{commitments.length} Commitments loaded. More are available.</p>
          <button type="button" onClick={() => void loadNextCommitmentPage()} disabled={loadingMoreCommitments || !commitmentNextCursor}>
            {loadingMoreCommitments ? 'Loading…' : 'Load more Commitments'}
          </button>
          {moreCommitmentError && <span role="alert">{moreCommitmentError}</span>}
        </div>
      )}
    </main>
  )
}

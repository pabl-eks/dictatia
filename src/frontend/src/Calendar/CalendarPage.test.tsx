import { createElement, useEffect, useImperativeHandle, useRef, type ReactNode, type Ref } from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { CalendarPage, formatCalendarDayNumber, toLocalDateSeed, toLocalTimeSeed } from './CalendarPage'
import App from '../App'
import { serverStateCache } from '../serverStateCache'

type CalendarMockEvent = {
  id: string
  title: string
  start: string
  end?: string
  allDay?: boolean
  extendedProps: {
    eventKind: 'ACTIVITY' | 'COMMITMENT'
    resourceId: string
    customerId: string | null
    activityType?: string
    commitmentCategory?: string
    status: string
    dueDate?: string
    responsibleUserDisplayName?: string | null
    assignedUserDisplayName?: string | null
  }
}

type CalendarEventApiMock = CalendarMockEvent & { startStr: string; endStr: string }

type CalendarMockProps = {
  initialView: string
  initialDate?: string
  ref?: Ref<{ getApi: () => { getDate: () => Date } }>
  firstDay: number
  events: CalendarMockEvent[]
  dayCellClass: (arg: { date: Date; isOther: boolean; isToday: boolean }) => string
  dayCellTopContent: (arg: { date: Date; dayNumberText: string; isOther: boolean; isToday: boolean }) => ReactNode
  dayCellTopInnerClass: (arg: { date: Date; isOther: boolean; isToday: boolean }) => string
  eventContent: (arg: { event: CalendarEventApiMock; timeText: string }) => ReactNode
  datesSet: (info: { start: Date; end: Date; view: { title: string; type: string } }) => void
  dateClick: (info: { date: Date; allDay: boolean; view: { type: string } }) => void
  eventClick: (info: { event: CalendarEventApiMock; el: HTMLElement; jsEvent: { preventDefault: () => void } }) => void
}

vi.mock('@fullcalendar/react', () => ({
  default: (props: CalendarMockProps) => {
    const anchor = useRef(props.initialDate ? new Date(props.initialDate + 'T12:00:00') : new Date(2026, 2, 29))
    useImperativeHandle(props.ref, () => ({ getApi: () => ({ getDate: () => anchor.current }) }))
    useEffect(() => {
      props.datesSet({
        start: new Date('2026-03-28T23:00:00Z'),
        end: new Date('2026-03-29T22:00:00Z'),
        view: { title: 'March 29, 2026', type: 'dayGridMonth' },
      })
    }, [])

    const todayCell = { date: new Date(2026, 10, 25), dayNumberText: '25', isOther: false, isToday: true }
    const outsideMonthCell = { date: new Date(2026, 9, 1), dayNumberText: '1', isOther: true, isToday: false }
    return createElement('div', { 'data-testid': 'calendar-mock', 'data-initial-view': props.initialView, 'data-initial-date': props.initialDate, 'data-first-day': props.firstDay }, [
      createElement('div', { key: 'today-cell', 'data-testid': 'calendar-today-cell', className: props.dayCellClass(todayCell) },
        createElement('span', { className: props.dayCellTopInnerClass(todayCell) }, props.dayCellTopContent(todayCell))),
      createElement('div', { key: 'outside-month-cell', 'data-testid': 'calendar-outside-month-cell', className: props.dayCellClass(outsideMonthCell) },
        createElement('span', { className: props.dayCellTopInnerClass(outsideMonthCell) }, props.dayCellTopContent(outsideMonthCell))),
      createElement('button', {
        key: 'next-range',
        onClick: () => props.datesSet({
          start: new Date('2026-03-29T22:00:00Z'),
          end: new Date('2026-03-30T22:00:00Z'),
          view: { title: 'March 30, 2026', type: 'dayGridMonth' },
        }),
      }, 'Next calendar range'),
      createElement('button', {
        key: 'fall-range',
        onClick: () => {
          anchor.current = new Date(2026, 9, 25)
          props.datesSet({
            start: new Date('2026-10-24T22:00:00Z'),
            end: new Date('2026-10-25T23:00:00Z'),
            view: { title: 'October 25, 2026', type: 'timeGridDay' },
          })
        },
      }, 'Set fall range'),
      createElement('button', {
        key: 'month-date',
        onClick: () => props.dateClick({ date: new Date(2026, 10, 18, 0, 0), allDay: true, view: { type: 'dayGridMonth' } }),
      }, 'Click month date'),
      createElement('button', {
        key: 'timed-date',
        onClick: () => props.dateClick({ date: new Date(2026, 10, 18, 10, 30), allDay: false, view: { type: 'timeGridDay' } }),
      }, 'Click timed slot'),
      createElement('button', {
        key: 'fall-slot',
        onClick: () => props.dateClick({ date: new Date('2026-10-25T00:30:00Z'), allDay: false, view: { type: 'timeGridDay' } }),
      }, 'Click fall-back slot'),
      ...props.events.map(event => {
        const eventApi: CalendarEventApiMock = { ...event, startStr: event.start, endStr: event.end ?? '' }
        return createElement('button', {
          key: event.id,
          type: 'button',
          'aria-label': event.title,
          'data-all-day': String(event.allDay ?? false),
          onClick: () => props.eventClick({ event: eventApi, el: document.body, jsEvent: { preventDefault: vi.fn() } }),
        }, props.eventContent({ event: eventApi, timeText: '' }))
      }),
    ])
  },
}))
vi.mock('@fullcalendar/react/daygrid', () => ({ default: {} }))
vi.mock('@fullcalendar/react/timegrid', () => ({ default: {} }))
vi.mock('@fullcalendar/react/list', () => ({ default: {} }))
vi.mock('@fullcalendar/react/interaction', () => ({ default: {} }))

function jsonResponse(value: unknown, status = 200) {
  return new Response(JSON.stringify(value), { status })
}

function calendarResponse(items: unknown[], nextCursor: string | null = null, hasMore = false) {
  return { items, nextCursor, hasMore }
}

function activity(id: string, title: string) {
  return {
    id,
    customerId: `customer-${id}`,
    title,
    type: 'VISIT',
    status: 'PLANNED',
    startsAtUtc: '2026-03-29T10:00:00Z',
    endsAtUtc: null,
    responsibleUserId: null,
    responsibleUserDisplayName: null,
  }
}

function commitment(id: string, description: string, dueDate: string) {
  return {
    id,
    customerId: `customer-${id}`,
    description,
    category: 'DELIVERABLE',
    status: 'OPEN',
    dueDate,
    assignedUserId: `user-${id}`,
    assignedUserDisplayName: 'Calendar Owner',
  }
}

function setupFetch(
  calendarResponseHandler: (url: string) => Promise<Response> | Response,
  commitmentResponseHandler: (url: string) => Promise<Response> | Response = () => jsonResponse(calendarResponse([])),
  customerResponseHandler: (url: string) => Promise<Response> | Response = () => jsonResponse({ items: [] }),
) {
  const fetchMock = vi.spyOn(globalThis, 'fetch').mockImplementation(input => {
    const url = String(input)
    if (url.startsWith('/api/v1/users/active?')) return Promise.resolve(jsonResponse({ items: [], total: 0 }))
    if (url.startsWith('/api/v1/customers?')) return Promise.resolve(customerResponseHandler(url))
    if (url.startsWith('/api/v1/calendar/activities?')) return Promise.resolve(calendarResponseHandler(url))
    if (url.startsWith('/api/v1/calendar/commitments?')) return Promise.resolve(commitmentResponseHandler(url))
    throw new Error(`Unexpected request: ${url}`)
  })
  return fetchMock
}

describe('CalendarPage', () => {
  afterEach(() => {
    cleanup()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('labels the first day with a three-letter month abbreviation in the selected locale', () => {
    expect(formatCalendarDayNumber(new Date(2026, 9, 1), '1', 'es-ES')).toBe('1 oct')
    expect(formatCalendarDayNumber(new Date(2026, 10, 1), '1', 'es-ES')).toBe('1 nov')
    expect(formatCalendarDayNumber(new Date(2026, 7, 1), '1', 'es-ES')).toBe('1 ago')
    expect(formatCalendarDayNumber(new Date(2026, 7, 1), '1', 'en')).toBe('1 Aug')
    expect(formatCalendarDayNumber(new Date(2026, 7, 2), '2', 'es-ES')).toBe('2')
  })

  it('highlights today and visually distinguishes dates from adjacent months', async () => {
    setupFetch(() => jsonResponse(calendarResponse([])))
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    const todayCell = screen.getByTestId('calendar-today-cell')
    expect(todayCell).toHaveClass('calendar-day-today')
    expect(todayCell.querySelector('.calendar-day-number')).toHaveClass('calendar-day-number-today')
    expect(todayCell).toHaveTextContent('25')

    const outsideMonthCell = screen.getByTestId('calendar-outside-month-cell')
    expect(outsideMonthCell).toHaveClass('calendar-day-outside-month')
    expect(outsideMonthCell.querySelector('.calendar-day-number')).toHaveClass('calendar-day-number-outside-month')
    expect(outsideMonthCell).toHaveTextContent('1 Oct')
  })

  it('uses the visible local interval as instants across a 23-hour DST day and opens the exact Activity', async () => {
    const openActivity = vi.fn()
    const fetchMock = setupFetch(() => jsonResponse(calendarResponse([activity('activity-7', 'Visit seven')])))
    render(<CalendarPage onOpenActivity={openActivity} onCreateActivity={vi.fn()} />)
    expect(screen.getByTestId('calendar-mock')).toHaveAttribute('data-first-day', '1')

    const event = await screen.findByRole('button', { name: 'Visit seven' })
    const calendarCall = fetchMock.mock.calls.find(([input]) => String(input).startsWith('/api/v1/calendar/activities?'))
    expect(calendarCall).toBeDefined()
    const url = new URL(String(calendarCall![0]), 'http://localhost')
    expect(url.searchParams.get('fromUtc')).toBe('2026-03-28T23:00:00.000Z')
    expect(url.searchParams.get('toUtc')).toBe('2026-03-29T22:00:00.000Z')
    expect(new Date(url.searchParams.get('toUtc')!).getTime() - new Date(url.searchParams.get('fromUtc')!).getTime()).toBe(23 * 60 * 60 * 1000)
    expect(fetchMock.mock.calls.find(([input]) => String(input).startsWith('/api/v1/calendar/activities?'))?.[1]).toMatchObject({ cache: 'no-store' })

    fireEvent.click(event)
    expect(openActivity).toHaveBeenCalledWith('customer-activity-7', 'activity-7')
  })

  it('preserves the 25-hour autumn calendar day and distinct API instants', async () => {
    const fallActivities = [
      { ...activity('summer-offset', 'First local 02:30'), startsAtUtc: '2026-10-25T00:30:00Z' },
      { ...activity('winter-offset', 'Second local 02:30'), startsAtUtc: '2026-10-25T01:30:00Z' },
    ]
    const fetchMock = setupFetch(() => jsonResponse(calendarResponse(fallActivities)))
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)
    fireEvent.click(screen.getByRole('button', { name: 'Set fall range' }))

    expect(await screen.findByRole('button', { name: 'First local 02:30' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Second local 02:30' })).toBeInTheDocument()
    const urls = fetchMock.mock.calls.map(([input]) => String(input)).filter(url => url.startsWith('/api/v1/calendar/activities?'))
    const fallUrl = new URL(urls[urls.length - 1], 'http://localhost')
    expect(fallUrl.searchParams.get('fromUtc')).toBe('2026-10-24T22:00:00.000Z')
    expect(fallUrl.searchParams.get('toUtc')).toBe('2026-10-25T23:00:00.000Z')
    expect(new Date(fallUrl.searchParams.get('toUtc')!).getTime() - new Date(fallUrl.searchParams.get('fromUtc')!).getTime()).toBe(25 * 60 * 60 * 1000)
    expect(new Date(fallActivities[0].startsAtUtc).getTime()).not.toBe(new Date(fallActivities[1].startsAtUtc).getTime())
  })

  it('creates from month dates without a placeholder time and seeds an editable time slot in week/day views', async () => {
    setupFetch(() => jsonResponse(calendarResponse([])))
    const createActivity = vi.fn()
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={createActivity} />)

    fireEvent.click(screen.getByRole('button', { name: 'Click month date' }))
    fireEvent.click(screen.getByRole('button', { name: 'Click timed slot' }))
    fireEvent.click(screen.getByRole('button', { name: 'Click fall-back slot' }))

    const state = expect.objectContaining({ date: '2026-03-29', view: 'dayGridMonth' })
    expect(createActivity).toHaveBeenNthCalledWith(1, '2026-11-18', undefined, undefined, state)
    const timedSlot = new Date(2026, 10, 18, 10, 30)
    expect(createActivity).toHaveBeenNthCalledWith(2, '2026-11-18', toLocalTimeSeed(timedSlot), timedSlot.toISOString(), state)
    const fallSlot = new Date('2026-10-25T00:30:00Z')
    expect(createActivity).toHaveBeenNthCalledWith(3, toLocalDateSeed(fallSlot), toLocalTimeSeed(fallSlot), '2026-10-25T00:30:00.000Z', state)
  })

  it.each([false, true])('returns from activity cancellation to the same calendar and filters (dirty=%s)', async dirty => {
    serverStateCache.clear()
    window.history.replaceState({}, '', '/calendar')
    const fetcher = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
      const path = String(input)
      if (path === '/health/ready') return jsonResponse({ status: 'Healthy' })
      if (path === '/api/v1/auth/bootstrap/status') return jsonResponse({ available: false })
      if (path === '/api/v1/auth/me') return jsonResponse({ id: 'member', email: 'test@example.test', displayName: 'Member', role: 'MEMBER' })
      return jsonResponse(calendarResponse([]))
    })
    render(<App />)
    fireEvent.click(await screen.findByRole('button', { name: 'Set fall range' }))
    const filters = screen.getByRole('region', { name: 'Calendar filters' })
    const type = within(filters).getByRole('combobox', { name: 'Activity type' })
    fireEvent.change(type, { target: { value: 'CALL' } })
    fireEvent.click(screen.getByRole('button', { name: 'Click month date' }))
    const draft = await screen.findByRole('dialog')
    if (dirty) fireEvent.change(within(draft).getByLabelText('Title *'), { target: { value: 'Unsaved activity' } })
    fireEvent.click(within(draft).getByRole('button', { name: 'Cancel' }))
    if (dirty) fireEvent.click(await screen.findByRole('button', { name: 'Discard changes' }))
    const restored = await screen.findByTestId('calendar-mock')
    expect(window.location.pathname).toBe('/calendar')
    expect(restored).toHaveAttribute('data-initial-date', '2026-10-25')
    expect(restored).toHaveAttribute('data-initial-view', 'timeGridDay')
    expect(within(screen.getByRole('region', { name: 'Calendar filters' })).getByRole('combobox', { name: 'Activity type' })).toHaveValue('CALL')
    expect(fetcher.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false)
    if (!dirty) {
      fireEvent.click(screen.getByRole('button', { name: 'Activities' }))
      fireEvent.click(await screen.findByRole('button', { name: 'New activity' }))
      const activityDraft = await screen.findByRole('dialog')
      fireEvent.click(within(activityDraft).getByRole('button', { name: 'Cancel' }))
      expect(window.location.pathname).toBe('/activities')
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    }
  })

  it('pages explicitly and preserves already loaded activities when a later page fails', async () => {
    let calendarRequests = 0
    const fetchMock = setupFetch(() => {
      calendarRequests++
      return calendarRequests === 1
        ? jsonResponse(calendarResponse([activity('one', 'First activity')], 'protected-cursor', true))
        : jsonResponse({ title: 'Unavailable' }, 503)
    })
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    expect(await screen.findByText('1 activities loaded. More activities are available.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Load more activities' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load more activities.')
    expect(screen.getByRole('button', { name: 'First activity' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Load more activities' })).toBeEnabled()
    const urls = fetchMock.mock.calls.map(([input]) => String(input)).filter(url => url.startsWith('/api/v1/calendar/activities?'))
    expect(new URL(urls[1], 'http://localhost').searchParams.get('cursor')).toBe('protected-cursor')
  })

  it('discards a late response after the visible range changes', async () => {
    let releaseFirst: ((response: Response) => void) | undefined
    let calendarRequests = 0
    setupFetch(() => {
      calendarRequests++
      if (calendarRequests === 1) return new Promise<Response>(resolve => { releaseFirst = resolve })
      return jsonResponse(calendarResponse([activity('fresh', 'Fresh activity')]))
    })
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    fireEvent.click(screen.getByRole('button', { name: 'Next calendar range' }))
    expect(await screen.findByRole('button', { name: 'Fresh activity' })).toBeInTheDocument()
    releaseFirst?.(jsonResponse(calendarResponse([activity('stale', 'Stale activity')])))
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Stale activity' })).not.toBeInTheDocument())
  })

  it('starts with the accessible agenda view on a narrow screen', async () => {
    vi.stubGlobal('matchMedia', vi.fn().mockReturnValue({ matches: true }))
    setupFetch(() => jsonResponse(calendarResponse([])))
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    expect(await screen.findByTestId('calendar-mock')).toHaveAttribute('data-initial-view', 'listWeek')
    expect(screen.getByRole('group', { name: 'Calendar view' })).toContainElement(screen.getByRole('button', { name: 'Agenda' }))
  })

  it('uses one searchable customer control and filters after choosing a result', async () => {
    const fetchMock = setupFetch(
      () => jsonResponse(calendarResponse([])),
      () => jsonResponse(calendarResponse([])),
      () => jsonResponse({ items: [{ id: 'customer-search-1', legalName: 'Demo Customer', tradeName: 'North' }] }),
    )
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    const search = screen.getByRole('combobox', { name: 'Search by customer name' })
    fireEvent.focus(search)
    fireEvent.change(search, { target: { value: 'demo' } })

    const option = await screen.findByRole('option', { name: 'Demo Customer (North)' })
    expect(document.querySelector('#calendar-customer-result')).not.toBeInTheDocument()
    const searchCall = fetchMock.mock.calls.find(([input]) => String(input).startsWith('/api/v1/customers?'))
    expect(searchCall).toBeDefined()
    expect(new URL(String(searchCall![0]), 'http://localhost').searchParams.get('q')).toBe('demo')

    fireEvent.mouseDown(option)
    fireEvent.click(option)
    await waitFor(() => {
      const filteredCall = fetchMock.mock.calls
        .filter(([input]) => String(input).startsWith('/api/v1/calendar/activities?'))
        .map(([input]) => new URL(String(input), 'http://localhost'))
        .find(url => url.searchParams.get('customerId') === 'customer-search-1')
      expect(filteredCall).toBeDefined()
    })
    expect(screen.getByRole('combobox', { name: 'Search by customer name' })).toHaveValue('Demo Customer (North)')
  })

  it('shows date-only Commitment cards by default and lets the user hide and restore them', async () => {
    const fetchMock = setupFetch(
      () => jsonResponse(calendarResponse([])),
      () => jsonResponse(calendarResponse([commitment('deadline-1', 'Send the commercial offer', '2026-03-29')])),
    )
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    const commitmentCard = await screen.findByRole('button', { name: 'Send the commercial offer' })
    expect(commitmentCard).toHaveAttribute('data-all-day', 'true')
    const toggle = screen.getByRole('checkbox', { name: 'Show Commitments' })
    expect(toggle).toBeChecked()
    const commitmentRequests = () => fetchMock.mock.calls.filter(([input]) => String(input).startsWith('/api/v1/calendar/commitments?'))
    const query = new URL(commitmentRequests()[0][0] as string, 'http://localhost').searchParams
    expect(query.get('fromDate')).toBe(toLocalDateSeed(new Date('2026-03-28T23:00:00Z')))
    expect(query.get('toDate')).toBe(toLocalDateSeed(new Date('2026-03-29T22:00:00Z')))

    fireEvent.click(toggle)
    expect(screen.queryByRole('button', { name: 'Send the commercial offer' })).not.toBeInTheDocument()
    expect(commitmentRequests()).toHaveLength(1)

    fireEvent.click(toggle)
    expect(await screen.findByRole('button', { name: 'Send the commercial offer' })).toBeInTheDocument()
    expect(commitmentRequests()).toHaveLength(2)
  })

  it('shows an expanded preview on hover and a dismissible preview after a mobile long press', async () => {
    setupFetch(
      () => jsonResponse(calendarResponse([])),
      () => jsonResponse(calendarResponse([commitment('deadline-2', 'Prepare the order', '2026-03-29')])),
    )
    render(<CalendarPage onOpenActivity={vi.fn()} onCreateActivity={vi.fn()} />)

    const card = await screen.findByRole('group', { name: 'Commitment: Prepare the order' })
    vi.useFakeTimers()
    fireEvent.focus(card)
    expect(screen.getByRole('tooltip', { name: 'Commitment details' })).toBeInTheDocument()
    fireEvent.blur(card)
    await act(async () => { await vi.advanceTimersByTimeAsync(200) })
    fireEvent.mouseEnter(card)
    const expandedPreview = screen.getByRole('tooltip', { name: 'Commitment details' })
    expect(expandedPreview).toHaveClass('calendar-event-preview-expanded')
    expect(expandedPreview).toHaveTextContent('Deliverable · Open')
    fireEvent.mouseLeave(card)
    await act(async () => { await vi.advanceTimersByTimeAsync(200) })
    expect(screen.queryByRole('tooltip', { name: 'Commitment details' })).not.toBeInTheDocument()

    fireEvent.touchStart(card, { touches: [{ identifier: 1, target: card, clientX: 20, clientY: 20 }] })
    await act(async () => { await vi.advanceTimersByTimeAsync(600) })
    expect(screen.getByRole('dialog', { name: 'Commitment details' })).toHaveTextContent('Assigned to: Calendar Owner')
    fireEvent.touchEnd(card, { changedTouches: [{ identifier: 1, target: card, clientX: 20, clientY: 20 }], touches: [] })
    fireEvent.click(screen.getByRole('button', { name: 'Prepare the order' }))
    expect(screen.getByRole('dialog', { name: 'Commitment details' })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Close event preview' }))
    expect(screen.queryByRole('dialog', { name: 'Commitment details' })).not.toBeInTheDocument()
    vi.useRealTimers()
  })
})

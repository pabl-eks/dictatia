import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import type { Activity } from './Activities'
import type { Commitment } from './Commitments'
import './HomeDashboard.css'

type PanelState<T> =
  | { status: 'loading' }
  | { status: 'error'; message: string }
  | { status: 'loaded'; items: T[]; total?: number }

type CommitmentListResponse = { items?: Commitment[]; total?: number }
type ActivityTimelineResponse = { items?: Activity[]; timelineReference?: string }
type AiProposalListItem = { id: string; aiJobId: string; privateNoteId: string; state: 'DRAFT' | 'DISCARDED' | 'CONFIRMED'; summary: string; updatedAtUtc: string }
type AiProposalListResponse = { items?: AiProposalListItem[]; total?: number }
type HomeDashboardProps = {
  readProblem: (response: Response) => Promise<string>
  navigate: (path: string) => boolean | void
  assistantSlot?: ReactNode
}
const ITEM_LIMIT = 5

function localDateKey(date = new Date()) {
  return date.getFullYear() + '-' + String(date.getMonth() + 1).padStart(2, '0') + '-' + String(date.getDate()).padStart(2, '0')
}

function formatDateOnly(value: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  if (!match) return value
  const date = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 12)
  return Number.isNaN(date.valueOf()) ? value : date.toLocaleDateString(undefined, { dateStyle: 'medium' })
}

function formatActivityDate(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.valueOf()) ? value : date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
}

function displayActivityType(type: Activity['type']) {
  return type.charAt(0) + type.slice(1).toLowerCase()
}

function displayActivityStatus(status: Activity['status']) {
  return status.charAt(0) + status.slice(1).toLowerCase()
}

function displayCommitmentCategory(category: Commitment['category']) {
  return category === 'FOLLOW_UP' ? 'Follow-up' : category.charAt(0) + category.slice(1).toLowerCase()
}

function isAbortError(reason: unknown) {
  return reason instanceof DOMException && reason.name === 'AbortError'
}

export function HomeDashboard({ readProblem, navigate, assistantSlot }: HomeDashboardProps) {
  const [commitments, setCommitments] = useState<PanelState<Commitment>>({ status: 'loading' })
  const [proposals, setProposals] = useState<PanelState<AiProposalListItem>>({ status: 'loading' })
  const [activities, setActivities] = useState<PanelState<Activity>>({ status: 'loading' })
  const readProblemRef = useRef(readProblem)
  const commitmentController = useRef<AbortController | null>(null)
  const proposalController = useRef<AbortController | null>(null)
  const activityController = useRef<AbortController | null>(null)
  readProblemRef.current = readProblem

  const loadCommitments = useCallback(() => {
    commitmentController.current?.abort()
    const controller = new AbortController()
    commitmentController.current = controller
    setCommitments({ status: 'loading' })
    void (async () => {
      try {
        const response = await fetch('/api/v1/commitments?status=OPEN&page=1&pageSize=' + ITEM_LIMIT, {
          credentials: 'include',
          cache: 'no-store',
          signal: controller.signal,
        })
        if (!response.ok) throw new Error(await readProblemRef.current(response))
        const result = await response.json() as CommitmentListResponse
        if (!controller.signal.aborted) setCommitments({ status: 'loaded', items: Array.isArray(result.items) ? result.items : [], total: result.total })
      } catch (reason) {
        if (!controller.signal.aborted && !isAbortError(reason)) {
          setCommitments({ status: 'error', message: reason instanceof Error ? reason.message : 'Open commitments could not be loaded.' })
        }
      }
    })()
  }, [])

  const loadProposals = useCallback(() => {
    proposalController.current?.abort()
    const controller = new AbortController()
    proposalController.current = controller
    setProposals({ status: 'loading' })
    void (async () => {
      try {
        const response = await fetch('/api/v1/ai-proposals?state=DRAFT&page=1&pageSize=' + ITEM_LIMIT, {
          credentials: 'include',
          cache: 'no-store',
          signal: controller.signal,
        })
        if (!response.ok) throw new Error(await readProblemRef.current(response))
        const result = await response.json() as AiProposalListResponse
        if (!controller.signal.aborted) setProposals({ status: 'loaded', items: Array.isArray(result.items) ? result.items : [], total: result.total })
      } catch (reason) {
        if (!controller.signal.aborted && !isAbortError(reason)) {
          setProposals({ status: 'error', message: reason instanceof Error ? reason.message : 'Saved proposals could not be loaded.' })
        }
      }
    })()
  }, [])

  const loadActivities = useCallback(() => {
    activityController.current?.abort()
    const controller = new AbortController()
    activityController.current = controller
    setActivities({ status: 'loading' })
    void (async () => {
      try {
        const upcomingResponse = await fetch('/api/v1/activities?section=upcoming&limit=1', {
          credentials: 'include',
          cache: 'no-store',
          signal: controller.signal,
        })
        if (!upcomingResponse.ok) throw new Error(await readProblemRef.current(upcomingResponse))
        const upcoming = await upcomingResponse.json() as ActivityTimelineResponse
        if (!upcoming.timelineReference) throw new Error('A consistent Activity timeline could not be loaded.')

        const params = new URLSearchParams({ section: 'history', limit: String(ITEM_LIMIT), timelineReference: upcoming.timelineReference })
        const historyResponse = await fetch('/api/v1/activities?' + params.toString(), {
          credentials: 'include',
          cache: 'no-store',
          signal: controller.signal,
        })
        if (!historyResponse.ok) throw new Error(await readProblemRef.current(historyResponse))
        const history = await historyResponse.json() as ActivityTimelineResponse
        if (!controller.signal.aborted) setActivities({ status: 'loaded', items: Array.isArray(history.items) ? history.items : [] })
      } catch (reason) {
        if (!controller.signal.aborted && !isAbortError(reason)) {
          setActivities({ status: 'error', message: reason instanceof Error ? reason.message : 'Recent Activities could not be loaded.' })
        }
      }
    })()
  }, [])

  useEffect(() => {
    loadCommitments()
    loadProposals()
    loadActivities()
    return () => {
      commitmentController.current?.abort()
      proposalController.current?.abort()
      activityController.current?.abort()
    }
  }, [loadActivities, loadCommitments, loadProposals])

  const today = localDateKey()

  return <section className="page-section home-dashboard" aria-labelledby="home-title">
    <div className="page-header home-header">
      <div>
        <p className="eyebrow">Workspace</p>
        <h2 id="home-title">Home</h2>
        <p className="page-description">A quick view of work that needs attention and recent customer activity.</p>
      </div>
    </div>

    {assistantSlot && <section className="home-assistant-slot" aria-label="Assistant">{assistantSlot}</section>}

    <nav className="home-quick-links" aria-label="CRM shortcuts">
      <button type="button" onClick={() => navigate('/customers')}>Open customers</button>
      <button type="button" onClick={() => navigate('/activities')}>Open Activities</button>
      <button type="button" onClick={() => navigate('/commitments')}>Open commitments</button>
      <button type="button" onClick={() => navigate('/private-notes')}>Open Private Notes</button>
    </nav>

    <div className="home-dashboard-grid">
      <section className="home-panel" aria-labelledby="home-commitments-title" aria-busy={commitments.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-commitments-title">Open commitments</h2>
            <p className="page-description">Overdue and upcoming work from the shared CRM.</p>
          </div>
          <button type="button" className="home-text-link" onClick={() => navigate('/commitments')}>View all</button>
        </div>
        {commitments.status === 'loading' && <p className="home-state" role="status">Loading commitments…</p>}
        {commitments.status === 'error' && <div className="home-state home-error" role="alert"><p>{commitments.message}</p><button type="button" onClick={loadCommitments}>Retry commitments</button></div>}
        {commitments.status === 'loaded' && commitments.items.length === 0 && <p className="home-state" role="status">No open commitments.</p>}
        {commitments.status === 'loaded' && commitments.items.length > 0 && <>
          <ul className="home-record-list">
            {commitments.items.map(item => {
              const overdue = item.dueDate !== null && item.dueDate < today
              return <li className="home-record-card" key={item.id}>
                <button type="button" className="home-record-title" onClick={() => navigate('/commitments')}>{item.description}</button>
                <div className="home-record-meta">
                  <span>{displayCommitmentCategory(item.category)}</span>
                  <span className={overdue ? 'home-due home-due-overdue' : 'home-due'}>{item.dueDate ? (overdue ? 'Overdue · due ' : 'Due ') + formatDateOnly(item.dueDate) : 'No due date'}</span>
                </div>
              </li>
            })}
          </ul>
          {commitments.total !== undefined && commitments.total > commitments.items.length && <p className="home-more-items">Showing {commitments.items.length} of {commitments.total} open commitments.</p>}
        </>}
      </section>

      <section className="home-panel" aria-labelledby="home-proposals-title" aria-busy={proposals.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-proposals-title">Saved proposals</h2>
            <p className="page-description">Private drafts waiting for your review.</p>
          </div>
        </div>
        {proposals.status === 'loading' && <p className="home-state" role="status">Loading saved proposals…</p>}
        {proposals.status === 'error' && <div className="home-state home-error" role="alert"><p>{proposals.message}</p><button type="button" onClick={loadProposals}>Retry proposals</button></div>}
        {proposals.status === 'loaded' && proposals.items.length === 0 && <p className="home-state" role="status">No saved proposals need review.</p>}
        {proposals.status === 'loaded' && proposals.items.length > 0 && <>
          <ul className="home-record-list home-proposal-list">
            {proposals.items.map(item => <li className="home-record-card" key={item.id}>
              <p className="home-proposal-summary">{item.summary || 'Saved proposal ready for review.'}</p>
              <time className="home-record-time" dateTime={item.updatedAtUtc}>Updated {formatActivityDate(item.updatedAtUtc)}</time>
            </li>)}
          </ul>
          {proposals.total !== undefined && proposals.total > proposals.items.length && <p className="home-more-items">Showing {proposals.items.length} of {proposals.total} saved proposals.</p>}
          <button type="button" className="home-text-link home-proposal-action" onClick={() => navigate('/private-notes')}>Review in Private Notes</button>
        </>}
      </section>

      <section className="home-panel" aria-labelledby="home-activities-title" aria-busy={activities.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-activities-title">Recent activities</h2>
            <p className="page-description">The latest completed, cancelled and overdue planned Activities.</p>
          </div>
          <button type="button" className="home-text-link" onClick={() => navigate('/activities')}>View all</button>
        </div>
        {activities.status === 'loading' && <p className="home-state" role="status">Loading recent activities…</p>}
        {activities.status === 'error' && <div className="home-state home-error" role="alert"><p>{activities.message}</p><button type="button" onClick={loadActivities}>Retry activities</button></div>}
        {activities.status === 'loaded' && activities.items.length === 0 && <p className="home-state" role="status">No recent activities.</p>}
        {activities.status === 'loaded' && activities.items.length > 0 && <ul className="home-record-list">
          {activities.items.map(item => <li className="home-record-card" key={item.id}>
            <button type="button" className="home-record-title" onClick={() => navigate('/activities')}>{item.title}</button>
            <div className="home-record-meta">
              <span>{displayActivityType(item.type)}</span>
              <span>{displayActivityStatus(item.status)}</span>
            </div>
            <time className="home-record-time" dateTime={item.startsAtUtc}>{formatActivityDate(item.startsAtUtc)}</time>
          </li>)}
        </ul>}
      </section>
    </div>
  </section>
}

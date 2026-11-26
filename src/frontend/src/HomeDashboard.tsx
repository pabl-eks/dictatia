import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import type { Activity } from './Activities'
import type { Commitment } from './Commitments'
import './HomeDashboard.css'
import { localizedFailureMessage, useLocalization } from './localization'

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

function isAbortError(reason: unknown) {
  return reason instanceof DOMException && reason.name === 'AbortError'
}

export function HomeDashboard({ readProblem, navigate, assistantSlot }: HomeDashboardProps) {
  const { t, phrase, formatDate } = useLocalization()
  const formatDateOnly = (value: string) => {
    const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
    if (!match) return value
    const date = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 12)
    return Number.isNaN(date.valueOf()) ? value : formatDate(date, { dateStyle: 'medium' })
  }
  const formatActivityDate = (value: string) => formatDate(value, { dateStyle: 'medium', timeStyle: 'short' })
  const activityTypeLabel = (type: Activity['type']) => t(type === 'VISIT' ? 'activityType.visit' : type === 'CALL' ? 'activityType.call' : type === 'EMAIL' ? 'activityType.email' : type === 'MEETING' ? 'activityType.meeting' : 'activityType.message')
  const activityStatusLabel = (status: Activity['status']) => t(status === 'COMPLETED' ? 'activityStatus.completed' : status === 'CANCELLED' ? 'activityStatus.cancelled' : 'activityStatus.planned')
  const commitmentCategoryLabel = (category: Commitment['category']) => t(category === 'FOLLOW_UP' ? 'commitment.category.followUp' : category === 'DELIVERABLE' ? 'commitment.category.deliverable' : category === 'OTHER' ? 'commitment.category.other' : 'commitment.category.task')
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
          setCommitments({ status: 'error', message: localizedFailureMessage(reason, t) })
        }
      }
    })()
  }, [t])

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
          setProposals({ status: 'error', message: localizedFailureMessage(reason, t) })
        }
      }
    })()
  }, [t])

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
        if (!upcoming.timelineReference) throw new Error(t('activity.timelineUnavailable'))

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
          setActivities({ status: 'error', message: localizedFailureMessage(reason, t) })
        }
      }
    })()
  }, [t])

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
        <p className="eyebrow">{t('home.workspace')}</p>
        <h2 id="home-title">{t('home.title')}</h2>
        <p className="page-description">{t('home.description')}</p>
      </div>
    </div>

    {assistantSlot && <section className="home-assistant-slot" aria-label={phrase('Assistant')}>{assistantSlot}</section>}

    <nav className="home-quick-links" aria-label={phrase('CRM shortcuts')}>
      <button type="button" onClick={() => navigate('/private-notes?new=record&start=recording')}>{t('home.recordPrivateNote')}</button>
      <button type="button" onClick={() => navigate('/customers')}>{t('home.openCustomers')}</button>
      <button type="button" onClick={() => navigate('/activities')}>{t('home.openActivities')}</button>
      <button type="button" onClick={() => navigate('/commitments')}>{t('home.openCommitments')}</button>
      <button type="button" onClick={() => navigate('/private-notes')}>{t('home.openPrivateNotes')}</button>
    </nav>

    <div className="home-dashboard-grid">
      <section className="home-panel" aria-labelledby="home-commitments-title" aria-busy={commitments.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-commitments-title">{t('home.openCommitments')}</h2>
            <p className="page-description">{t('home.openCommitmentsDescription')}</p>
          </div>
          <button type="button" className="home-text-link" onClick={() => navigate('/commitments')}>{t('home.viewAll')}</button>
        </div>
        {commitments.status === 'loading' && <p className="home-state" role="status">{t('commitment.loading')}</p>}
        {commitments.status === 'error' && <div className="home-state home-error" role="alert"><p>{commitments.message}</p><button type="button" onClick={loadCommitments}>{t('home.retryCommitments')}</button></div>}
        {commitments.status === 'loaded' && commitments.items.length === 0 && <p className="home-state" role="status">{t('home.noOpenCommitments')}</p>}
        {commitments.status === 'loaded' && commitments.items.length > 0 && <>
          <ul className="home-record-list">
            {commitments.items.map(item => {
              const overdue = item.dueDate !== null && item.dueDate < today
              return <li className="home-record-card" key={item.id}>
                <button type="button" className="home-record-title" onClick={() => navigate('/commitments')}>{item.description}</button>
                <div className="home-record-meta">
                  <span>{commitmentCategoryLabel(item.category)}</span>
                  <span className={overdue ? 'home-due home-due-overdue' : 'home-due'}>{item.dueDate ? (overdue ? phrase('Overdue · due ') : phrase('Due ')) + formatDateOnly(item.dueDate) : t('commitment.withoutDueDate')}</span>
                </div>
              </li>
            })}
          </ul>
          {commitments.total !== undefined && commitments.total > commitments.items.length && <p className="home-more-items">{t('home.commitmentsCount', { shown: commitments.items.length, total: commitments.total })}</p>}
        </>}
      </section>

      <section className="home-panel" aria-labelledby="home-proposals-title" aria-busy={proposals.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-proposals-title">{t('home.savedProposals')}</h2>
            <p className="page-description">{t('home.proposalsDescription')}</p>
          </div>
        </div>
        {proposals.status === 'loading' && <p className="home-state" role="status">{phrase('Loading saved proposals…')}</p>}
        {proposals.status === 'error' && <div className="home-state home-error" role="alert"><p>{proposals.message}</p><button type="button" onClick={loadProposals}>{t('home.retryProposals')}</button></div>}
        {proposals.status === 'loaded' && proposals.items.length === 0 && <p className="home-state" role="status">{t('home.noSavedProposals')}</p>}
        {proposals.status === 'loaded' && proposals.items.length > 0 && <>
          <ul className="home-record-list home-proposal-list">
            {proposals.items.map(item => <li className="home-record-card" key={item.id}>
              <p className="home-proposal-summary">{item.summary || t('home.savedProposalReady')}</p>
              <time className="home-record-time" dateTime={item.updatedAtUtc}>{phrase('Updated')} {formatActivityDate(item.updatedAtUtc)}</time>
            </li>)}
          </ul>
          {proposals.total !== undefined && proposals.total > proposals.items.length && <p className="home-more-items">{t('home.proposalsCount', { shown: proposals.items.length, total: proposals.total })}</p>}
          <button type="button" className="home-text-link home-proposal-action" onClick={() => navigate('/private-notes')}>{t('home.reviewInPrivateNotes')}</button>
        </>}
      </section>

      <section className="home-panel" aria-labelledby="home-activities-title" aria-busy={activities.status === 'loading'}>
        <div className="home-panel-header">
          <div>
            <h2 id="home-activities-title">{t('home.recentActivities')}</h2>
            <p className="page-description">{t('home.latestActivityDescription')}</p>
          </div>
          <button type="button" className="home-text-link" onClick={() => navigate('/activities')}>{t('home.viewAll')}</button>
        </div>
        {activities.status === 'loading' && <p className="home-state" role="status">{phrase('Loading recent activities…')}</p>}
        {activities.status === 'error' && <div className="home-state home-error" role="alert"><p>{activities.message}</p><button type="button" onClick={loadActivities}>{t('home.retryActivities')}</button></div>}
        {activities.status === 'loaded' && activities.items.length === 0 && <p className="home-state" role="status">{t('home.noRecentActivities')}</p>}
        {activities.status === 'loaded' && activities.items.length > 0 && <ul className="home-record-list">
          {activities.items.map(item => <li className="home-record-card" key={item.id}>
            <button type="button" className="home-record-title" onClick={() => navigate('/activities')}>{item.title}</button>
            <div className="home-record-meta">
              <span>{activityTypeLabel(item.type)}</span>
              <span>{activityStatusLabel(item.status)}</span>
            </div>
            <time className="home-record-time" dateTime={item.startsAtUtc}>{formatActivityDate(item.startsAtUtc)}</time>
          </li>)}
        </ul>}
      </section>
    </div>
  </section>
}

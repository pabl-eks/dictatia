import { FormEvent, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { ReferenceLabel } from './ReferenceLabel'
import { SearchableSelect } from './SearchableSelect'
import { PageCount, Phrase, useLocalization } from './localization'

export type Commitment = {
  id: string
  description: string
  category: 'TASK' | 'FOLLOW_UP' | 'DELIVERABLE' | 'OTHER'
  status: 'OPEN' | 'COMPLETED' | 'CANCELLED'
  assignedUserId: string
  assignedUserDisplayName: string | null
  dueDate: string | null
  activityId: string | null
  customerId: string | null
  createdAtUtc: string
  updatedAtUtc: string
  createdByUserId: string | null
  createdByIntegrationId: string | null
  updatedByUserId: string | null
  updatedByIntegrationId: string | null
}

type CommitmentListResponse = { items?: Commitment[]; page?: number; pageSize?: number; total?: number }
type CommitmentDraft = { description: string; category: Commitment['category']; assignedUserId: string; dueDate: string }
type ActiveUser = { id: string; displayName: string; email: string }

const COMMITMENT_PAGE_SIZE = 10
const categoryOptions = [
  { value: 'TASK', label: 'Task' },
  { value: 'FOLLOW_UP', label: 'Follow-up' },
  { value: 'DELIVERABLE', label: 'Deliverable' },
  { value: 'OTHER', label: 'Other' },
]

function emptyDraft(assignedUserId = ''): CommitmentDraft {
  return { description: '', category: 'TASK', assignedUserId, dueDate: '' }
}

function statusLabel(status: Commitment['status']) {
  return status === 'COMPLETED' ? 'Completed' : status === 'CANCELLED' ? 'Cancelled' : 'Open'
}

function categoryLabel(category: Commitment['category']) {
  return categoryOptions.find(option => option.value === category)?.label ?? category
}

function commitmentError(response: Response, fallback: string) {
  if (response.status === 412) return 'This commitment changed on the server. Reload it before saving.'
  if (response.status === 428) return 'A current commitment version is required before saving.'
  if (response.status === 401) return 'Your session has expired. Sign in again to continue.'
  if (response.status === 403) return 'You are not authorized to modify this commitment.'
  if (response.status === 404) return 'The commitment or its activity is no longer available.'
  return fallback
}

export function CommitmentsSection({
  activityId,
  activityTitle,
  customerId,
  customerLabel,
  currentUserId,
  role = 'MEMBER',
  activeUsers,
  activeUserSearchOptions,
  onSearchUsers,
  readProblem,
  onEditingChange,
  onOperationPendingChange,
}: {
  activityId: string
  activityTitle: string
  customerId: string
  customerLabel: string
  currentUserId?: string
  role?: 'ADMIN' | 'MEMBER'
  activeUsers: ActiveUser[]
  activeUserSearchOptions: ActiveUser[]
  onSearchUsers: (query: string) => void
  readProblem: (response: Response) => Promise<string>
  onEditingChange: (editing: boolean) => void
  onOperationPendingChange?: (pending: boolean) => void
}) {
  const { t, phrase, formatDate } = useLocalization()
  const failureMessage = (reason: unknown) => reason instanceof Error && !(reason instanceof TypeError) && !(typeof DOMException !== 'undefined' && reason instanceof DOMException)
    ? reason.message : t('error.requestFailed')
  const statusLabel = (status: Commitment['status']) => t(status === 'COMPLETED' ? 'commitment.status.completed' : status === 'CANCELLED' ? 'commitment.status.cancelled' : 'commitment.status.open')
  const categoryLabel = (category: Commitment['category']) => t(category === 'FOLLOW_UP' ? 'commitment.category.followUp' : category === 'DELIVERABLE' ? 'commitment.category.deliverable' : category === 'OTHER' ? 'commitment.category.other' : 'commitment.category.task')
  const translatedCategoryOptions = categoryOptions.map(option => ({ ...option, label: categoryLabel(option.value as Commitment['category']) }))
  const commitmentErrorMessage = (response: Response, fallback: string) => response.status === 412 ? t('error.conflict')
    : response.status === 428 ? t('error.preconditionRequired')
      : response.status === 401 ? t('error.sessionExpired')
        : response.status === 403 ? t('error.permissionDenied')
          : response.status === 404 ? t('error.notFound')
            : response.status === 409 ? t('error.conflict') : fallback
  const formatLocalDueDate = (value: string) => /^\d{4}-\d{2}-\d{2}$/u.test(value)
    ? formatDate(new Date(`${value}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })
    : value
  const [items, setItems] = useState<Commitment[]>([])
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(COMMITMENT_PAGE_SIZE)
  const [total, setTotal] = useState(0)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [formOpen, setFormOpen] = useState(false)
  const [editingCommitment, setEditingCommitment] = useState<Commitment | null>(null)
  const [draft, setDraft] = useState<CommitmentDraft>(emptyDraft(currentUserId))
  const [formError, setFormError] = useState<string | null>(null)
  const [formSubmitting, setFormSubmitting] = useState(false)
  const [discardFormOpen, setDiscardFormOpen] = useState(false)
  const [transitionTarget, setTransitionTarget] = useState<{ commitment: Commitment; status: 'COMPLETED' | 'CANCELLED' } | null>(null)
  const [transitionError, setTransitionError] = useState<string | null>(null)
  const [transitionSubmitting, setTransitionSubmitting] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<Commitment | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [deleteSubmitting, setDeleteSubmitting] = useState(false)
  const [detailsId, setDetailsId] = useState<string | null>(null)
  const initialDraft = useRef<CommitmentDraft>(emptyDraft(currentUserId))
  const formTriggerRef = useRef<HTMLElement | null>(null)
  const discardTrigger = useRef<HTMLButtonElement | null>(null)
  const deleteTrigger = useRef<HTMLButtonElement | null>(null)
  const createIdempotencyKey = useRef<string | null>(null)
  const createIdempotencyFingerprint = useRef<string | null>(null)
  const etagById = useRef<Record<string, string>>({})
  const requestGeneration = useRef(0)
  const abortRef = useRef<AbortController | null>(null)

  const loadPage = useCallback(async (targetPage: number) => {
    abortRef.current?.abort()
    const controller = new AbortController()
    abortRef.current = controller
    const request = ++requestGeneration.current
    setLoading(true)
    setError(null)
    try {
      const params = new URLSearchParams({ activityId, page: String(targetPage), pageSize: String(COMMITMENT_PAGE_SIZE) })
      const response = await fetch(`/api/v1/commitments?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal: controller.signal })
      if (request !== requestGeneration.current) return
      if (!response.ok) {
        setError(await readProblem(response))
        return
      }
      const result = await response.json() as CommitmentListResponse
      if (request !== requestGeneration.current) return
      const returnedPageSize = Math.max(1, result.pageSize ?? COMMITMENT_PAGE_SIZE)
      const returnedTotal = result.total ?? (result.items ?? []).length
      const returnedTotalPages = Math.max(1, Math.ceil(returnedTotal / returnedPageSize))
      if (targetPage > returnedTotalPages) {
        await loadPage(returnedTotalPages)
        return
      }
      setItems(result.items ?? [])
      setPage(result.page ?? targetPage)
      setPageSize(returnedPageSize)
      setTotal(returnedTotal)
    } catch (reason) {
      if (request !== requestGeneration.current || (reason instanceof DOMException && reason.name === 'AbortError')) return
      setError(failureMessage(reason))
    } finally {
      if (request === requestGeneration.current) setLoading(false)
    }
  }, [activityId, readProblem])

  useEffect(() => {
    void loadPage(1)
    return () => { requestGeneration.current += 1; abortRef.current?.abort() }
  }, [loadPage])

  useEffect(() => {
    return () => { onOperationPendingChange?.(false) }
  }, [onOperationPendingChange])

  const totalPages = Math.max(1, Math.ceil(total / pageSize))
  const updateDraft = <K extends keyof CommitmentDraft>(key: K, value: CommitmentDraft[K]) => setDraft(current => ({ ...current, [key]: value }))
  const dirty = () => JSON.stringify(draft) !== JSON.stringify(initialDraft.current)

  const closeForm = (force = false) => {
    if (formSubmitting && !force) return
    setDiscardFormOpen(false)
    setFormOpen(false)
    setEditingCommitment(null)
    setFormError(null)
    createIdempotencyKey.current = null
    createIdempotencyFingerprint.current = null
    onEditingChange(false)
  }

  const cancelForm = () => {
    if (formSubmitting) return
    if (!dirty()) { closeForm(); return }
    discardTrigger.current = document.activeElement instanceof HTMLButtonElement ? document.activeElement : null
    setDiscardFormOpen(true)
  }

  const openCreate = (trigger: HTMLElement) => {
    const next = emptyDraft(currentUserId)
    formTriggerRef.current = trigger
    initialDraft.current = next
    setDraft(next)
    setEditingCommitment(null)
    setFormError(null)
    createIdempotencyKey.current = null
    createIdempotencyFingerprint.current = null
    setFormOpen(true)
    onEditingChange(true)
  }

  const openEdit = async (commitment: Commitment, trigger: HTMLElement) => {
    formTriggerRef.current = trigger
    setFormError(null)
    setFormOpen(true)
    setFormSubmitting(true)
    onEditingChange(true)
    onOperationPendingChange?.(true)
    try {
      const response = await fetch(`/api/v1/commitments/${commitment.id}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setFormOpen(false); onEditingChange(false); setError(await readProblem(response)); return }
      const detail = await response.json() as Commitment
      const etag = response.headers.get('ETag')
      if (etag) etagById.current[commitment.id] = etag
      const next = { description: detail.description, category: detail.category, assignedUserId: detail.assignedUserId, dueDate: detail.dueDate ?? '' }
      initialDraft.current = next
      setDraft(next)
      setEditingCommitment(detail)
    } catch (reason) {
      setFormOpen(false)
      onEditingChange(false)
      setError(failureMessage(reason))
    } finally {
      setFormSubmitting(false)
      onOperationPendingChange?.(false)
    }
  }

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    setFormError(null)
    if (!draft.description.trim() || draft.description.trim().length > 2000) { setFormError(t('error.commitmentDescriptionRequired')); return }
    if (!draft.assignedUserId) { setFormError(t('error.commitmentAssignedUserRequired')); return }
    const body = {
      description: draft.description.trim(),
      category: draft.category,
      assignedUserId: draft.assignedUserId,
      dueDate: draft.dueDate || null,
      ...(editingCommitment ? {} : { activityId, customerId }),
    }
    const fingerprint = JSON.stringify(body)
    if (!editingCommitment && (!createIdempotencyKey.current || createIdempotencyFingerprint.current !== fingerprint)) {
      createIdempotencyKey.current = crypto.randomUUID()
      createIdempotencyFingerprint.current = fingerprint
    }
    setFormSubmitting(true)
    onOperationPendingChange?.(true)
    try {
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
      if (!csrfResponse.ok) throw new Error(phrase('Unable to obtain a CSRF token.'))
      const csrf = await csrfResponse.json() as { token: string }
      const headers: Record<string, string> = { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf.token }
      if (editingCommitment) headers['If-Match'] = etagById.current[editingCommitment.id] ?? ''
      else { headers['Content-Type'] = 'application/json'; headers['Idempotency-Key'] = createIdempotencyKey.current ?? crypto.randomUUID() }
      const response = await fetch(editingCommitment ? `/api/v1/commitments/${editingCommitment.id}` : '/api/v1/commitments', {
        method: editingCommitment ? 'PATCH' : 'POST', credentials: 'include', headers, body: JSON.stringify(body), cache: 'no-store',
      })
      if (!response.ok) { setFormError(commitmentErrorMessage(response, await readProblem(response))); return }
      const etag = response.headers.get('ETag')
      if (etag && editingCommitment) etagById.current[editingCommitment.id] = etag
      closeForm(true)
      await loadPage(page)
    } catch (reason) {
      setFormError(failureMessage(reason))
    } finally {
      setFormSubmitting(false)
      onOperationPendingChange?.(false)
    }
  }

  const confirmTransition = async () => {
    if (!transitionTarget) return
    const { commitment, status } = transitionTarget
    setTransitionSubmitting(true)
    setTransitionError(null)
    onOperationPendingChange?.(true)
    try {
      const detailResponse = await fetch(`/api/v1/commitments/${commitment.id}`, { credentials: 'include', cache: 'no-store' })
      if (!detailResponse.ok) { setTransitionError(await readProblem(detailResponse)); return }
      const etag = detailResponse.headers.get('ETag')
      if (!etag) { setTransitionError(t('error.preconditionRequired')); return }
      const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
      if (!csrfResponse.ok) throw new Error(phrase('Unable to obtain a CSRF token.'))
      const csrf = await csrfResponse.json() as { token: string }
      const response = await fetch(`/api/v1/commitments/${commitment.id}`, {
        method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf.token, 'If-Match': etag }, body: JSON.stringify({ status }), cache: 'no-store',
      })
      if (!response.ok) { setTransitionError(commitmentErrorMessage(response, await readProblem(response))); return }
      setTransitionTarget(null)
      await loadPage(page)
    } catch (reason) {
      setTransitionError(failureMessage(reason))
    } finally {
      setTransitionSubmitting(false)
      onOperationPendingChange?.(false)
    }
  }

  const openDelete = (commitment: Commitment, trigger: HTMLButtonElement) => {
    deleteTrigger.current = trigger
    setDeleteError(null)
    setDeleteTarget(commitment)
  }

  const confirmDelete = async () => {
    if (!deleteTarget || role !== 'ADMIN') return
    setDeleteSubmitting(true)
    setDeleteError(null)
    onOperationPendingChange?.(true)
    try {
      const detailResponse = await fetch(`/api/v1/commitments/${deleteTarget.id}`, { credentials: 'include', cache: 'no-store' })
      if (!detailResponse.ok) { setDeleteError(commitmentErrorMessage(detailResponse, await readProblem(detailResponse))); return }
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
      const deletedId = deleteTarget.id
      setItems(current => current.filter(item => item.id !== deletedId))
      setTotal(current => Math.max(0, current - 1))
      setDeleteTarget(null)
      await loadPage(page)
    } catch (reason) {
      setDeleteError(failureMessage(reason))
    } finally {
      setDeleteSubmitting(false)
      onOperationPendingChange?.(false)
    }
  }

  const assignedOptions = useMemo(() => {
    const availableUsers = activeUserSearchOptions.length > 0 ? activeUserSearchOptions : activeUsers
    if (draft.assignedUserId && !availableUsers.some(user => user.id === draft.assignedUserId)) {
      return [...availableUsers, { id: draft.assignedUserId, displayName: editingCommitment?.assignedUserDisplayName ?? 'Unknown user', email: '' }]
    }
    return availableUsers
  }, [activeUsers, activeUserSearchOptions, draft.assignedUserId, editingCommitment?.assignedUserDisplayName])

  return <section className="commitments-section" aria-labelledby={`commitments-${activityId}-title`}>
    <div className="commitments-heading">
      <div><h4 id={`commitments-${activityId}-title`}><Phrase source={"Commitments"} /></h4><p className="page-description">{t('commitment.sharedFollowUpFor', { customer: customerLabel })}</p></div>
      <button type="button" className="secondary-button" onClick={event => openCreate(event.currentTarget)} disabled={formSubmitting || transitionSubmitting}><Phrase source={"New commitment"} /></button>
    </div>
    {loading && <p role="status"><Phrase source={"Loading commitments..."} /></p>}
    {error && <p role="alert" className="feedback error-feedback">{error} <button type="button" className="link-button inline-action" onClick={() => void loadPage(page)}><Phrase source={"Retry"} /></button></p>}
    {!loading && !error && items.length === 0 && <p className="empty-state" role="status"><Phrase source={"No commitments for this activity."} /></p>}
    {items.length > 0 && <ul className="commitment-list">
      {items.map(commitment => <li key={commitment.id} className="commitment-card">
        <div className="commitment-card-header"><strong>{commitment.description}</strong><span className={`status-pill status-${commitment.status.toLowerCase()}`}>{statusLabel(commitment.status)}</span></div>
        <div className="commitment-card-meta"><span>{categoryLabel(commitment.category)}</span><span><Phrase source={"Responsible: "} /><ReferenceLabel label={commitment.assignedUserDisplayName} loadingLabel={phrase('Loading user…')} unavailableLabel={phrase('Unknown user')} /></span>{commitment.dueDate && <time dateTime={commitment.dueDate}>{t('calendar.due')} {formatLocalDueDate(commitment.dueDate)}</time>}</div>
        {detailsId === commitment.id && <div className="commitment-card-details"><p><strong><Phrase source={"Customer:"} /></strong> {customerLabel}</p><p><strong><Phrase source={"Activity:"} /></strong> {activityTitle}</p></div>}
        <div className="record-actions">
          <button type="button" className="secondary-button" onClick={() => setDetailsId(current => current === commitment.id ? null : commitment.id)}>{phrase(detailsId === commitment.id ? 'Hide details' : 'View details')}</button>
          {commitment.status === 'OPEN' && <><button type="button" onClick={event => void openEdit(commitment, event.currentTarget)}><Phrase source={"Edit commitment"} /></button><button type="button" className="secondary-button" onClick={() => { setTransitionError(null); setTransitionTarget({ commitment, status: 'COMPLETED' }) }}><Phrase source={"Mark completed"} /></button><button type="button" className="danger-action" onClick={() => { setTransitionError(null); setTransitionTarget({ commitment, status: 'CANCELLED' }) }}><Phrase source={"Cancel commitment"} /></button></>}
          {role === 'ADMIN' && <button type="button" className="danger-action" onClick={event => openDelete(commitment, event.currentTarget)}>{t('commitment.delete')}</button>}
        </div>
      </li>)}
    </ul>}
    {totalPages > 1 && <nav className="pagination commitment-pagination" aria-label={phrase('Commitments pagination')}><button type="button" className="secondary-button" disabled={page <= 1 || loading} onClick={() => void loadPage(page - 1)}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={totalPages} /></span><button type="button" className="secondary-button" disabled={page >= totalPages || loading} onClick={() => void loadPage(page + 1)}><Phrase source={"Next"} /></button></nav>}

    <EntityFormDialog open={formOpen} size="md" className="commitment-form-dialog" title={phrase(editingCommitment ? 'Edit commitment' : 'New commitment')} description={t('commitment.dialog.forCustomer', { customer: customerLabel })} isSubmitting={formSubmitting} returnFocus={formTriggerRef.current} onRequestClose={cancelForm}>
      {formOpen && <form className="customer-form commitment-form" onSubmit={submit}><fieldset><legend>{phrase(editingCommitment ? 'Edit commitment details' : 'New commitment')}</legend><label><Phrase source={"Description *"} /><textarea required maxLength={2000} data-dialog-autofocus value={draft.description} onChange={event => updateDraft('description', event.target.value)} /></label><div className="form-grid"><SearchableSelect label={phrase('Category *')} value={draft.category} options={translatedCategoryOptions} onChange={value => updateDraft('category', value as Commitment['category'])} /><SearchableSelect label={phrase('Assigned user *')} value={draft.assignedUserId} selectedOption={assignedOptions.find(user => user.id === draft.assignedUserId) ? { value: draft.assignedUserId, label: assignedOptions.find(user => user.id === draft.assignedUserId)?.displayName ?? phrase('Unknown user') } : undefined} options={assignedOptions.map(user => ({ value: user.id, label: user.displayName || user.email || phrase('Unknown user') }))} onQueryChange={onSearchUsers} onChange={value => updateDraft('assignedUserId', value)} /></div><label><Phrase source={"Due date"} /><input type="date" value={draft.dueDate} onChange={event => updateDraft('dueDate', event.target.value)} /></label></fieldset>{formError && <p role="alert" className="feedback error-feedback">{formError}</p>}<div className="record-actions"><button type="submit" disabled={formSubmitting}>{formSubmitting ? phrase('Saving...') : phrase('Save commitment')}</button><button type="button" className="secondary-button" disabled={formSubmitting} onClick={cancelForm}><Phrase source={"Cancel"} /></button></div></form>}
    </EntityFormDialog>
    {transitionTarget && <ConfirmationDialog title={t(transitionTarget.status === 'COMPLETED' ? 'commitment.transition.completeQuestion' : 'commitment.transition.cancelQuestion')} description={t('commitment.transition.description', { status: statusLabel(transitionTarget.status) })} confirmLabel={phrase(transitionTarget.status === 'COMPLETED' ? 'Mark completed' : 'Cancel commitment')} confirmClassName={transitionTarget.status === 'CANCELLED' ? 'danger-action' : undefined} busyLabel={phrase('Saving...')} error={transitionError} isSubmitting={transitionSubmitting} onCancel={() => { if (!transitionSubmitting) setTransitionTarget(null) }} onConfirm={() => void confirmTransition()} />}
    {deleteTarget && <ConfirmationDialog title={t('commitment.deleteQuestion')} description={t('commitment.deleteDescription')} confirmLabel={t('commitment.delete')} confirmClassName="danger-action" busyLabel={t('commitment.deleting')} error={deleteError} isSubmitting={deleteSubmitting} returnFocus={deleteTrigger.current} onCancel={() => { if (!deleteSubmitting) { setDeleteTarget(null); setDeleteError(null) } }} onConfirm={() => void confirmDelete()} />}
    {discardFormOpen && <ConfirmationDialog title={t('commitment.discardQuestion')} description={t('navigation.commitmentDiscardDescription')} confirmLabel={t('common.discardChanges')} returnFocus={discardTrigger.current} onCancel={() => setDiscardFormOpen(false)} onConfirm={() => closeForm(true)} />}
  </section>
}

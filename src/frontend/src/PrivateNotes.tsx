import { FormEvent, useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { SearchableSelect, type SearchableSelectOption } from './SearchableSelect'
import { cacheContextKey, queryKey, serverStateCache, ServerQueryError } from './serverStateCache'

type PrivateNote = {
  id: string
  customerId: string | null
  text: string | null
  audio: null
  createdAtUtc: string
  updatedAtUtc: string
}
type CustomerOption = { id: string; legalName: string }
type PageResponse = { items: PrivateNote[]; page: number; pageSize: number; total: number }
type CustomerPageResponse = { items: CustomerOption[]; page: number; pageSize: number; total: number }

const PAGE_SIZE = 25
const SEARCH_DEBOUNCE_MS = 300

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
  const [mutation, setMutation] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<PrivateNote | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [discardOpen, setDiscardOpen] = useState(false)
  const requestId = useRef(0)
  const detailRequestId = useRef(0)
  const formTrigger = useRef<HTMLElement | null>(null)
  const baseline = useRef('')

  const listKey = useMemo(() => queryKey(context, 'private-notes:list', { page, pageSize: PAGE_SIZE, q: appliedQuery }), [context, page, appliedQuery])
  const formCustomerLabel = formCustomerId ? customerLabels[formCustomerId] ?? customerOptions.find(customer => customer.id === formCustomerId)?.legalName ?? 'Loading customer…' : ''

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
    detailRequestId.current += 1
    formTrigger.current = trigger
    setFormMode('create')
    setSelected(null)
    setEtag(null)
    setFormText('')
    setFormCustomerId('')
    setCustomerSearch('')
    setCustomerSearchPage(1)
    setCustomerOptions([])
    setCustomerSearchTotal(0)
    baseline.current = JSON.stringify({ text: '', customerId: '' })
    setFormDirty(false)
    setFormError(null)
    setFormOpen(true)
  }

  const openEdit = async (note: PrivateNote, trigger: HTMLElement) => {
    if (mutation) return
    const currentDetailRequest = ++detailRequestId.current
    formTrigger.current = trigger
    setFormMode('edit')
    setSelected(note)
    setFormText(note.text ?? '')
    setFormCustomerId(note.customerId ?? '')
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
        baseline.current = JSON.stringify({ text: detail.note.text ?? '', customerId: detail.note.customerId ?? '' })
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

  const finishCloseForm = () => {
    detailRequestId.current += 1
    setFormOpen(false)
    setSelected(null)
    setEtag(null)
    setFormDirty(false)
    setFormError(null)
    formTrigger.current?.focus()
  }

  const updateDirty = (text: string, customerId: string) => setFormDirty(JSON.stringify({ text, customerId }) !== baseline.current)

  const getCsrf = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error('Unable to obtain a CSRF token.')
    return (await response.json() as { token: string }).token
  }

  const save = async (event: FormEvent) => {
    event.preventDefault()
    if (mutation || (formMode === 'edit' && (!selected || !etag))) return
    if (!formText.trim()) { setFormError('Text is required.'); return }
    setMutation(true)
    setFormError(null)
    try {
      const csrf = await getCsrf()
      let response: Response
      if (formMode === 'create') {
        const body = new FormData()
        body.set('text', formText)
        if (formCustomerId) body.set('customerId', formCustomerId)
        response = await fetch('/api/v1/private-notes', { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': crypto.randomUUID() + crypto.randomUUID() }, body })
      } else {
        response = await fetch('/api/v1/private-notes/' + selected!.id, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf, 'If-Match': etag! }, body: JSON.stringify({ text: formText, customerId: formCustomerId || null }) })
      }
      if (!response.ok) { setFormError(await readProblem(response)); return }
      const next = await response.json() as PrivateNote
      if (next.customerId && formCustomerLabel && !formCustomerLabel.startsWith('Loading ')) setCustomerLabels(labels => ({ ...labels, [next.customerId!]: formCustomerLabel }))
      setFormOpen(false)
      setFormDirty(false)
      setSelected(null)
      setEtag(null)
      if (formMode === 'edit') serverStateCache.set(queryKey(context, 'private-notes:detail', { id: next.id }), { note: next, etag: response.headers.get('ETag') })
      serverStateCache.invalidate(queryKey(context, 'private-notes:list'))
      await load(page, query)
    } catch (reason) {
      setFormError(reason instanceof Error ? reason.message : 'Private note could not be saved.')
    } finally { setMutation(false) }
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
  return <section className="page-section private-notes-page" aria-labelledby="private-notes-title">
    <div className="page-header"><div><p className="eyebrow">Workspace</p><h2 id="private-notes-title">Private Notes</h2><p className="page-description">Notes visible only to you.</p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={mutation || formOpen}>New private note</button></div>
    <div className="customer-filters"><label>Search private notes<input aria-label="Search private notes" value={query} maxLength={100} disabled={formOpen || mutation} onChange={event => setQuery(event.target.value)} /></label></div>
    {error && <p role="alert" className="feedback error-feedback">{error}</p>}
    {loading && <p role="status">Loading private notes…</p>}
    {!loading && items.length === 0 && <p role="status" className="empty-state">No private notes found.</p>}
    {!loading && items.length > 0 && <ul className="record-list private-note-list">{items.map(note => <li className="record-card private-note-card" key={note.id}><p>{note.text}</p>{note.customerId && <small>Customer: {customerLabels[note.customerId] ?? 'Loading customer…'}</small>}<small>{new Date(note.createdAtUtc).toLocaleString()}</small><div className="record-actions"><button type="button" onClick={event => void openEdit(note, event.currentTarget)} disabled={mutation || formOpen}>Edit note</button><button type="button" className="danger-action" onClick={() => { setDeleteError(null); setDeleteTarget(note) }} disabled={mutation || formOpen}>Delete note</button></div></li>)}</ul>}
    {!loading && items.length > 0 && <div className="list-footer"><span>{total} note{total === 1 ? '' : 's'}</span>{pageCount > 1 && <nav className="pagination" aria-label="Private notes pagination"><button type="button" disabled={page <= 1 || mutation} onClick={() => { setPage(value => value - 1); void load(page - 1, query) }}>Previous</button><span>Page {page} of {pageCount}</span><button type="button" disabled={page >= pageCount || mutation} onClick={() => { setPage(value => value + 1); void load(page + 1, query) }}>Next</button></nav>}</div>}
    <EntityFormDialog open={formOpen} size="lg" className="private-note-dialog" title={formMode === 'create' ? 'New private note' : 'Edit private note'} description="Private notes are visible only to their owner." isSubmitting={mutation} returnFocus={formTrigger.current} onRequestClose={closeForm}>
      <form className="customer-form private-note-form" onSubmit={save}><fieldset disabled={mutation}><SearchableSelect label="Customer (optional)" ariaLabel="Private note customer" value={formCustomerId} selectedOption={formCustomerId ? { value: formCustomerId, label: customerLabels[formCustomerId] ?? 'Loading customer…' } : undefined} options={[{ value: '', label: 'No customer' }, ...customerOptions.map(customer => ({ value: customer.id, label: customer.legalName } as SearchableSelectOption))]} loading={customerSearchLoading} error={customerSearchError} placeholder="Search customers" emptyLabel="No matching customers." onQueryChange={value => { setCustomerSearch(value); setCustomerSearchPage(1) }} onLoadMore={() => setCustomerSearchPage(value => value + 1)} hasMore={customerOptions.length < customerSearchTotal} onChange={value => { setFormCustomerId(value); updateDirty(formText, value) }} /><label>Text<textarea aria-label="Private note text" value={formText} maxLength={20_000} onChange={event => { setFormText(event.target.value); updateDirty(event.target.value, formCustomerId) }} autoFocus /></label></fieldset>{formError && <p role="alert" className="feedback error-feedback">{formError}</p>}<div className="record-actions"><button type="submit" disabled={mutation}>{mutation ? 'Saving…' : 'Save note'}</button><button type="button" className="secondary-button" onClick={closeForm} disabled={mutation}>Cancel</button></div></form>
    </EntityFormDialog>
    {deleteTarget && <ConfirmationDialog title="Delete private note?" description="This permanently deletes the private note." confirmLabel="Delete note" confirmClassName="danger-action" error={deleteError} isSubmitting={mutation} onCancel={() => { if (!mutation) setDeleteTarget(null) }} onConfirm={() => void remove()} />}
    {discardOpen && <ConfirmationDialog title="Discard unsaved private note changes?" description="Finish editing the private note to continue." confirmLabel="Discard changes" onCancel={() => setDiscardOpen(false)} onConfirm={() => { setDiscardOpen(false); finishCloseForm() }} />}
  </section>
}

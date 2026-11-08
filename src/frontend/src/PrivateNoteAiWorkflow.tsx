import { useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { SearchableSelect } from './SearchableSelect'

type Clip = { id: string }
type Note = { id: string; audioClips?: Clip[] }
type AiJob = { id: string; privateNoteId: string; sourceClipIds: string[]; status: string; result: { schemaVersion?: number; transcript?: string; transcriptions?: { clipId: string; transcript: string }[]; extraction?: { summary?: string; keyPoints?: string[] } } | null }
type TemporalInterpretation = { kind: string; target: string; constraint: string; localDate: string | null; endLocalDate: string | null; relativeOffsetDays: number | null; relativeAmount: number | null; relativeUnit: string | null; weekday: string | null; weekdayQualifier: string | null; localTime: string | null; timeRole: string; relatedItemIndex: number | null; corroboratingDayOfMonth: number | null }
type CommercialInterpretation = { activityType: string | null; activityStatus: string | null; actorRole: string; actionIntent: string; commitmentCategory: string | null; commercialSignal: string | null; temporal: TemporalInterpretation | null }
type ProposalSourceItem = { itemId: string; kind: string; text: string; evidence: string; certainty: string; clipId: string; interpretation: CommercialInterpretation | null }
type ProposalTemporal = { sourceItemId: string; originalText: string; evidence: string; certainty: string; clipId: string; target: 'ACTIVITY' | 'COMMITMENT' | null; targetItemId: string | null; proposedDateLocal: string | null; interpretation: 'EXACT' | 'BEFORE' | 'ON_OR_BEFORE' | 'AFTER' | 'ON_OR_AFTER' | 'APPROXIMATE_PERIOD' | 'UNRESOLVED' | 'TIME_OF_DAY' | 'DATE_RANGE'; boundaryDateLocal: string | null; resolutionBasis: 'EXPLICIT_ABSOLUTE' | 'SAME_SENTENCE_YEAR_INHERITED' | 'CAPTURE_TIMESTAMP_RELATIVE' | 'CAPTURE_TIMESTAMP_RELATIVE_DURATION' | 'CAPTURE_TIMESTAMP_WEEKDAY' | 'EXPLICIT_TIME' | 'EXPLICIT_RANGE' | null; status: 'UNRESOLVED' | 'PROPOSED' | 'USER_CONFIRMED'; temporalKind?: string | null; constraint?: string | null; timeRole?: string | null; relativeAmount?: number | null; relativeUnit?: string | null; weekday?: string | null; weekdayQualifier?: string | null; proposedLocalTime?: string | null; confirmedDateLocal?: string | null; confirmedLocalTime?: string | null }
type ProposalCommitment = { itemId: string; sourceItemId: string; selected: boolean; description: string; category: string; assignedUserId: string | null; dueDate: string | null }
type ProposalDraft = { timeZoneId: string; activity: { customerId: string | null; title: string; type: string | null; status: string | null; activityDateLocal: string | null; activityTimeLocal: string | null; activityEndTimeLocal: string | null; notes: string | null; summary: string | null; location: string | null; responsibleUserId: string | null; contactIds: string[] }; commitments: ProposalCommitment[]; temporalSuggestions: ProposalTemporal[] }
type Proposal = { id: string; aiJobId: string; privateNoteId: string; state: string; sourceItems: ProposalSourceItem[]; draft: ProposalDraft; receipt: { activityId: string; commitmentIds: string[]; confirmedAtUtc: string } | null }
type ProposalList = { items: { id: string; aiJobId: string; privateNoteId: string; state: string }[] }
type Customer = { id: string; legalName: string }
type Contact = { id: string; name: string }
type ActiveUser = { id: string; displayName: string; email: string }
type CustomerPage = { items: Customer[] }
type ContactPage = { items: Contact[] }
type ActiveUserPage = { items: ActiveUser[] }

function idempotencyKey() { return `${crypto.randomUUID()}${crypto.randomUUID()}` }

export function PrivateNoteAiWorkflow({ note, readProblem }: {
  note: Note
  readProblem: (response: Response) => Promise<string>
}) {
  const [open, setOpen] = useState(false)
  const [jobs, setJobs] = useState<AiJob[]>([])
  const [proposalRows, setProposalRows] = useState<ProposalList['items']>([])
  const [job, setJob] = useState<AiJob | null>(null)
  const [proposal, setProposal] = useState<Proposal | null>(null)
  const [savedDraftSignature, setSavedDraftSignature] = useState<string | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [customers, setCustomers] = useState<Customer[]>([])
  const [customerQuery, setCustomerQuery] = useState('')
  const [contacts, setContacts] = useState<Contact[]>([])
  const [activeUsers, setActiveUsers] = useState<ActiveUser[]>([])
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)
  const [initialLoadComplete, setInitialLoadComplete] = useState(false)
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [discardOpen, setDiscardOpen] = useState(false)
  const confirmKey = useRef<string | null>(null)
  const createJobAttempt = useRef<{ fingerprint: string; key: string } | null>(null)
  const clips = note.audioClips ?? []
  const hasActiveJob = jobs.some(item => ['PENDING', 'PROCESSING'].includes(item.status))

  const load = async () => {
    setLoading(true); setError(null)
    try {
      const [jobsResponse, proposalsResponse] = await Promise.all([
        fetch(`/api/v1/ai-jobs?privateNoteId=${encodeURIComponent(note.id)}&page=1&pageSize=100`, { credentials: 'include', cache: 'no-store' }),
        fetch(`/api/v1/ai-proposals?privateNoteId=${encodeURIComponent(note.id)}&page=1&pageSize=100`, { credentials: 'include', cache: 'no-store' }),
      ])
      if (!jobsResponse.ok) throw new Error(await readProblem(jobsResponse))
      if (!proposalsResponse.ok) throw new Error(await readProblem(proposalsResponse))
      const jobsBody = await jobsResponse.json() as { items: AiJob[] }
      const proposalsBody = await proposalsResponse.json() as ProposalList
      setJobs(jobsBody.items)
      setProposalRows(proposalsBody.items)
      const latestJob = jobsBody.items[0] ?? null
      setJob(latestJob)
      const matching = latestJob && proposalsBody.items.find(item => item.aiJobId === latestJob.id)
      if (matching) await loadProposal(matching.id)
      else { setProposal(null); setEtag(null); setSavedDraftSignature(null) }
      setInitialLoadComplete(true)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'AI jobs could not be loaded.')
      setInitialLoadComplete(false)
    } finally { setLoading(false) }
  }

  const loadProposal = async (proposalId: string) => {
    const response = await fetch(`/api/v1/ai-proposals/${proposalId}`, { credentials: 'include', cache: 'no-store' })
    if (!response.ok) throw new Error(await readProblem(response))
    const loaded = await response.json() as Proposal
    setProposal(loaded)
    setSavedDraftSignature(JSON.stringify(loaded.draft))
    setEtag(response.headers.get('ETag'))
  }

  useEffect(() => { if (open) { setInitialLoadComplete(false); void load() } }, [open, note.id])
  useEffect(() => {
    if (!open || !job || !['PENDING', 'PROCESSING'].includes(job.status)) return
    const timer = window.setInterval(() => {
      void fetch(`/api/v1/ai-jobs/${job.id}`, { credentials: 'include', cache: 'no-store' })
        .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as AiJob })
        .then(next => { setJob(next); setJobs(current => current.map(item => item.id === next.id ? next : item)) })
        .catch(reason => setError(reason instanceof Error ? reason.message : 'AI job status could not be read.'))
    }, 1500)
    return () => window.clearInterval(timer)
  }, [open, job?.id, job?.status])

  useEffect(() => {
    if (!proposal?.draft.activity.customerId) { setContacts([]); return }
    void fetch(`/api/v1/customers/${proposal.draft.activity.customerId}/contacts?page=1&pageSize=100`, { credentials: 'include', cache: 'no-store' })
      .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as ContactPage })
      .then(body => setContacts(body.items)).catch(() => setContacts([]))
  }, [proposal?.draft.activity.customerId])

  useEffect(() => {
    const selectedCustomerId = proposal?.draft.activity.customerId
    if (!selectedCustomerId) return
    void fetch(`/api/v1/customers/${selectedCustomerId}`, { credentials: 'include', cache: 'no-store' })
      .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as Customer })
      .then(customer => setCustomers(current => [...new Map([...current, customer].map(item => [item.id, item])).values()]))
      .catch(() => undefined)
  }, [proposal?.draft.activity.customerId])

  useEffect(() => {
    if (!open) return
    void fetch('/api/v1/users/active?page=1&pageSize=100', { credentials: 'include', cache: 'no-store' })
      .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as ActiveUserPage })
      .then(body => setActiveUsers(body.items)).catch(() => setActiveUsers([]))
  }, [open])

  useEffect(() => {
    if (!open) return
    const timer = window.setTimeout(() => {
      const params = new URLSearchParams({ page: '1', pageSize: '25', isActive: 'true' })
      if (customerQuery.trim()) params.set('q', customerQuery.trim())
      void fetch('/api/v1/customers?' + params, { credentials: 'include', cache: 'no-store' })
        .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as CustomerPage })
        .then(body => setCustomers(body.items)).catch(() => setCustomers([]))
    }, 250)
    return () => window.clearTimeout(timer)
  }, [open, customerQuery])

  const startJob = async (sourceClipIds: string[] = clips.map(clip => clip.id)) => {
    if (!initialLoadComplete || sourceClipIds.length === 0) { setError('Save at least one audio clip before processing.'); return }
    const fingerprint = `${note.id}|${sourceClipIds.join('|')}`
    const key = createJobAttempt.current?.fingerprint === fingerprint
      ? createJobAttempt.current.key
      : idempotencyKey()
    createJobAttempt.current = { fingerprint, key }
    setLoading(true); setError(null)
    try {
      const csrf = await csrfToken()
      const response = await fetch('/api/v1/ai-jobs', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': key }, body: JSON.stringify({ privateNoteId: note.id, clipIds: sourceClipIds }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const next = await response.json() as AiJob
      createJobAttempt.current = null
      setJob(next); setJobs(current => [next, ...current.filter(item => item.id !== next.id)])
      setProposal(null); setEtag(null); setSavedDraftSignature(null); confirmKey.current = null
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'AI job could not be started.')
    } finally { setLoading(false) }
  }

  const reprocessJob = async () => {
    if (!job || !['FAILED', 'COMPLETED'].includes(job.status)) return
    if (hasUnsavedDraftChanges) { setError('Save the current proposal edits before reprocessing.'); return }
    await startJob(job.sourceClipIds)
  }

  const selectJob = async (jobId: string) => {
    const selectedJob = jobs.find(item => item.id === jobId) ?? null
    setJob(selectedJob); setProposal(null); setEtag(null); setSavedDraftSignature(null); setError(null)
    const existing = proposalRows.find(item => item.aiJobId === jobId)
    if (existing) {
      try { await loadProposal(existing.id) }
      catch (reason) { setError(reason instanceof Error ? reason.message : 'Proposal could not be loaded.') }
    }
  }

  const createProposal = async () => {
    if (!job || job.status !== 'COMPLETED') return
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-jobs/${job.id}/proposal`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrfToken(), 'Idempotency-Key': idempotencyKey() }, body: JSON.stringify({ timeZoneId: Intl.DateTimeFormat().resolvedOptions().timeZone }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const created = await response.json() as Proposal
      setProposal(created); setSavedDraftSignature(JSON.stringify(created.draft)); setEtag(response.headers.get('ETag')); confirmKey.current = null
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Proposal could not be created.')
    } finally { setLoading(false) }
  }

  const updateDraft = (update: (draft: ProposalDraft) => ProposalDraft) => {
    setProposal(current => current ? { ...current, draft: update(current.draft) } : current)
    confirmKey.current = null
  }

  const saveDraft = async () => {
    if (!proposal || !etag) return
    setLoading(true); setError(null)
    try {
      const mappings = proposal.draft.temporalSuggestions.map(({ sourceItemId, target, targetItemId }) => ({ sourceItemId, target, targetItemId }))
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await csrfToken(), 'If-Match': etag }, body: JSON.stringify({ timeZoneId: proposal.draft.timeZoneId, activity: proposal.draft.activity, commitments: proposal.draft.commitments, temporalMappings: mappings }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const saved = await response.json() as Proposal
      setProposal(saved); setSavedDraftSignature(JSON.stringify(saved.draft)); setEtag(response.headers.get('ETag')); confirmKey.current = null
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Proposal draft could not be saved.')
    } finally { setLoading(false) }
  }

  const confirm = async () => {
    if (!proposal || !etag) return
    confirmKey.current ??= idempotencyKey()
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}/confirm`, { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': await csrfToken(), 'If-Match': etag, 'Idempotency-Key': confirmKey.current } })
      if (!response.ok) throw new Error(await readProblem(response))
      const receipt = await response.json() as Proposal['receipt']
      setProposal(current => current ? {
        ...current,
        state: 'CONFIRMED',
        receipt,
        draft: {
          ...current.draft,
          temporalSuggestions: current.draft.temporalSuggestions.map(item => {
            if (item.target === 'ACTIVITY') return { ...item, status: 'USER_CONFIRMED' as const, confirmedDateLocal: current.draft.activity.activityDateLocal, confirmedLocalTime: item.temporalKind === 'TIME_OF_DAY' ? (item.timeRole === 'END' ? current.draft.activity.activityEndTimeLocal : item.timeRole === 'START' ? current.draft.activity.activityTimeLocal : null) : null }
            if (item.target === 'COMMITMENT') {
              const target = current.draft.commitments.find(commitment => commitment.itemId === item.targetItemId)
              return target?.selected ? { ...item, status: 'USER_CONFIRMED' as const, confirmedDateLocal: target.dueDate } : { ...item, status: 'UNRESOLVED' as const, confirmedDateLocal: null }
            }
            return item
          }),
        },
      } : current); setConfirmOpen(false)
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'Proposal could not be confirmed.')
    } finally { setLoading(false) }
  }

  const changeState = async (operation: 'discard' | 'restore') => {
    if (!proposal || !etag) return
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}/${operation}`, { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': await csrfToken(), 'If-Match': etag } })
      if (!response.ok) throw new Error(await readProblem(response))
      const changed = await response.json() as Proposal
      setProposal(changed); setSavedDraftSignature(JSON.stringify(changed.draft)); setEtag(response.headers.get('ETag')); setDiscardOpen(false)
    } catch (reason) { setError(reason instanceof Error ? reason.message : `Proposal could not be ${operation}ed.`)
    } finally { setLoading(false) }
  }

  const transcript = useMemo(() => job?.result?.transcriptions?.map(item => item.transcript).join('\n\n') ?? job?.result?.transcript ?? '', [job])
  const activity = proposal?.draft.activity
  const proposalCustomer = customers.find(item => item.id === activity?.customerId)
  const draftSignature = proposal ? JSON.stringify(proposal.draft) : null
  const hasUnsavedDraftChanges = Boolean(proposal?.state === 'DRAFT' && draftSignature !== savedDraftSignature)
  const selectedCommitments = proposal?.draft.commitments.filter(item => item.selected) ?? []
  const canConfirm = Boolean(activity?.customerId && activity.activityDateLocal && activity.activityTimeLocal && activity.type && activity.status &&
    selectedCommitments.every(item => item.assignedUserId) && !hasUnsavedDraftChanges)
  const pendingItems = [
    !activity?.customerId ? 'Select an existing Customer.' : null,
    !activity?.type ? 'Choose the Activity type.' : null,
    !activity?.status ? 'Choose whether the Activity is completed or planned.' : null,
    !activity?.activityDateLocal ? 'Resolve the Activity date.' : null,
    !activity?.activityTimeLocal ? 'Add the Activity start time.' : null,
    ...selectedCommitments.filter(item => !item.assignedUserId).map(item => `Choose an owner for “${item.description}”.`),
  ].filter((value): value is string => Boolean(value))

  const updateTemporalTarget = (sourceItemId: string, selection: string) => {
    const target = selection.startsWith('COMMITMENT:') ? 'COMMITMENT' : (selection || null) as ProposalTemporal['target']
    const targetItemId = selection.startsWith('COMMITMENT:') ? selection.slice('COMMITMENT:'.length) : null
    updateDraft(draft => {
      const suggestion = draft.temporalSuggestions.find(item => item.sourceItemId === sourceItemId)
      const temporalSuggestions = draft.temporalSuggestions.map(item => item.sourceItemId === sourceItemId
        ? { ...item, target, targetItemId, status: (item.proposedDateLocal || item.proposedLocalTime) && target ? 'PROPOSED' as const : 'UNRESOLVED' as const }
        : item)
      let activityDraft = draft.activity
      let commitmentDrafts = draft.commitments
      if (suggestion?.target === 'ACTIVITY' && suggestion.interpretation === 'EXACT' &&
        suggestion.proposedDateLocal && target !== 'ACTIVITY' && activityDraft.activityDateLocal === suggestion.proposedDateLocal)
        activityDraft = { ...activityDraft, activityDateLocal: null }
      if (suggestion?.target === 'COMMITMENT' && suggestion.targetItemId && suggestion.proposedDateLocal &&
        (target !== 'COMMITMENT' || targetItemId !== suggestion.targetItemId))
        commitmentDrafts = commitmentDrafts.map(item => item.itemId === suggestion.targetItemId && item.dueDate === suggestion.proposedDateLocal
          ? { ...item, dueDate: null } : item)
      if (!suggestion?.proposedDateLocal || suggestion.interpretation === 'APPROXIMATE_PERIOD' || suggestion.interpretation === 'UNRESOLVED')
        return { ...draft, activity: activityDraft, commitments: commitmentDrafts, temporalSuggestions }
      if (target === 'ACTIVITY' && suggestion.interpretation === 'EXACT')
        return { ...draft, temporalSuggestions, activity: { ...activityDraft, activityDateLocal: suggestion.proposedDateLocal }, commitments: commitmentDrafts }
      if (target === 'COMMITMENT' && targetItemId)
        return { ...draft, temporalSuggestions, activity: activityDraft, commitments: commitmentDrafts.map(item => item.itemId === targetItemId ? { ...item, dueDate: suggestion.proposedDateLocal } : item) }
      return { ...draft, temporalSuggestions, activity: activityDraft, commitments: commitmentDrafts }
    })
  }

  const temporalDescription = (item: ProposalTemporal) => {
    if (item.interpretation === 'TIME_OF_DAY') return item.proposedLocalTime ? `Proposed activity time: ${item.proposedLocalTime}. Review or edit it before confirming.` : `Time needs review: “${item.originalText}”.`
    if (item.interpretation === 'BEFORE' && item.boundaryDateLocal)
      return `Before ${item.boundaryDateLocal}; latest safe CRM date proposed: ${item.proposedDateLocal ?? 'not resolved'}.`
    if (item.interpretation === 'ON_OR_BEFORE' && item.boundaryDateLocal)
      return `No later than ${item.boundaryDateLocal}; review the proposed CRM date ${item.proposedDateLocal ?? 'before saving'}.`
    if (item.interpretation === 'AFTER' && item.boundaryDateLocal)
      return `After ${item.boundaryDateLocal}; earliest safe CRM date proposed: ${item.proposedDateLocal ?? 'not resolved'}.`
    if (item.interpretation === 'ON_OR_AFTER' && item.boundaryDateLocal)
      return `On or after ${item.boundaryDateLocal}; review the proposed CRM date ${item.proposedDateLocal ?? 'before saving'}.`
    if (item.interpretation === 'APPROXIMATE_PERIOD') return `Approximate period: “${item.originalText}”. Choose an exact date if needed.`
    if (item.interpretation === 'DATE_RANGE' || item.temporalKind === 'DATE_RANGE') return `Date range: “${item.originalText}”. Choose one exact CRM date only if appropriate.`
    if (item.temporalKind === 'WEEKDAY' && !item.proposedDateLocal) return `Weekday reference is ambiguous: “${item.originalText}”. Choose the date manually.`
    if (item.temporalKind === 'RELATIVE_DURATION' && !item.proposedDateLocal) return `Relative duration needs a reliable recording date or manual resolution: “${item.originalText}”.`
    if (item.temporalKind === 'RELATIVE_DAY' && !item.proposedDateLocal) return `Relative date needs a reliable recording date or manual resolution: “${item.originalText}”.`
    return item.proposedDateLocal ? `Proposed date: ${item.proposedDateLocal}.` : `Date needs review: “${item.originalText}”.`
  }

  const interpretationDescription = (value: CommercialInterpretation | null) => {
    if (!value) return null
    return [
      value.activityType ? `Activity ${value.activityType}` : null,
      value.activityStatus ? `Status ${value.activityStatus}` : null,
      value.actorRole !== 'NOT_APPLICABLE' ? `Actor ${value.actorRole}` : null,
      value.actionIntent !== 'NOT_APPLICABLE' ? `Intent ${value.actionIntent}` : null,
      value.commitmentCategory ? `Category ${value.commitmentCategory}` : null,
      value.commercialSignal ? `Signal ${value.commercialSignal}` : null,
      value.temporal ? `Temporal ${value.temporal.kind} · ${value.temporal.target} · ${value.temporal.constraint}` : null,
    ].filter((part): part is string => Boolean(part)).join(' · ')
  }

  return <div className="private-note-ai-workflow">
    <button type="button" className="secondary-button" aria-expanded={open} onClick={() => setOpen(value => !value)}>{open ? 'Hide AI review' : 'Process and review'}</button>
    {open && <section className="ai-proposal-panel" aria-label="Private AI job and proposal review" style={{ minWidth: 0, maxWidth: '100%', boxSizing: 'border-box' }}>
      <h3>Process, review and confirm</h3>
      <p>AI results stay private until you explicitly confirm the CRM records.</p>
      {error && <p role="alert" className="feedback error-feedback">{error}</p>}
      {loading && <p role="status">Working…</p>}
      {!job && <button type="button" onClick={() => void startJob()} disabled={loading || !initialLoadComplete || clips.length === 0}>Process saved audio</button>}
      {jobs.length > 1 && <label>AI Job<select value={job?.id ?? ''} onChange={event => void selectJob(event.target.value)}>{jobs.map(item => <option key={item.id} value={item.id}>{item.status} · {item.id.slice(0, 8)}</option>)}</select></label>}
      {job && <div className="ai-job-status"><p>Job status: <strong>{job.status}</strong></p>{['FAILED', 'COMPLETED'].includes(job.status) && <div className="ai-job-reprocess"><button type="button" className="secondary-button" onClick={() => void reprocessJob()} disabled={loading || hasUnsavedDraftChanges || hasActiveJob}>Reprocess with AI</button><p className="ai-proposal-subtle">Creates a separate job for the same clips using the currently deployed AI prompt and provider. Earlier results and proposals remain available; processing does not write to the CRM.</p>{hasUnsavedDraftChanges && <p role="status">Save the current proposal edits before reprocessing.</p>}{hasActiveJob && <p role="status">Wait for the active AI Job on this note to finish before reprocessing.</p>}</div>}{job.status === 'FAILED' && <p>The job failed. Its result remains in history; reprocessing starts a new job rather than changing this one.</p>}{job.status === 'COMPLETED' && <>
        <details className="ai-review-disclosure"><summary>Read full transcript</summary><div className="private-ai-transcript" role="region" aria-label="Full transcript" tabIndex={0} style={{ maxWidth: '100%', whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{formatTranscriptForDisplay(transcript)}</div></details>
        {!proposal && <button type="button" onClick={() => void createProposal()} disabled={loading}>Review results</button>}
      </>}</div>}
      {proposal && activity && <div className="ai-proposal-review">
        <p>Proposal: <strong>{proposal.state}</strong></p>
        {proposal.state === 'DISCARDED' && <button type="button" onClick={() => void changeState('restore')} disabled={loading}>Restore proposal</button>}
        {hasUnsavedDraftChanges && <p role="status">Save your draft changes before confirming.</p>}
        {proposal.state === 'DRAFT' && <>
          <section className="ai-proposal-card" aria-labelledby="ai-activity-heading">
            <div className="ai-proposal-card-heading"><div><h4 id="ai-activity-heading">Activity</h4><p>Review the suggested visit and edit anything that needs correction.</p></div><span className="ai-proposal-badge">Private draft</span></div>
            <div className="ai-proposal-field-grid">
              <SearchableSelect label="Existing Customer" ariaLabel="AI proposal Customer" value={activity.customerId ?? ''} selectedOption={proposalCustomer ? { value: proposalCustomer.id, label: proposalCustomer.legalName } : undefined} options={customers.map(item => ({ value: item.id, label: item.legalName }))} loading={false} placeholder="Search existing customers" emptyLabel="No matching customers." onQueryChange={setCustomerQuery} onLoadMore={() => undefined} hasMore={false} onChange={value => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, customerId: value || null, contactIds: [] } }))} />
              <label>Activity title<input value={activity.title} maxLength={200} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, title: event.target.value } }))} /></label>
              <label>Type<select value={activity.type ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, type: event.target.value || null } }))}><option value="">Choose type</option>{['VISIT', 'CALL', 'EMAIL', 'MEETING', 'MESSAGE'].map(value => <option key={value}>{value}</option>)}</select></label>
              <label>Status<select value={activity.status ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, status: event.target.value || null } }))}><option value="">Choose status</option>{['PLANNED', 'COMPLETED', 'CANCELLED'].map(value => <option key={value}>{value}</option>)}</select></label>
              <label>Activity date<input type="date" value={activity.activityDateLocal ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, activityDateLocal: event.target.value || null } }))} /></label>
              <label>Start time<input type="time" value={activity.activityTimeLocal ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, activityTimeLocal: event.target.value || null } }))} /></label>
              <label>End time (optional)<input type="time" value={activity.activityEndTimeLocal ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, activityEndTimeLocal: event.target.value || null } }))} /></label>
            </div>
            <p className="ai-proposal-subtle">The Activity date is an editable proposal. Confirm or correct it before creating the CRM record.</p>
            <label className="ai-proposal-wide-field">Summary<textarea value={activity.summary ?? ''} maxLength={2000} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, summary: event.target.value || null } }))} /></label>
            {proposal.draft.commitments.length > 0 && <section className="ai-proposal-commitments" aria-labelledby="ai-commitments-heading">
              <div className="ai-proposal-card-heading"><div><h4 id="ai-commitments-heading">Commitments</h4><p>Include only internal actions you want to track in Dictatia.</p></div><span>{selectedCommitments.length} selected</span></div>
              <div className="ai-proposal-commitment-list">{proposal.draft.commitments.map((item, index) => {
                const temporal = proposal.draft.temporalSuggestions.filter(value => value.target === 'COMMITMENT' && value.targetItemId === item.itemId)
                return <article className="ai-proposal-commitment-card" key={item.itemId}>
                  <div className="ai-proposal-commitment-heading"><label className="checkbox-label"><input type="checkbox" checked={item.selected} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, selected: event.target.checked } : value) }))} /> Include in CRM</label><span className="ai-proposal-category">{item.category}</span></div>
                  <label>Description<input value={item.description} maxLength={2000} aria-label={`Commitment ${index + 1} description`} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, description: event.target.value } : value) }))} /></label>
                  {temporal.map(value => <p className="ai-proposal-temporal-hint" key={value.sourceItemId}>{temporalDescription(value)}</p>)}
                  <div className="ai-proposal-commitment-fields">
                    <label>Due date<input type="date" aria-label={`Due date for ${item.description}`} value={item.dueDate ?? ''} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, dueDate: event.target.value || null } : value) }))} /></label>
                    <label>Owner<select aria-label={`Owner for ${item.description}`} value={item.assignedUserId ?? ''} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, assignedUserId: event.target.value || null } : value) }))}><option value="">Choose an active member</option>{activeUsers.map(user => <option key={user.id} value={user.id}>{user.displayName}</option>)}</select></label>
                    <label>Category<select aria-label={`Category for ${item.description}`} value={item.category} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, category: event.target.value } : value) }))}>{['TASK', 'FOLLOW_UP', 'DELIVERABLE', 'OTHER'].map(value => <option key={value}>{value}</option>)}</select></label>
                  </div>
                  {!item.assignedUserId && <p className="ai-proposal-subtle">No owner selected. Client actions must not be assigned to a Dictatia member automatically.</p>}
                </article>
              })}</div>
            </section>}
            {activity.customerId && contacts.length > 0 && <details className="ai-review-disclosure"><summary>Associate existing contacts (optional)</summary><fieldset className="ai-proposal-contact-list"><legend>Contacts at {proposalCustomer?.legalName ?? 'this Customer'}</legend>{contacts.map(contact => <label className="checkbox-label" key={contact.id}><input type="checkbox" checked={activity.contactIds.includes(contact.id)} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, contactIds: event.target.checked ? [...draft.activity.contactIds, contact.id] : draft.activity.contactIds.filter(id => id !== contact.id) } }))} /> {contact.name}</label>)}</fieldset></details>}
            <details className="ai-review-disclosure"><summary>Additional Activity details</summary><div className="ai-proposal-field-grid"><label>Notes<textarea value={activity.notes ?? ''} maxLength={20000} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, notes: event.target.value || null } }))} /></label><label>Location<input value={activity.location ?? ''} maxLength={500} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, location: event.target.value || null } }))} /></label><label>Activity owner<select value={activity.responsibleUserId ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, responsibleUserId: event.target.value || null } }))}><option value="">Unassigned</option>{activeUsers.map(user => <option key={user.id} value={user.id}>{user.displayName}</option>)}</select></label></div></details>
          </section>
          {pendingItems.length > 0 && <section className="ai-proposal-pending" aria-labelledby="ai-pending-heading"><h4 id="ai-pending-heading">Still needed</h4><ul>{pendingItems.map(value => <li key={value}>{value}</li>)}</ul></section>}
          {proposal.draft.temporalSuggestions.some(item => item.target === null || item.interpretation === 'UNRESOLVED' || item.interpretation === 'APPROXIMATE_PERIOD') && <section className="ai-proposal-pending" aria-labelledby="ai-temporal-heading"><h4 id="ai-temporal-heading">Dates to resolve</h4>{proposal.draft.temporalSuggestions.filter(item => item.target === null || item.interpretation === 'UNRESOLVED' || item.interpretation === 'APPROXIMATE_PERIOD').map(item => <div className="ai-proposal-temporal-review" key={item.sourceItemId}><p>{temporalDescription(item)}</p>{item.target === null && <label>Apply this reference to<select aria-label={`Apply temporal phrase ${item.sourceItemId}`} value="" onChange={event => updateTemporalTarget(item.sourceItemId, event.target.value)}><option value="">Choose a target</option><option value="ACTIVITY">Activity date</option>{proposal.draft.commitments.map(value => <option key={value.itemId} value={`COMMITMENT:${value.itemId}`}>Commitment: {value.description.slice(0, 60)}</option>)}</select></label>}</div>)}</section>}
          <details className="ai-review-disclosure"><summary>{`View extracted evidence (${proposal.sourceItems.length})`}</summary><div className="ai-proposal-evidence-list">{proposal.sourceItems.map(item => <article className="ai-proposal-source-item" key={item.itemId}><strong>{item.kind.replaceAll('_', ' ')}</strong><p>{item.text} <small>({item.certainty})</small></p><blockquote>{item.evidence}</blockquote>{interpretationDescription(item.interpretation) && <p className="ai-proposal-temporal-hint">Suggested interpretation: {interpretationDescription(item.interpretation)}</p>}</article>)}{proposal.draft.temporalSuggestions.map(item => <article className="ai-proposal-source-item" key={item.sourceItemId}><strong>Temporal reference</strong><p>{item.originalText} <small>({item.certainty})</small></p><blockquote>{item.evidence}</blockquote><p>{temporalDescription(item)}</p><label>Target for “{item.originalText}”<select aria-label={`Target for ${item.originalText}`} value={item.target === 'COMMITMENT' ? `COMMITMENT:${item.targetItemId}` : item.target ?? ''} onChange={event => updateTemporalTarget(item.sourceItemId, event.target.value)}><option value="">Unresolved</option><option value="ACTIVITY">Activity date</option>{proposal.draft.commitments.map(value => <option key={value.itemId} value={`COMMITMENT:${value.itemId}`}>Commitment: {value.description.slice(0, 60)}</option>)}</select></label></article>)}</div></details>
          <div className="record-actions ai-proposal-actions"><button type="button" onClick={() => void saveDraft()} disabled={loading}>Save draft</button><button type="button" className="secondary-button" onClick={() => setDiscardOpen(true)} disabled={loading}>Discard proposal</button><button type="button" onClick={() => setConfirmOpen(true)} disabled={loading || !canConfirm}>Confirm Activity and {selectedCommitments.length} commitment{selectedCommitments.length === 1 ? '' : 's'}</button></div>
        </>}
      {proposal.receipt && <section className="ai-proposal-confirmed-values" aria-label="Human-confirmed CRM values"><p role="status">Created Activity {proposal.receipt.activityId} and {proposal.receipt.commitmentIds.length} Commitment(s).</p><p>Activity date confirmed: {proposal.draft.activity.activityDateLocal ?? 'not set'}; start time confirmed: {proposal.draft.activity.activityTimeLocal ?? 'not set'}.</p>{proposal.draft.temporalSuggestions.filter(item => item.status === 'USER_CONFIRMED').length > 0 && <ul>{proposal.draft.temporalSuggestions.filter(item => item.status === 'USER_CONFIRMED').map(item => <li key={item.sourceItemId}>Confirmed from “{item.originalText}”: {item.confirmedDateLocal ?? item.confirmedLocalTime ?? 'reviewed'}.</li>)}</ul>}</section>}
      </div>}
    </section>}
    {confirmOpen && <ConfirmationDialog title="Confirm CRM records?" description={`This will create Activity “${activity?.title ?? ''}” for ${proposalCustomer?.legalName ?? 'the selected Customer'} and ${selectedCommitments.length} selected Commitment${selectedCommitments.length === 1 ? '' : 's'}. Review the saved proposal and dates before continuing.`} confirmLabel="Confirm and create" isSubmitting={loading} onCancel={() => { if (!loading) setConfirmOpen(false) }} onConfirm={() => void confirm()} />}
    {discardOpen && <ConfirmationDialog title="Discard proposal?" description="The proposal remains private and can be restored while its AI Job exists." confirmLabel="Discard proposal" isSubmitting={loading} onCancel={() => { if (!loading) setDiscardOpen(false) }} onConfirm={() => void changeState('discard')} />}
  </div>
}

async function csrfToken() {
  const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store' })
  if (!response.ok) throw new Error('Unable to obtain a CSRF token.')
  return (await response.json() as { token: string }).token
}

function formatTranscriptForDisplay(transcript: string) {
  return transcript.replace(/([.!?])(["'”’)]*)(?:\s+)(?=[A-ZÁÉÍÓÚÜÑ¿¡])/gu, (match, punctuation: string, closing: string, offset: number, source: string) => {
    const previous = source.slice(Math.max(0, offset - 8), offset).toLocaleLowerCase()
    if (/\b(?:sr|sra|dr|dra|etc)\.$/u.test(previous.trim())) return match
    return `${punctuation}${closing}\n\n`
  })
}

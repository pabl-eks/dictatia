import { useEffect, useMemo, useRef, useState } from 'react'
import { ConfirmationDialog } from './ConfirmationDialog'
import { SearchableSelect } from './SearchableSelect'
import { localizedFailureMessage, Phrase, useLocalization, type TranslationKey } from './localization'

type Clip = { id: string }
type Note = { id: string; audioClips?: Clip[] }
type AiJob = { id: string; privateNoteId: string; sourceClipIds: string[]; status: string; result: { schemaVersion?: number; transcript?: string; transcriptions?: { clipId: string; transcript: string }[]; extraction?: { summary?: string; keyPoints?: string[] }; warnings?: string[] } | null }
type TemporalInterpretation = { kind: string; target: string; constraint: string; localDate: string | null; endLocalDate: string | null; relativeOffsetDays: number | null; relativeAmount: number | null; relativeUnit: string | null; weekday: string | null; weekdayQualifier: string | null; localTime: string | null; timeRole: string; relatedItemIndex: number | null; corroboratingDayOfMonth: number | null }
type CommercialInterpretation = { activityType: string | null; activityStatus: string | null; actorRole: string; actionIntent: string; commitmentCategory: string | null; commercialSignal: string | null; temporal: TemporalInterpretation | null }
type ProposalSourceItem = { itemId: string; kind: string; text: string; evidence: string; certainty: string; clipId: string; interpretation: CommercialInterpretation | null }
type TemporalExplanation = { code: string; days?: number | null }
type ProposalTemporal = { sourceItemId: string; originalText: string; evidence: string; certainty: string; clipId: string; target: 'ACTIVITY' | 'COMMITMENT' | null; targetItemId: string | null; proposedDateLocal: string | null; interpretation: 'EXACT' | 'BEFORE' | 'ON_OR_BEFORE' | 'AFTER' | 'ON_OR_AFTER' | 'APPROXIMATE_PERIOD' | 'UNRESOLVED' | 'TIME_OF_DAY' | 'DATE_RANGE'; boundaryDateLocal: string | null; resolutionBasis: 'EXPLICIT_ABSOLUTE' | 'SAME_SENTENCE_YEAR_INHERITED' | 'CAPTURE_TIMESTAMP_RELATIVE' | 'CAPTURE_TIMESTAMP_RELATIVE_DURATION' | 'CAPTURE_TIMESTAMP_WEEKDAY' | 'FILE_METADATA_RELATIVE' | 'FILE_METADATA_RELATIVE_DURATION' | 'FILE_METADATA_WEEKDAY' | 'SYSTEM_TIMESTAMP_RELATIVE' | 'SYSTEM_TIMESTAMP_RELATIVE_DURATION' | 'SYSTEM_TIMESTAMP_WEEKDAY' | 'ACTIVITY_DATE_RELATIVE' | 'ACTIVITY_DATE_RELATIVE_DURATION' | 'ACTIVITY_DATE_WEEKDAY' | 'EXPLICIT_TIME' | 'EXPLICIT_RANGE' | 'SAME_ACTIVITY_PERIOD_INFERRED' | 'CONTEXTUAL_DATE' | 'OPERATIONAL_CONVENTION' | null; status: 'UNRESOLVED' | 'PROPOSED' | 'USER_CONFIRMED'; temporalKind?: string | null; constraint?: string | null; timeRole?: string | null; relativeAmount?: number | null; relativeUnit?: string | null; weekday?: string | null; weekdayQualifier?: string | null; proposedLocalTime?: string | null; confirmedDateLocal?: string | null; confirmedLocalTime?: string | null; warningCode?: string | null; alternativeDateLocal?: string | null; referenceDateLocal?: string | null; contextualMonthYear?: boolean; confidence?: 'HIGH' | 'MEDIUM' | 'LOW' | null; dateKind?: 'EXACT' | 'CALCULATED' | 'APPROXIMATE' | null; explanation?: string | null; explanationMessages?: TemporalExplanation[] | null; referenceSource?: string | null }
type ProposalCommitment = { itemId: string; sourceItemId: string; selected: boolean; description: string; category: string; assignedUserId: string | null; dueDate: string | null }
type NewCustomerDraft = { legalName: string; tradeName: string | null; taxIdentifier: string | null; taxCountryCode: string; email: string | null; phone: string | null; website: string | null; notes: string | null; commercialGroupId: string | null }
type ContactResolution = { sourceItemId: string; mention: string; contactId: string | null; state: 'UNINITIALIZED' | 'AUTO_SUGGESTED' | 'USER_SELECTED' | 'USER_DISMISSED' }
type ProposalActivity = { customerId: string | null; customerDecisionState: string; suggestedCustomerId: string | null; newCustomer: NewCustomerDraft | null; acknowledgedDuplicateIds: string[]; title: string; type: string | null; status: string | null; activityDateLocal: string | null; activityDateState: string; activityDateSource: string | null; activityDateSourceClipId: string | null; activityTimeLocal: string | null; activityEndTimeLocal: string | null; notes: string | null; summary: string | null; location: string | null; responsibleUserId: string | null; contactIds: string[]; contactResolutions: ContactResolution[] }
type ProposalDraft = { timeZoneId: string; activity: ProposalActivity; commitments: ProposalCommitment[]; temporalSuggestions: ProposalTemporal[] }
type Proposal = { id: string; aiJobId: string; privateNoteId: string; proposalSchemaVersion?: number; state: string; sourceItems: ProposalSourceItem[]; draft: ProposalDraft; receipt: { activityId: string; commitmentIds: string[]; confirmedAtUtc: string; customerId?: string | null } | null }
type ProposalList = { items: { id: string; aiJobId: string; privateNoteId: string; state: string }[] }
type Customer = { id: string; legalName: string; tradeName?: string | null }
type Contact = { id: string; name: string }
type CustomerMatch = { sourceItemId: string; mention: string; status: string; candidates: { customerId: string; displayName: string; matchKind: 'EXACT' | 'POSSIBLE' }[] }
type CustomerMatchesResponse = { mentions: CustomerMatch[]; newCustomerCandidates: CustomerMatch['candidates']; newCustomerMatchStatus: string }
type ActiveUser = { id: string; displayName: string; email: string }
type CustomerPage = { items: Customer[] }
type ContactPage = { items: Contact[] }
type ActiveUserPage = { items: ActiveUser[] }

const temporalExplanationKeys = {
  stated_in_source: 'ai.temporalExplanation.stated_in_source',
  exclusive_boundary: 'ai.temporalExplanation.exclusive_boundary',
  calendar_day_calculation: 'ai.temporalExplanation.calendar_day_calculation',
  unverified_file_metadata: 'ai.temporalExplanation.unverified_file_metadata',
  upload_or_system_reference: 'ai.temporalExplanation.upload_or_system_reference',
  uncertain_interpretation: 'ai.temporalExplanation.uncertain_interpretation',
  early_next_month: 'ai.temporalExplanation.early_next_month',
  conflicting_years: 'ai.temporalExplanation.conflicting_years',
  first_week_of_month: 'ai.temporalExplanation.first_week_of_month',
  day_in_following_month: 'ai.temporalExplanation.day_in_following_month',
  absolute_weekday_conflict: 'ai.temporalExplanation.absolute_weekday_conflict',
  relative_weekday_conflict: 'ai.temporalExplanation.relative_weekday_conflict',
  relative_weekday: 'ai.temporalExplanation.relative_weekday',
  contextual_calendar_components: 'ai.temporalExplanation.contextual_calendar_components',
  recovered_action_link: 'ai.temporalExplanation.recovered_action_link',
  conflicting_commitment_dates: 'ai.temporalExplanation.conflicting_commitment_dates',
  explicit_start_end: 'ai.temporalExplanation.explicit_start_end',
} as const satisfies Record<string, TranslationKey>

function idempotencyKey() { return `${crypto.randomUUID()}${crypto.randomUUID()}` }

export function PrivateNoteAiWorkflow({ note, readProblem }: {
  note: Note
  readProblem: (response: Response) => Promise<string>
}) {
  const { t, phrase, formatDate, formatNumber } = useLocalization()
  const getCsrfToken = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include', cache: 'no-store' })
    if (!response.ok) throw new Error(t('error.csrfTokenUnavailable'))
    const body = await response.json() as { token?: string }
    if (!body.token) throw new Error(t('error.csrfTokenUnavailable'))
    return body.token
  }
  const failureMessage = (reason: unknown) => localizedFailureMessage(reason, t)
  const [open, setOpen] = useState(false)
  const [jobs, setJobs] = useState<AiJob[]>([])
  const [proposalRows, setProposalRows] = useState<ProposalList['items']>([])
  const [job, setJob] = useState<AiJob | null>(null)
  const [proposal, setProposal] = useState<Proposal | null>(null)
  const [savedDraftSignature, setSavedDraftSignature] = useState<string | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [customers, setCustomers] = useState<Customer[]>([])
  const [customerQuery, setCustomerQuery] = useState('')
  const [customerMatches, setCustomerMatches] = useState<CustomerMatch[]>([])
  const [duplicateCandidates, setDuplicateCandidates] = useState<CustomerMatch['candidates']>([])
  const [newCustomerMatchStatus, setNewCustomerMatchStatus] = useState('NO_DRAFT')
  const [duplicateCandidatesLoading, setDuplicateCandidatesLoading] = useState(false)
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
  const activity = proposal?.draft.activity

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
    } catch (reason) { setError(failureMessage(reason))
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
    await loadCustomerMatches(loaded)
  }

  const loadCustomerMatches = async (loaded: Proposal) => {
    if (loaded.state !== 'DRAFT') return
    setDuplicateCandidatesLoading(true)
    try {
      const response = await fetch(`/api/v1/ai-proposals/${loaded.id}/customer-matches`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) return
      const body = await response.json() as CustomerMatchesResponse
      setCustomerMatches(body.mentions)
      setDuplicateCandidates(body.newCustomerCandidates)
      setNewCustomerMatchStatus(body.newCustomerMatchStatus)
      const activity = loaded.draft.activity
      if (activity.customerDecisionState !== 'UNINITIALIZED') return

      let nextActivity: ProposalActivity | null = null
      if (body.mentions.length === 1 && body.mentions[0].status === 'EXACT_MATCH') {
        const exact = body.mentions[0].candidates.filter(candidate => candidate.matchKind === 'EXACT')
        if (exact.length === 1) {
          nextActivity = { ...activity, customerId: exact[0].customerId, customerDecisionState: 'AUTO_SUGGESTED', suggestedCustomerId: exact[0].customerId, newCustomer: null, acknowledgedDuplicateIds: [] }
        }
      } else if (body.mentions.length === 1 && body.mentions[0].status === 'NO_MATCH') {
        nextActivity = { ...activity, customerId: null, customerDecisionState: 'AUTO_NEW_CUSTOMER_DRAFT', suggestedCustomerId: null,
          newCustomer: createNewCustomerDraft(body.mentions[0].mention), acknowledgedDuplicateIds: [] }
      } else if (body.mentions.length === 0 && (loaded.proposalSchemaVersion ?? 2) >= 2) {
        nextActivity = { ...activity, customerId: null, customerDecisionState: 'AUTO_NEW_CUSTOMER_DRAFT', suggestedCustomerId: null,
          newCustomer: createNewCustomerDraft(''), acknowledgedDuplicateIds: [] }
      }
      if (nextActivity) setProposal(current => {
        if (current && current.id !== loaded.id) return current
        const source = current ?? loaded
        return source.draft.activity.customerDecisionState === 'UNINITIALIZED'
          ? { ...source, draft: { ...source.draft, activity: nextActivity! } }
          : source
      })
    } catch { setCustomerMatches([]); setDuplicateCandidates([]); setNewCustomerMatchStatus('NO_DRAFT') }
    finally { setDuplicateCandidatesLoading(false) }
  }

  useEffect(() => { if (open) { setInitialLoadComplete(false); void load() } }, [open, note.id])
  useEffect(() => {
    if (!open || !job || !['PENDING', 'PROCESSING'].includes(job.status)) return
    const timer = window.setInterval(() => {
      void fetch(`/api/v1/ai-jobs/${job.id}`, { credentials: 'include', cache: 'no-store' })
        .then(async response => { if (!response.ok) throw new Error(await readProblem(response)); return await response.json() as AiJob })
        .then(next => { setJob(next); setJobs(current => current.map(item => item.id === next.id ? next : item)) })
        .catch(reason => setError(failureMessage(reason)))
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
    if (!proposal || !activity?.customerId || contacts.length === 0) return
    const mentions = proposal.sourceItems.filter(item => item.kind === 'CONTACT_MENTION')
    if (mentions.length === 0) return
    const known = activity.contactResolutions ?? []
    const updated = mentions.flatMap(item => {
      const prior = known.find(value => value.sourceItemId === item.itemId)
      if (prior && prior.state !== 'UNINITIALIZED') return []
      const exact = contacts.filter(contact => normalizeEntityName(contact.name) === normalizeEntityName(item.text))
      if (exact.length !== 1) return []
      return [{ sourceItemId: item.itemId, mention: item.text, contactId: exact[0].id, state: 'AUTO_SUGGESTED' as const }]
    })
    if (updated.length === 0) return
    setProposal(current => current?.id === proposal.id && current.draft.activity.customerId === activity.customerId
      ? { ...current, draft: { ...current.draft, activity: { ...current.draft.activity,
        contactIds: [...new Set([...current.draft.activity.contactIds, ...updated.map(item => item.contactId!)])],
        contactResolutions: [...(current.draft.activity.contactResolutions ?? []).filter(item => !updated.some(value => value.sourceItemId === item.sourceItemId)), ...updated] } } }
      : current)
  }, [proposal?.id, proposal?.sourceItems, activity?.customerId, contacts])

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
    if (!initialLoadComplete || sourceClipIds.length === 0) { setError(t('ai.saveClipFirst')); return }
    const fingerprint = `${note.id}|${sourceClipIds.join('|')}`
    const key = createJobAttempt.current?.fingerprint === fingerprint
      ? createJobAttempt.current.key
      : idempotencyKey()
    createJobAttempt.current = { fingerprint, key }
    setLoading(true); setError(null)
    try {
      const csrf = await getCsrfToken()
      const response = await fetch('/api/v1/ai-jobs', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': key }, body: JSON.stringify({ privateNoteId: note.id, clipIds: sourceClipIds }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const next = await response.json() as AiJob
      createJobAttempt.current = null
      setJob(next); setJobs(current => [next, ...current.filter(item => item.id !== next.id)])
      setProposal(null); setEtag(null); setSavedDraftSignature(null); confirmKey.current = null
    } catch (reason) { setError(failureMessage(reason))
    } finally { setLoading(false) }
  }

  const reprocessJob = async () => {
    if (!job || !['FAILED', 'COMPLETED'].includes(job.status)) return
    if (hasUnsavedDraftChanges) { setError(phrase('Save the current proposal edits before reprocessing.')); return }
    await startJob(job.sourceClipIds)
  }

  const selectJob = async (jobId: string) => {
    const selectedJob = jobs.find(item => item.id === jobId) ?? null
    setJob(selectedJob); setProposal(null); setEtag(null); setSavedDraftSignature(null); setError(null)
    const existing = proposalRows.find(item => item.aiJobId === jobId)
    if (existing) {
      try { await loadProposal(existing.id) }
      catch (reason) { setError(failureMessage(reason)) }
    }
  }

  const createProposal = async () => {
    if (!job || job.status !== 'COMPLETED') return
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-jobs/${job.id}/proposal`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await getCsrfToken(), 'Idempotency-Key': idempotencyKey() }, body: JSON.stringify({ timeZoneId: Intl.DateTimeFormat().resolvedOptions().timeZone }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const created = await response.json() as Proposal
      setProposal(created); setSavedDraftSignature(JSON.stringify(created.draft)); setEtag(response.headers.get('ETag')); confirmKey.current = null
      await loadCustomerMatches(created)
    } catch (reason) { setError(failureMessage(reason))
    } finally { setLoading(false) }
  }

  const updateDraft = (update: (draft: ProposalDraft) => ProposalDraft) => {
    setProposal(current => current ? { ...current, draft: update(current.draft) } : current)
    confirmKey.current = null
  }

  const selectCustomer = (customerId: string | null, automatic = false) => updateDraft(draft => ({ ...draft, activity: {
    ...draft.activity, customerId, customerDecisionState: automatic ? 'AUTO_SUGGESTED' : customerId ? 'USER_SELECTED' : 'USER_DISMISSED',
    suggestedCustomerId: automatic ? customerId : null, newCustomer: null, acknowledgedDuplicateIds: [], contactIds: [],
    contactResolutions: (draft.activity.contactResolutions ?? []).map(item => ({ ...item, contactId: null,
      state: item.state === 'USER_DISMISSED' ? 'USER_DISMISSED' : 'UNINITIALIZED' })),
  } }))

  const prepareNewCustomer = () => updateDraft(draft => ({ ...draft, activity: {
    ...draft.activity, customerId: null, suggestedCustomerId: null,
    customerDecisionState: 'USER_EDITED_NEW_CUSTOMER_DRAFT',
    newCustomer: draft.activity.newCustomer ?? createNewCustomerDraft(customerMatches.length === 1 ? customerMatches[0].mention : ''),
    acknowledgedDuplicateIds: [], contactIds: [],
  } }))

  const updateNewCustomer = (field: keyof NewCustomerDraft, value: string | null) => {
    setDuplicateCandidates([])
    setNewCustomerMatchStatus('NEEDS_INPUT')
    updateDraft(draft => ({ ...draft, activity: {
      ...draft.activity,
      customerDecisionState: 'USER_EDITED_NEW_CUSTOMER_DRAFT',
      acknowledgedDuplicateIds: [],
      newCustomer: { ...(draft.activity.newCustomer ?? createNewCustomerDraft('')), [field]: value },
    } }))
  }

  const acknowledgeDistinctCustomer = () => updateDraft(draft => ({ ...draft, activity: {
    ...draft.activity, customerDecisionState: 'USER_CONFIRMED_DISTINCT',
    acknowledgedDuplicateIds: duplicateCandidates.map(item => item.customerId),
  } }))

  const updateActivityDate = (value: string) => updateDraft(draft => ({ ...draft, activity: {
    ...draft.activity, activityDateLocal: value || null,
    activityDateState: value ? 'USER_EDITED' : 'USER_DISMISSED',
    activityDateSource: value ? 'MANUAL' : 'UNRESOLVED', activityDateSourceClipId: null,
  } }))

  const updateContactResolution = (sourceItem: ProposalSourceItem, contactId: string) => updateDraft(draft => {
    const prior = (draft.activity.contactResolutions ?? []).find(item => item.sourceItemId === sourceItem.itemId)
    const nextResolution: ContactResolution = { sourceItemId: sourceItem.itemId, mention: sourceItem.text,
      contactId: contactId || null, state: contactId ? 'USER_SELECTED' : 'USER_DISMISSED' }
    const remainingResolutions = [...(draft.activity.contactResolutions ?? []).filter(item => item.sourceItemId !== sourceItem.itemId), nextResolution]
    const oldContactStillUsed = prior?.contactId && remainingResolutions.some(item => item.contactId === prior.contactId)
    const withoutOldId = prior?.contactId && !oldContactStillUsed
      ? draft.activity.contactIds.filter(id => id !== prior.contactId) : draft.activity.contactIds
    return { ...draft, activity: {
      ...draft.activity,
      contactIds: contactId ? [...new Set([...withoutOldId, contactId])] : withoutOldId,
      contactResolutions: remainingResolutions,
    } }
  })

  const saveDraft = async () => {
    if (!proposal || !etag) return
    setLoading(true); setError(null)
    try {
      const mappings = proposal.draft.temporalSuggestions.map(({ sourceItemId, target, targetItemId }) => ({ sourceItemId, target, targetItemId }))
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await getCsrfToken(), 'If-Match': etag }, body: JSON.stringify({ timeZoneId: proposal.draft.timeZoneId, activity: proposal.draft.activity, commitments: proposal.draft.commitments, temporalMappings: mappings }) })
      if (!response.ok) throw new Error(await readProblem(response))
      const saved = await response.json() as Proposal
      setProposal(saved); setSavedDraftSignature(JSON.stringify(saved.draft)); setEtag(response.headers.get('ETag')); confirmKey.current = null
      await loadCustomerMatches(saved)
    } catch (reason) { setError(failureMessage(reason))
    } finally { setLoading(false) }
  }

  const confirm = async () => {
    if (!proposal || !etag) return
    confirmKey.current ??= idempotencyKey()
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}/confirm`, { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': await getCsrfToken(), 'If-Match': etag, 'Idempotency-Key': confirmKey.current } })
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
    } catch (reason) { setError(failureMessage(reason))
      await loadCustomerMatches(proposal)
    } finally { setLoading(false) }
  }

  const changeState = async (operation: 'discard' | 'restore') => {
    if (!proposal || !etag) return
    setLoading(true); setError(null)
    try {
      const response = await fetch(`/api/v1/ai-proposals/${proposal.id}/${operation}`, { method: 'POST', credentials: 'include', headers: { 'X-CSRF-TOKEN': await getCsrfToken(), 'If-Match': etag } })
      if (!response.ok) throw new Error(await readProblem(response))
      const changed = await response.json() as Proposal
      setProposal(changed); setSavedDraftSignature(JSON.stringify(changed.draft)); setEtag(response.headers.get('ETag')); setDiscardOpen(false)
    } catch (reason) { setError(failureMessage(reason))
    } finally { setLoading(false) }
  }

  const transcript = useMemo(() => job?.result?.transcriptions?.map(item => item.transcript).join('\n\n') ?? job?.result?.transcript ?? '', [job])
  const proposalCustomer = customers.find(item => item.id === activity?.customerId)
  const draftSignature = proposal ? JSON.stringify(proposal.draft) : null
  const hasUnsavedDraftChanges = Boolean(proposal?.state === 'DRAFT' && draftSignature !== savedDraftSignature)
  const selectedCommitments = proposal?.draft.commitments.filter(item => item.selected) ?? []
  const customerName = proposalCustomer?.legalName ?? activity?.newCustomer?.legalName
  const customerReady = Boolean(activity?.customerId || activity?.newCustomer?.legalName.trim())
  const duplicateReviewReady = !duplicateCandidatesLoading && (duplicateCandidates.length === 0 ||
    activity?.customerDecisionState === 'USER_CONFIRMED_DISTINCT' &&
    duplicateCandidates.map(item => item.customerId).sort().join('|') === [...(activity.acknowledgedDuplicateIds ?? [])].sort().join('|'))
  const canConfirm = Boolean(customerReady && duplicateReviewReady && activity?.activityDateLocal && activity.activityTimeLocal && activity.type && activity.status &&
    selectedCommitments.every(item => item.assignedUserId) && !hasUnsavedDraftChanges)
  const pendingItems = [
    !customerReady ? t('ai.pending.customer') : null,
    !activity?.type ? t('ai.pending.activityType') : null,
    !activity?.status ? t('ai.pending.activityStatus') : null,
    !activity?.activityDateLocal ? t('ai.pending.activityDate') : null,
    !activity?.activityTimeLocal ? t('ai.pending.activityTime') : null,
    ...selectedCommitments.filter(item => !item.assignedUserId).map(item => t('ai.pending.commitmentOwner', { description: item.description })),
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
        activityDraft = { ...activityDraft, activityDateLocal: null, activityDateState: 'USER_DISMISSED', activityDateSource: 'UNRESOLVED', activityDateSourceClipId: null }
      if (suggestion?.target === 'COMMITMENT' && suggestion.targetItemId && suggestion.proposedDateLocal &&
        (target !== 'COMMITMENT' || targetItemId !== suggestion.targetItemId))
        commitmentDrafts = commitmentDrafts.map(item => item.itemId === suggestion.targetItemId && item.dueDate === suggestion.proposedDateLocal
          ? { ...item, dueDate: null } : item)
      if (!suggestion?.proposedDateLocal || suggestion.interpretation === 'UNRESOLVED')
        return { ...draft, activity: activityDraft, commitments: commitmentDrafts, temporalSuggestions }
      if (target === 'ACTIVITY' && suggestion.interpretation === 'EXACT')
        return { ...draft, temporalSuggestions, activity: { ...activityDraft, activityDateLocal: suggestion.proposedDateLocal,
          activityDateState: 'AUTO_SUGGESTED', activityDateSource: suggestion.resolutionBasis?.startsWith('FILE_METADATA_') ? 'FILE_METADATA_RELATIVE'
            : suggestion.resolutionBasis?.startsWith('SYSTEM_TIMESTAMP_') ? 'SYSTEM_TIMESTAMP_RELATIVE'
              : suggestion.resolutionBasis?.startsWith('CAPTURE_TIMESTAMP') ? 'RELATIVE_RESOLVED' : 'EXPLICIT',
          activityDateSourceClipId: suggestion.clipId }, commitments: commitmentDrafts }
      if (target === 'COMMITMENT' && targetItemId)
        return { ...draft, temporalSuggestions, activity: activityDraft, commitments: commitmentDrafts.map(item => item.itemId === targetItemId ? { ...item, dueDate: suggestion.proposedDateLocal } : item) }
      return { ...draft, temporalSuggestions, activity: activityDraft, commitments: commitmentDrafts }
    })
  }

  const formatLocalDate = (value: string | null | undefined) => value && /^\d{4}-\d{2}-\d{2}$/u.test(value)
    ? formatDate(new Date(`${value}T12:00:00Z`), { dateStyle: 'medium', timeZone: 'UTC' })
    : value ?? t('ai.notSet')
  const formatLocalTime = (value: string | null | undefined) => {
    if (!value) return t('ai.notSet')
    const match = /^(\d{2}:\d{2})(?::(\d{2})(?:\.\d+)?)?$/u.exec(value)
    return match ? formatDate(new Date(`1970-01-01T${match[1]}:${match[2] ?? '00'}Z`), { timeStyle: 'medium', timeZone: 'UTC' }) : value
  }

  const temporalDescription = (item: ProposalTemporal) => {
    const resolvedFromActivityDate = item.resolutionBasis?.startsWith('ACTIVITY_DATE_') === true
    const anchorNote = resolvedFromActivityDate ? t('ai.dateCalculatedFromActivity') : ''
    if (item.interpretation === 'TIME_OF_DAY') return item.proposedLocalTime ? t('ai.proposedActivityTime', { time: formatLocalTime(item.proposedLocalTime) }) : t('ai.timeNeedsReview', { reference: item.originalText })
    if (item.interpretation === 'BEFORE' && item.boundaryDateLocal)
      return t('ai.beforeDate', { date: formatLocalDate(item.boundaryDateLocal), proposal: item.proposedDateLocal ? formatLocalDate(item.proposedDateLocal) : t('ai.proposedDateUnresolved'), anchor: anchorNote })
    if (item.interpretation === 'ON_OR_BEFORE' && item.boundaryDateLocal)
      return t('ai.onOrBeforeDate', { date: formatLocalDate(item.boundaryDateLocal), proposal: item.proposedDateLocal ? formatLocalDate(item.proposedDateLocal) : t('ai.proposedDateBeforeSaving'), anchor: anchorNote })
    if (item.interpretation === 'AFTER' && item.boundaryDateLocal)
      return t('ai.afterDate', { date: formatLocalDate(item.boundaryDateLocal), proposal: item.proposedDateLocal ? formatLocalDate(item.proposedDateLocal) : t('ai.proposedDateUnresolved'), anchor: anchorNote })
    if (item.interpretation === 'ON_OR_AFTER' && item.boundaryDateLocal)
      return t('ai.onOrAfterDate', { date: formatLocalDate(item.boundaryDateLocal), proposal: item.proposedDateLocal ? formatLocalDate(item.proposedDateLocal) : t('ai.proposedDateBeforeSaving'), anchor: anchorNote })
    if (item.interpretation === 'APPROXIMATE_PERIOD') return item.proposedDateLocal ? t('ai.approximatePlanningDate', { date: formatLocalDate(item.proposedDateLocal) }) : t('ai.approximatePeriodNeedsCalendar', { reference: item.originalText })
    if (item.interpretation === 'DATE_RANGE' || item.temporalKind === 'DATE_RANGE') return t('ai.dateRange', { reference: item.originalText })
    if (item.temporalKind === 'WEEKDAY' && !item.proposedDateLocal) return t('ai.weekdayUnresolved', { reference: item.originalText })
    if (item.temporalKind === 'RELATIVE_DURATION' && !item.proposedDateLocal) return t('ai.deadlineUnresolved', { reference: item.originalText })
    if (item.temporalKind === 'RELATIVE_DAY' && !item.proposedDateLocal) return t('ai.relativeDateUnresolved', { reference: item.originalText })
    return item.proposedDateLocal ? t('ai.proposedDate', { date: formatLocalDate(item.proposedDateLocal), anchor: anchorNote }) : t('ai.dateNeedsReview', { reference: item.originalText })
  }

  const dayDurationConflict = (item: ProposalTemporal) => t('ai.dayDurationConflict', {
    referenceDate: item.referenceDateLocal ? formatLocalDate(item.referenceDateLocal) : t('ai.referenceActivityDate'),
    alternativeDate: item.alternativeDateLocal ? formatLocalDate(item.alternativeDateLocal) : t('ai.anotherDate'),
    suggestion: item.proposedDateLocal ? formatLocalDate(item.proposedDateLocal) : t('ai.unresolved'),
  })
  const partialDayUnresolved = (item: ProposalTemporal) =>
    t('ai.dayContextUnresolved', { alternativeDate: item.alternativeDateLocal ? formatLocalDate(item.alternativeDateLocal) : t('ai.unresolved') })
  const temporalWarningDescription = (item: ProposalTemporal) => {
    if (item.warningCode === 'day_duration_conflict') return dayDurationConflict(item)
    if (item.warningCode === 'day_context_unresolved') return partialDayUnresolved(item)
    if (item.warningCode === 'temporal_cue_conflict') return t('ai.temporalCuesConflict')
    if (item.warningCode === 'temporal_link_unresolved' && item.target === null)
      return t('ai.temporalLinkUnresolved')
    return null
  }
  const temporalExplanationMessages = (item: ProposalTemporal) => {
    if (item.explanationMessages?.length) {
      const messages = item.explanationMessages.map(({ code, days }) => {
        if (code === 'day_duration_conflict') return dayDurationConflict(item)
        if (code === 'partial_day_unresolved') return partialDayUnresolved(item)
        if (code === 'operational_follow_up_window' && (days === 7 || days === 14))
          return t('ai.temporalExplanation.operational_follow_up_window', { days: formatNumber(days) })
        if (Object.hasOwn(temporalExplanationKeys, code)) return t(temporalExplanationKeys[code as keyof typeof temporalExplanationKeys])
        return t('ai.temporalExplanation.fallback')
      })
      return [...new Set(messages)]
    }
    if (item.resolutionBasis === 'CONTEXTUAL_DATE' && item.contextualMonthYear)
      return [t('ai.temporalExplanation.contextual_calendar_components')]
    return item.explanation && !temporalWarningDescription(item) ? [t('ai.temporalExplanation.fallback')] : []
  }
  const isExternalReference = (item: ProposalTemporal) => {
    const source = proposal?.sourceItems.find(value => value.itemId === item.sourceItemId)
    const ownerIndex = source?.interpretation?.temporal?.relatedItemIndex
    const owner = ownerIndex == null ? source : proposal?.sourceItems[ownerIndex]
    return owner?.interpretation?.actorRole === 'CUSTOMER' || owner?.interpretation?.actorRole === 'THIRD_PARTY'
  }
  const needsTemporalResolution = (item: ProposalTemporal) => !isExternalReference(item) &&
    (item.target === null || (!item.proposedDateLocal && !item.proposedLocalTime))
  const isLinkedToDraftCommitment = (item: ProposalTemporal) => item.target === 'COMMITMENT' &&
    proposal?.draft.commitments.some(commitment => commitment.itemId === item.targetItemId) === true
  const dateConfidence = (confidence: ProposalTemporal['confidence']) => t(confidence === 'HIGH' ? 'ai.confidence.high' : confidence === 'MEDIUM' ? 'ai.confidence.medium' : confidence === 'LOW' ? 'ai.confidence.low' : 'ai.confidence.unrated')
  const formatTemporalValue = (value: string | null | undefined) => value && /^\d{4}-\d{2}-\d{2}$/u.test(value) ? formatLocalDate(value) : formatLocalTime(value)
  const temporalReferenceSource = (source: string) => {
    if (source.startsWith('FILE_METADATA')) return t('ai.referenceSource.fileMetadata')
    if (source.includes('CAPTURE') || source === 'RECORDING_DATE_DEFAULT') return t('ai.referenceSource.recording')
    if (source.startsWith('SYSTEM_')) return t('ai.referenceSource.system')
    if (source === 'ACTIVITY_DATE') return t('ai.referenceActivityDate')
    return dateSourceLabel(source)
  }
  const dateReview = (item: ProposalTemporal, visibleValue: string | null | undefined) => <div className="ai-proposal-temporal-hint">
    <span className={`ai-date-confidence ai-date-confidence-${item.confidence?.toLowerCase() ?? 'unrated'}`} aria-label={t('ai.dateConfidenceAria', { confidence: dateConfidence(item.confidence) })}>
      {t('ai.confidence', { confidence: dateConfidence(item.confidence) })}
    </span>{' '}<strong>{t(item.dateKind === 'APPROXIMATE' ? 'ai.dateKind.approximate' : item.dateKind === 'EXACT' ? 'ai.dateKind.exact' : 'ai.dateKind.calculated')}</strong>
    {item.status === 'USER_CONFIRMED' ? <p>{t('ai.humanConfirmedValue', { value: formatTemporalValue(item.confirmedDateLocal ?? item.confirmedLocalTime ?? visibleValue) })}</p>
      : visibleValue !== (item.proposedDateLocal ?? item.proposedLocalTime) && <p>{t('ai.manuallyEditedValue', { value: visibleValue ? formatTemporalValue(visibleValue) : t('ai.cleared'), suggestion: item.proposedDateLocal || item.proposedLocalTime ? formatTemporalValue(item.proposedDateLocal ?? item.proposedLocalTime) : t('ai.proposedDateUnresolved') })}</p>}
    <p>{t('ai.extractedReference', { reference: item.originalText })}</p><p>{temporalDescription(item)}</p>
    {temporalExplanationMessages(item).filter(message => message !== temporalWarningDescription(item)).map(message => <p key={message}>{message}</p>)}
    {item.referenceSource && <p>{t('ai.referenceSource', { source: temporalReferenceSource(item.referenceSource) })}</p>}
    {temporalWarningDescription(item) && <p role="status" className="ai-proposal-pending">{temporalWarningDescription(item)}</p>}
    <details><summary><Phrase source={"Source evidence"} /></summary><blockquote>{item.evidence}</blockquote></details>
  </div>
  const dateSourceLabel = (source: string | null) => t(source === 'EXPLICIT' ? 'ai.createdAtSource.explicit'
    : source === 'RELATIVE_RESOLVED' ? 'ai.createdAtSource.relative'
      : source === 'FILE_METADATA_RELATIVE' ? 'ai.createdAtSource.fileRelative'
        : source === 'RECORDING_DATE_DEFAULT' ? 'ai.createdAtSource.recordingDefault'
          : source === 'FILE_METADATA_HINT' ? 'ai.createdAtSource.fileHint'
            : source === 'SYSTEM_TIMESTAMP_RELATIVE' ? 'ai.createdAtSource.systemRelative'
              : source === 'SYSTEM_DATE_DEFAULT' ? 'ai.createdAtSource.systemDefault'
                : source === 'MANUAL' ? 'ai.createdAtSource.manual' : 'ai.createdAtSource.unresolved')
  const activityDateSourceDescription = dateSourceLabel(activity?.activityDateSource ?? null)
  const jobStatusLabel = (status: string) => t(status === 'PENDING' ? 'ai.jobStatus.pending' : status === 'PROCESSING' ? 'ai.jobStatus.processing' : status === 'COMPLETED' ? 'ai.jobStatus.completed' : 'ai.jobStatus.failed')
  const proposalStateLabel = (state: string) => t(state === 'DRAFT' ? 'ai.proposalState.draft' : state === 'DISCARDED' ? 'ai.proposalState.discarded' : 'ai.proposalState.confirmed')
  const activityTypeLabel = (type: string | null) => t(type === 'VISIT' ? 'ai.activityType.visit' : type === 'CALL' ? 'ai.activityType.call' : type === 'EMAIL' ? 'ai.activityType.email' : type === 'MEETING' ? 'ai.activityType.meeting' : 'ai.activityType.message')
  const activityStatusLabel = (status: string | null) => t(status === 'COMPLETED' ? 'ai.activityStatus.completed' : status === 'CANCELLED' ? 'ai.activityStatus.cancelled' : 'ai.activityStatus.planned')
  const commitmentCategoryLabel = (category: string) => t(category === 'FOLLOW_UP' ? 'ai.commitmentCategory.followUp' : category === 'DELIVERABLE' ? 'ai.commitmentCategory.deliverable' : category === 'OTHER' ? 'ai.commitmentCategory.other' : 'ai.commitmentCategory.task')
  const matchKindLabel = (kind: string) => t(kind === 'EXACT' ? 'ai.matchKind.exact' : 'ai.matchKind.possible')
  const sourceTypeLabel = (kind: string) => t(kind === 'ACTIVITY' ? 'ai.sourceType.activity' : kind === 'COMMITMENT' || kind === 'ACTION_ITEM' ? 'ai.sourceType.commitment' : kind === 'CUSTOMER' || kind === 'CUSTOMER_MENTION' ? 'ai.sourceType.customer' : kind === 'CONTACT' || kind === 'CONTACT_MENTION' ? 'ai.sourceType.contact' : kind === 'COMMERCIAL_SIGNAL' ? 'ai.sourceType.commercialSignal' : kind === 'PRODUCT' || kind === 'PRODUCT_MENTION' ? 'ai.sourceType.product' : kind === 'FOLLOW_UP' ? 'ai.sourceType.followUp' : kind === 'TEMPORAL' || kind === 'TEMPORAL_REFERENCE' ? 'ai.sourceType.temporal' : 'ai.sourceType.context')
  const interpretationDescription = (value: CommercialInterpretation | null) => {
    if (!value) return null
    const parts = [
      value.activityType ? t('ai.interpretation.activity', { value: activityTypeLabel(value.activityType) }) : null,
      value.activityStatus ? t('ai.interpretation.status', { value: activityStatusLabel(value.activityStatus) }) : null,
    ].filter((part): part is string => Boolean(part))
    return parts.length > 0 ? t('ai.suggestedInterpretation', { value: parts.join(' · ') }) : null
  }
  return <div className="private-note-ai-workflow">
    <button type="button" className="secondary-button" aria-expanded={open} onClick={() => setOpen(value => !value)}>{open ? phrase('Hide AI review') : phrase('Process and review')}</button>
    {open && <section className="ai-proposal-panel" aria-label={phrase("Private AI job and proposal review")} style={{ minWidth: 0, maxWidth: '100%', boxSizing: 'border-box' }}>
      <h3><Phrase source={"Process, review and confirm"} /></h3>
      <p><Phrase source={"AI results stay private until you explicitly confirm the CRM records."} /></p>
      {error && <p role="alert" className="feedback error-feedback">{error}</p>}
      {loading && <p role="status"><Phrase source={"Working…"} /></p>}
      {!job && <button type="button" onClick={() => void startJob()} disabled={loading || !initialLoadComplete || clips.length === 0}><Phrase source={"Process saved audio"} /></button>}
      {jobs.length > 1 && <label><Phrase source={"AI Job"} /><select value={job?.id ?? ''} onChange={event => void selectJob(event.target.value)}>{jobs.map(item => <option key={item.id} value={item.id}>{jobStatusLabel(item.status)} · {item.id.slice(0, 8)}</option>)}</select></label>}
      {job && <div className="ai-job-status"><p><Phrase source={"Job status:"} /> <strong>{jobStatusLabel(job.status)}</strong></p>{job.result?.warnings?.includes('unverified_extraction_items_omitted') && <p role="status" className="ai-proposal-pending">{t('ai.unverifiedExtraction')}</p>}{['FAILED', 'COMPLETED'].includes(job.status) && <div className="ai-job-reprocess"><button type="button" className="secondary-button" onClick={() => void reprocessJob()} disabled={loading || hasUnsavedDraftChanges || hasActiveJob}><Phrase source={"Reprocess with AI"} /></button><p className="ai-proposal-subtle">{t('ai.reprocessHelp')}</p>{hasUnsavedDraftChanges && <p role="status"><Phrase source={"Save the current proposal edits before reprocessing."} /></p>}{hasActiveJob && <p role="status"><Phrase source={"Wait for the active AI Job on this note to finish before reprocessing."} /></p>}</div>}{job.status === 'FAILED' && <p><Phrase source={"The job failed. Its result remains in history; reprocessing starts a new job rather than changing this one."} /></p>}{job.status === 'COMPLETED' && <>
        <details className="ai-review-disclosure"><summary><Phrase source={"Read full transcript"} /></summary><div className="private-ai-transcript" role="region" aria-label={t('ai.fullTranscript')} tabIndex={0} style={{ maxWidth: '100%', whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{formatTranscriptForDisplay(transcript)}</div></details>
        {!proposal && <button type="button" onClick={() => void createProposal()} disabled={loading}><Phrase source={"Review results"} /></button>}
      </>}</div>}
      {proposal && activity && <div className="ai-proposal-review">
        <p><Phrase source={"Proposal:"} /> <strong>{proposalStateLabel(proposal.state)}</strong></p>
        {proposal.state === 'DISCARDED' && <button type="button" onClick={() => void changeState('restore')} disabled={loading}><Phrase source={"Restore proposal"} /></button>}
        {hasUnsavedDraftChanges && <p role="status"><Phrase source={"Save your draft changes before confirming."} /></p>}
        {proposal.state === 'DRAFT' && <>
          <section className="ai-proposal-card" aria-labelledby="ai-activity-heading">
            <div className="ai-proposal-card-heading"><div><h4 id="ai-activity-heading"><Phrase source={"Activity"} /></h4><p><Phrase source={"Review the suggested visit and edit anything that needs correction."} /></p></div><span className="ai-proposal-badge"><Phrase source={"Editable proposal"} /></span></div>
            <div className="ai-proposal-field-grid">
              <SearchableSelect label={t('ai.existingCustomer')} ariaLabel={phrase('AI proposal Customer')} value={activity.customerId ?? ''} selectedOption={proposalCustomer ? { value: proposalCustomer.id, label: proposalCustomer.legalName } : undefined} options={customers.map(item => ({ value: item.id, label: item.legalName }))} loading={false} placeholder={t('ai.searchExistingCustomers')} emptyLabel={t('ai.noMatchingCustomers')} onQueryChange={setCustomerQuery} onLoadMore={() => undefined} hasMore={false} onChange={value => selectCustomer(value || null)} />
              {!activity.customerId && customerMatches.map(match => <section className="ai-proposal-pending" key={match.sourceItemId} aria-label={t('ai.customerMatchesFor', { mention: match.mention })}>
                <p><Phrase source={"Extracted Customer mention:"} /> <strong>{match.mention}</strong> · {t('ai.matchStatus.potential')}.</p>
                {match.candidates.map(candidate => <button type="button" className="secondary-button" key={candidate.customerId} onClick={() => selectCustomer(candidate.customerId)}>{candidate.displayName} ({matchKindLabel(candidate.matchKind)} {t('ai.matchLabel')})</button>)}
              </section>)}
              {!activity.customerId && !activity.newCustomer && <button type="button" className="secondary-button" onClick={prepareNewCustomer}><Phrase source={"Prepare a new Customer draft"} /></button>}
              {!activity.customerId && activity.newCustomer && <section className="ai-proposal-pending" aria-labelledby="ai-new-customer-heading">
                <h4 id="ai-new-customer-heading"><Phrase source={"New Customer draft"} /></h4>
                <p><Phrase source={"This stays private. Dictatia creates the Customer only when you confirm the Activity."} /></p>
                <div className="ai-proposal-field-grid">
                  <label><Phrase source={"Legal name"} /><input value={activity.newCustomer.legalName} maxLength={100} onChange={event => updateNewCustomer('legalName', event.target.value)} /></label>
                  <label><Phrase source={"Trade name (optional)"} /><input value={activity.newCustomer.tradeName ?? ''} maxLength={100} onChange={event => updateNewCustomer('tradeName', event.target.value || null)} /></label>
                  <label><Phrase source={"Tax identifier (optional)"} /><input value={activity.newCustomer.taxIdentifier ?? ''} maxLength={20} onChange={event => updateNewCustomer('taxIdentifier', event.target.value || null)} /></label>
                  <label><Phrase source={"Tax country code"} /><input value={activity.newCustomer.taxCountryCode} maxLength={2} onChange={event => updateNewCustomer('taxCountryCode', event.target.value.toUpperCase())} /></label>
                  <label><Phrase source={"Email (optional)"} /><input type="email" value={activity.newCustomer.email ?? ''} maxLength={254} onChange={event => updateNewCustomer('email', event.target.value || null)} /></label>
                  <label><Phrase source={"Phone (optional)"} /><input value={activity.newCustomer.phone ?? ''} maxLength={32} onChange={event => updateNewCustomer('phone', event.target.value || null)} /></label>
                  <label><Phrase source={"Website (optional)"} /><input type="url" value={activity.newCustomer.website ?? ''} maxLength={255} onChange={event => updateNewCustomer('website', event.target.value || null)} /></label>
                  <label><Phrase source={"Notes (optional)"} /><textarea value={activity.newCustomer.notes ?? ''} maxLength={4000} onChange={event => updateNewCustomer('notes', event.target.value || null)} /></label>
                </div>
                {duplicateCandidatesLoading && <p role="status"><Phrase source={"Checking possible existing Customers…"} /></p>}
                {!duplicateCandidatesLoading && duplicateCandidates.length > 0 && <div>
                  <p><Phrase source={"Possible existing Customers were found. Select one above, or explicitly confirm that this is a different Customer."} /></p>
                  <ul>{duplicateCandidates.map(candidate => <li key={candidate.customerId}><button type="button" className="secondary-button" onClick={() => selectCustomer(candidate.customerId)}>{candidate.displayName} ({matchKindLabel(candidate.matchKind)} {t('ai.matchLabel')})</button></li>)}</ul>
                  {activity.customerDecisionState === 'USER_CONFIRMED_DISTINCT' && <p role="status"><Phrase source={"You acknowledged these matches as distinct. The server will recheck them when confirming."} /></p>}
                  <button type="button" className="secondary-button" onClick={acknowledgeDistinctCustomer} disabled={loading}><Phrase source={"Acknowledge matches and create a distinct Customer"} /></button>
                </div>}
                {!duplicateCandidatesLoading && duplicateCandidates.length === 0 && newCustomerMatchStatus === 'NO_MATCH' && <p className="ai-proposal-subtle"><Phrase source={"No possible duplicate is currently suggested. The server checks again during confirmation."} /></p>}
                {!duplicateCandidatesLoading && newCustomerMatchStatus === 'NEEDS_INPUT' && <p className="ai-proposal-subtle"><Phrase source={"Save this draft to check the entered name for possible duplicates."} /></p>}
                {!duplicateCandidatesLoading && newCustomerMatchStatus === 'NO_DRAFT' && <p className="ai-proposal-subtle"><Phrase source={"Save this draft to check for possible duplicates."} /></p>}
              </section>}
              <label className="ai-proposal-title-field ai-proposal-wide-field"><Phrase source={"Activity title"} /><textarea rows={4} value={activity.title} maxLength={200} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, title: event.target.value } }))} /></label>
              <label><Phrase source={"Type"} /><select value={activity.type ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, type: event.target.value || null } }))}><option value=""><Phrase source={"Choose type"} /></option>{['VISIT', 'CALL', 'EMAIL', 'MEETING', 'MESSAGE'].map(value => <option key={value} value={value}>{activityTypeLabel(value)}</option>)}</select></label>
              <label><Phrase source={"Status"} /><select value={activity.status ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, status: event.target.value || null } }))}><option value=""><Phrase source={"Choose status"} /></option>{['PLANNED', 'COMPLETED', 'CANCELLED'].map(value => <option key={value} value={value}>{activityStatusLabel(value)}</option>)}</select></label>
              <div className="ai-proposal-date-field">
              <label><Phrase source={"Activity date"} /><input type="date" value={activity.activityDateLocal ?? ''} onChange={event => updateActivityDate(event.target.value)} /></label>
              {proposal.draft.temporalSuggestions.filter(item => item.target === 'ACTIVITY' && item.temporalKind !== 'TIME_OF_DAY').map(item => <div key={item.sourceItemId}>{dateReview(item, activity.activityDateLocal)}</div>)}
              </div>
              <label><Phrase source={"Start time"} /><input type="time" value={activity.activityTimeLocal ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, activityTimeLocal: event.target.value || null } }))} /></label>
              <label><Phrase source={"End time (optional)"} /><input type="time" value={activity.activityEndTimeLocal ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, activityEndTimeLocal: event.target.value || null } }))} /></label>
            </div>
            {!proposal.draft.temporalSuggestions.some(item => item.target === 'ACTIVITY' && item.proposedDateLocal) && activity.activityDateLocal && <p className="ai-proposal-temporal-hint"><span className="ai-date-confidence ai-date-confidence-medium"><Phrase source={"MEDIUM confidence"} /></span> {t('ai.activityDateFallback', { source: dateSourceLabel(activity.activityDateSource) })}</p>}
            <p className="ai-proposal-subtle">{t('ai.activityDateSource', { source: dateSourceLabel(activity.activityDateSource), clip: activity.activityDateSourceClipId ? t('ai.activityDateClip') : '' })}</p>
            <label className="ai-proposal-wide-field"><Phrase source={"Summary"} /><textarea value={activity.summary ?? ''} maxLength={2000} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, summary: event.target.value || null } }))} /></label>
            {proposal.draft.commitments.length > 0 && <section className="ai-proposal-commitments" aria-labelledby="ai-commitments-heading">
              <div className="ai-proposal-card-heading"><div><h4 id="ai-commitments-heading"><Phrase source={"Commitments"} /></h4><p><Phrase source={"Include only internal actions you want to track in Dictatia."} /></p></div><span>{t('ai.selectedCount', { count: selectedCommitments.length })}</span></div>
              <div className="ai-proposal-commitment-list">{proposal.draft.commitments.map((item, index) => {
                const temporal = proposal.draft.temporalSuggestions.filter(value => value.target === 'COMMITMENT' && value.targetItemId === item.itemId)
                return <article className="ai-proposal-commitment-card" key={item.itemId}>
                  <div className="ai-proposal-commitment-heading"><label className="checkbox-label"><input type="checkbox" checked={item.selected} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, selected: event.target.checked } : value) }))} /> <Phrase source={"Include in CRM"} /></label><span className="ai-proposal-category">{commitmentCategoryLabel(item.category)}</span></div>
                  <label><Phrase source={"Description"} /><input value={item.description} maxLength={2000} aria-label={t('ai.commitmentDescription', { number: formatNumber(index + 1) })} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, description: event.target.value } : value) }))} /></label>
                  {temporal.map(value => <div className={`ai-proposal-linked-date${needsTemporalResolution(value) ? ' is-unresolved' : ''}`} key={value.sourceItemId}>
                    {needsTemporalResolution(value) && <strong><Phrase source={"Date to resolve for this commitment"} /></strong>}
                    {dateReview(value, item.dueDate)}
                  </div>)}
                  <div className="ai-proposal-commitment-fields">
                    <label><Phrase source={"Due date"} /><input type="date" aria-label={t('ai.dueDateForCommitment', { description: item.description })} value={item.dueDate ?? ''} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, dueDate: event.target.value || null } : value) }))} /></label>
                    <label><Phrase source={"Owner"} /><select aria-label={t('ai.ownerForCommitment', { description: item.description })} value={item.assignedUserId ?? ''} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, assignedUserId: event.target.value || null } : value) }))}><option value=""><Phrase source={"Choose an active member"} /></option>{activeUsers.map(user => <option key={user.id} value={user.id}>{user.displayName}</option>)}</select></label>
                    <label><Phrase source={"Category"} /><select aria-label={t('ai.commitmentCategoryFor', { description: item.description })} value={item.category} onChange={event => updateDraft(draft => ({ ...draft, commitments: draft.commitments.map(value => value.itemId === item.itemId ? { ...value, category: event.target.value } : value) }))}>{['TASK', 'FOLLOW_UP', 'DELIVERABLE', 'OTHER'].map(value => <option key={value} value={value}>{commitmentCategoryLabel(value)}</option>)}</select></label>
                  </div>
                  {!item.assignedUserId && <p className="ai-proposal-subtle"><Phrase source={"No owner selected. Client actions must not be assigned to a Dictatia member automatically."} /></p>}
                </article>
              })}</div>
            </section>}
            {activity.customerId && contacts.length > 0 && <details className="ai-review-disclosure"><summary><Phrase source={"Associate existing contacts (optional)"} /></summary>
              {proposal.sourceItems.filter(item => item.kind === 'CONTACT_MENTION').map(item => {
                const resolution = activity.contactResolutions?.find(value => value.sourceItemId === item.itemId)
                return <label key={item.itemId}>{t('ai.contactMention', { contact: item.text })}<select aria-label={t('ai.contactFor', { mention: item.text })} value={resolution?.contactId ?? ''} onChange={event => updateContactResolution(item, event.target.value)}><option value=""><Phrase source={"No contact selected"} /></option>{contacts.map(contact => <option key={contact.id} value={contact.id}>{contact.name}</option>)}</select></label>
              })}
              <fieldset className="ai-proposal-contact-list"><legend>{t('ai.otherContactsAt', { customer: proposalCustomer?.legalName ?? t('ai.thisCustomer') })}</legend>{contacts.map(contact => <label className="checkbox-label" key={contact.id}><input type="checkbox" checked={activity.contactIds.includes(contact.id)} onChange={event => updateDraft(draft => {
                const resolutions = draft.activity.contactResolutions ?? []
                return { ...draft, activity: { ...draft.activity,
                  contactIds: event.target.checked ? [...new Set([...draft.activity.contactIds, contact.id])] : draft.activity.contactIds.filter(id => id !== contact.id),
                  contactResolutions: event.target.checked ? resolutions : resolutions.map(item => item.contactId === contact.id ? { ...item, contactId: null, state: 'USER_DISMISSED' as const } : item),
                } }
              })} /> {contact.name}</label>)}</fieldset>
            </details>}
            <details className="ai-review-disclosure"><summary><Phrase source={"Additional Activity details"} /></summary><div className="ai-proposal-field-grid"><label><Phrase source={"Notes"} /><textarea value={activity.notes ?? ''} maxLength={20000} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, notes: event.target.value || null } }))} /></label><label><Phrase source={"Location"} /><input value={activity.location ?? ''} maxLength={500} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, location: event.target.value || null } }))} /></label><label><Phrase source={"Activity owner"} /><select value={activity.responsibleUserId ?? ''} onChange={event => updateDraft(draft => ({ ...draft, activity: { ...draft.activity, responsibleUserId: event.target.value || null } }))}><option value=""><Phrase source={"Unassigned"} /></option>{activeUsers.map(user => <option key={user.id} value={user.id}>{user.displayName}</option>)}</select></label></div></details>
          </section>
          {pendingItems.length > 0 && <section className="ai-proposal-pending" aria-labelledby="ai-pending-heading"><h4 id="ai-pending-heading"><Phrase source={"Still needed"} /></h4><ul>{pendingItems.map(value => <li key={value}>{value}</li>)}</ul></section>}
          {proposal.draft.temporalSuggestions.some(item => needsTemporalResolution(item) && !isLinkedToDraftCommitment(item)) && <section className="ai-proposal-pending" aria-labelledby="ai-temporal-heading">
            <h4 id="ai-temporal-heading"><Phrase source={"Dates to resolve"} /></h4>
            <p className="ai-proposal-subtle"><Phrase source={"References linked to a Commitment appear on that Commitment. The dates below could not be linked to one specific Commitment."} /></p>
            {proposal.draft.temporalSuggestions.filter(item => needsTemporalResolution(item) && !isLinkedToDraftCommitment(item)).map(item => <div className="ai-proposal-temporal-review" key={item.sourceItemId}>
              <p>{t('ai.extractedReference', { reference: item.originalText })}</p><p>{temporalDescription(item)}</p>{temporalWarningDescription(item) && <p role="status">{temporalWarningDescription(item)}</p>}
              {item.target === null && <label><Phrase source={"Apply this reference to"} /><select aria-label={t('ai.applyTemporalReference', { reference: item.originalText })} value="" onChange={event => updateTemporalTarget(item.sourceItemId, event.target.value)}><option value=""><Phrase source={"Choose a target"} /></option><option value="ACTIVITY"><Phrase source={"Activity date"} /></option>{proposal.draft.commitments.map(value => <option key={value.itemId} value={`COMMITMENT:${value.itemId}`}>{t('ai.temporalTargetCommitment', { description: value.description.slice(0, 60) })}</option>)}</select></label>}
            </div>)}
          </section>}
          {proposal.draft.temporalSuggestions.some(isExternalReference) && <details className="ai-review-disclosure"><summary><Phrase source={"Customer and third-party timing (context only)"} /></summary>{proposal.draft.temporalSuggestions.filter(isExternalReference).map(item => <div key={item.sourceItemId}><p>{t('ai.externalTiming', { reference: item.originalText })}</p><blockquote>{item.evidence}</blockquote></div>)}</details>}
          <details className="ai-review-disclosure"><summary>{t('ai.evidenceCount', { count: proposal.sourceItems.length })}</summary><div className="ai-proposal-evidence-list">{proposal.sourceItems.map(item => <article className="ai-proposal-source-item" key={item.itemId}><strong>{sourceTypeLabel(item.kind)}</strong><p>{item.text} <small>({dateConfidence(item.certainty === 'HIGH' || item.certainty === 'MEDIUM' || item.certainty === 'LOW' ? item.certainty : null)})</small></p><blockquote>{item.evidence}</blockquote>{interpretationDescription(item.interpretation) && <p className="ai-proposal-temporal-hint">{interpretationDescription(item.interpretation)}</p>}</article>)}{proposal.draft.temporalSuggestions.map(item => <article className="ai-proposal-source-item" key={item.sourceItemId}><strong><Phrase source={"Temporal reference"} /></strong><p>{item.originalText} <small>({dateConfidence(item.confidence ?? null)})</small></p><blockquote>{item.evidence}</blockquote><p>{temporalDescription(item)}</p>{temporalExplanationMessages(item).map(message => <p key={message}>{message}</p>)}<label>{t('ai.targetFor', { reference: item.originalText })}<select aria-label={t('ai.targetFor', { reference: item.originalText })} value={item.target === 'COMMITMENT' ? `COMMITMENT:${item.targetItemId}` : item.target ?? ''} onChange={event => updateTemporalTarget(item.sourceItemId, event.target.value)}><option value=""><Phrase source={"Unresolved"} /></option><option value="ACTIVITY"><Phrase source={"Activity date"} /></option>{proposal.draft.commitments.map(value => <option key={value.itemId} value={`COMMITMENT:${value.itemId}`}>{t('ai.temporalTargetCommitment', { description: value.description.slice(0, 60) })}</option>)}</select></label></article>)}</div></details>
          <div className="record-actions ai-proposal-actions"><button type="button" onClick={() => void saveDraft()} disabled={loading}><Phrase source={"Save draft"} /></button><button type="button" className="secondary-button" onClick={() => setDiscardOpen(true)} disabled={loading}><Phrase source={"Discard proposal"} /></button><button type="button" onClick={() => setConfirmOpen(true)} disabled={loading || !canConfirm}>{t('ai.confirmActivityAndCommitments', { count: formatNumber(selectedCommitments.length), commitmentLabel: selectedCommitments.length === 1 ? t('ai.commitmentSingular') : t('ai.commitmentPlural') })}</button></div>
        </>}
      {proposal.receipt && <section className="ai-proposal-confirmed-values" aria-label={phrase('Human-confirmed CRM values')}><p role="status">{t('ai.confirmation.recordsCreated', { activityId: proposal.receipt.activityId, customerPart: proposal.receipt.customerId ? t('ai.confirmedCustomer') : '', count: proposal.receipt.commitmentIds.length })}</p><p>{t('ai.confirmation.activityDate', { date: formatLocalDate(proposal.draft.activity.activityDateLocal), source: activityDateSourceDescription, time: formatLocalTime(proposal.draft.activity.activityTimeLocal) })}</p>{proposal.draft.temporalSuggestions.filter(item => item.status === 'USER_CONFIRMED').length > 0 && <ul>{proposal.draft.temporalSuggestions.filter(item => item.status === 'USER_CONFIRMED').map(item => <li key={item.sourceItemId}>{t('ai.confirmedFrom', { reference: item.originalText, value: formatTemporalValue(item.confirmedDateLocal ?? item.confirmedLocalTime ?? t('ai.confirmation.reviewed')) })}</li>)}</ul>}</section>}
      </div>}
    </section>}
    {confirmOpen && <ConfirmationDialog title={t('ai.confirmTitle')} description={
      <div className="crm-confirmation-summary">
        <p><Phrase source={"Review the records below. Dictatia will create them only after you confirm."} /></p>
        <section aria-labelledby="crm-confirmation-activity-heading">
          <h3 id="crm-confirmation-activity-heading"><Phrase source={"Activity details"} /></h3>
          <dl>
            <div><dt><Phrase source={"Title"} /></dt><dd>{activity?.title || t('ai.confirmation.untitledActivity')}</dd></div>
            <div><dt><Phrase source={"Customer"} /></dt><dd>{customerName ?? t('ai.confirmation.noCustomer')}</dd></div>
            <div><dt><Phrase source={"Activity date"} /></dt><dd>{activity?.activityDateLocal ? formatLocalDate(activity.activityDateLocal) : t('ai.unresolved')} <span className="crm-confirmation-secondary">({activityDateSourceDescription})</span></dd></div>
            {activity?.activityTimeLocal && <div><dt><Phrase source={"Start time"} /></dt><dd>{formatLocalTime(activity.activityTimeLocal)}</dd></div>}
            {activity?.activityEndTimeLocal && <div><dt><Phrase source={"End time"} /></dt><dd>{formatLocalTime(activity.activityEndTimeLocal)}</dd></div>}
            {activity?.summary?.trim() && <div><dt><Phrase source={"Summary"} /></dt><dd className="crm-confirmation-record-text">{activity.summary}</dd></div>}
          </dl>
        </section>
        <section aria-labelledby="crm-confirmation-commitments-heading">
          <h3 id="crm-confirmation-commitments-heading">{t('ai.confirmation.commitments', { count: selectedCommitments.length })}</h3>
          {selectedCommitments.length > 0 ? <ol className="crm-confirmation-commitment-list">{selectedCommitments.map(item => <li key={item.itemId}>
            <strong>{item.description}</strong>
            <p className="crm-confirmation-secondary">{t('ai.confirmation.dueDate', { date: item.dueDate ? formatLocalDate(item.dueDate) : t('ai.confirmation.noDueDate') })}</p>
            {proposal?.draft.temporalSuggestions.filter(value => value.target === 'COMMITMENT' && value.targetItemId === item.itemId).map(value => <p className="crm-confirmation-temporal" key={value.sourceItemId}>
              {t('ai.confirmation.source', { reference: value.originalText, description: temporalDescription(value), confidence: value.confidence ? `${t('ai.confidence', { confidence: dateConfidence(value.confidence) })}.` : '' })} {temporalWarningDescription(value)}
            </p>)}
          </li>)}</ol> : <p><Phrase source={"No commitments selected."} /></p>}
        </section>
      </div>
    } confirmLabel={t('ai.confirmButton')} isSubmitting={loading} onCancel={() => { if (!loading) setConfirmOpen(false) }} onConfirm={() => void confirm()} />}
    {discardOpen && <ConfirmationDialog title={t('ai.discardTitle')} description={t('ai.discardDescription')} confirmLabel={t('ai.discardButton')} isSubmitting={loading} onCancel={() => { if (!loading) setDiscardOpen(false) }} onConfirm={() => void changeState('discard')} />}
  </div>
}

function createNewCustomerDraft(legalName: string): NewCustomerDraft {
  return { legalName, tradeName: null, taxIdentifier: null, taxCountryCode: 'ES', email: null, phone: null,
    website: null, notes: null, commercialGroupId: null }
}

function normalizeEntityName(value: string) {
  return value.normalize('NFC').trim().replace(/\s+/gu, ' ').toLocaleLowerCase()
}

function formatTranscriptForDisplay(transcript: string) {
  return transcript.replace(/([.!?])(["'”’)]*)(?:\s+)(?=[A-ZÁÉÍÓÚÜÑ¿¡])/gu, (match, punctuation: string, closing: string, offset: number, source: string) => {
    const previous = source.slice(Math.max(0, offset - 8), offset).toLocaleLowerCase()
    if (/\b(?:sr|sra|dr|dra|etc)\.$/u.test(previous.trim())) return match
    return `${punctuation}${closing}\n\n`
  })
}

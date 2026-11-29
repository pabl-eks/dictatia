import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PrivateNoteAiWorkflow } from './PrivateNoteAiWorkflow'
import { LanguageSelector, LocalizationProvider } from './localization'

type JobFixture = { id: string; privateNoteId: string; sourceClipIds: string[]; status: string; result: { schemaVersion: number; transcriptions: { clipId: string; transcript: string }[]; extraction: { summary: string; keyPoints: string[] }; warnings?: string[] } | null }

const noteId = '00000000-0000-0000-0000-000000000101'
const clipId = '00000000-0000-0000-0000-000000000102'
const jobId = '00000000-0000-0000-0000-000000000103'
const proposalId = '00000000-0000-0000-0000-000000000104'
const reprocessedJobId = '00000000-0000-0000-0000-000000000112'
const userId = '00000000-0000-0000-0000-000000000105'
const customerId = '00000000-0000-0000-0000-000000000106'
const otherCustomerId = '00000000-0000-0000-0000-000000000116'
const contactId = '00000000-0000-0000-0000-000000000114'
const sourceDateItemId = '00000000-0000-0000-0000-000000000110'
const offerCommitmentItemId = '00000000-0000-0000-0000-000000000111'
const customerMentionItemId = '00000000-0000-0000-0000-000000000113'

function proposal(readyToConfirm: boolean, includeCustomerMention = false, legacy = false, includeContactMention = false) {
  return {
    id: proposalId,
    aiJobId: jobId,
    privateNoteId: noteId,
    proposalSchemaVersion: legacy ? 1 : 2,
    resultSchemaVersion: 2,
    extractionSchemaVersion: 3,
    state: 'DRAFT',
    sourceItems: [
      ...(includeCustomerMention ? [{ itemId: customerMentionItemId, kind: 'CUSTOMER_MENTION', text: 'Fictional Workshop', evidence: 'I visited Fictional Workshop.', certainty: 'EXPLICIT', clipId, interpretation: null }] : []),
      ...(includeContactMention ? [{ itemId: '00000000-0000-0000-0000-000000000115', kind: 'CONTACT_MENTION', text: 'Laura Smith', evidence: 'Laura Smith joined the fictional visit.', certainty: 'EXPLICIT', clipId, interpretation: null }] : []),
      { itemId: '00000000-0000-0000-0000-000000000107', kind: 'ACTIVITY', text: 'Visit', evidence: 'I visited a fictional customer on 2026-11-05.', certainty: 'INFERRED', clipId, interpretation: { activityType: 'VISIT', activityStatus: 'COMPLETED', actorRole: 'NOT_APPLICABLE', actionIntent: 'NOT_APPLICABLE', commitmentCategory: null, commercialSignal: null, temporal: null } },
      { itemId: sourceDateItemId, kind: 'DATE', text: '2026-11-05', evidence: 'I visited a fictional customer on 2026-11-05.', certainty: 'EXPLICIT', clipId, interpretation: { activityType: null, activityStatus: null, actorRole: 'NOT_APPLICABLE', actionIntent: 'NOT_APPLICABLE', commitmentCategory: null, commercialSignal: null, temporal: { kind: 'ABSOLUTE_DATE', target: 'ACTIVITY', constraint: 'EXACT', localDate: '2026-11-05', endLocalDate: null, relativeOffsetDays: null, relativeAmount: null, relativeUnit: null, weekday: null, weekdayQualifier: null, localTime: null, timeRole: 'NOT_APPLICABLE', relatedItemIndex: 0, corroboratingDayOfMonth: null } } },
    ],
    draft: {
      timeZoneId: 'Europe/Madrid',
      activity: {
        customerId: readyToConfirm ? customerId : null,
        customerDecisionState: readyToConfirm ? 'USER_SELECTED' : legacy ? 'LEGACY_UNRESOLVED' : 'UNINITIALIZED',
        suggestedCustomerId: null,
        newCustomer: null,
        acknowledgedDuplicateIds: [],
        title: 'Fictional customer visit',
        type: 'VISIT',
        status: 'COMPLETED',
        activityDateLocal: readyToConfirm ? '2026-11-05' : null,
        activityDateState: readyToConfirm ? 'USER_EDITED' : legacy ? 'LEGACY_UNRESOLVED' : 'UNINITIALIZED',
        activityDateSource: readyToConfirm ? 'MANUAL' : 'UNRESOLVED',
        activityDateSourceClipId: null,
        activityTimeLocal: readyToConfirm ? '10:30:00' : null,
        activityEndTimeLocal: null,
        notes: null,
        summary: 'Fictional discussion.',
        location: null,
        responsibleUserId: null,
        contactIds: [],
        contactResolutions: [],
      },
      commitments: [
        { itemId: '00000000-0000-0000-0000-000000000109', sourceItemId: '00000000-0000-0000-0000-000000000109', selected: false, description: 'Laura reviews the fictional proposal internally', category: 'OTHER', assignedUserId: null, dueDate: null },
        { itemId: offerCommitmentItemId, sourceItemId: offerCommitmentItemId, selected: false, description: 'Send the fictional offer', category: 'DELIVERABLE', assignedUserId: null, dueDate: null },
      ],
      temporalSuggestions: [{ sourceItemId: sourceDateItemId, originalText: '2026-11-05', evidence: 'I visited a fictional customer on 2026-11-05.', certainty: 'EXPLICIT', clipId, target: 'ACTIVITY', targetItemId: null, proposedDateLocal: '2026-11-05', interpretation: 'EXACT', boundaryDateLocal: null, resolutionBasis: 'EXPLICIT_ABSOLUTE', status: 'PROPOSED' }],
    },
    receipt: null,
  }
}

function installApi(readyToConfirm: boolean, existingJobStatus: 'FAILED' | 'COMPLETED' | null = null,
  matches: { mentions: { sourceItemId: string; mention: string; status: string; candidates: { customerId: string; displayName: string; matchKind: 'EXACT' | 'POSSIBLE' }[] }[]; newCustomerCandidates: { customerId: string; displayName: string; matchKind: 'EXACT' | 'POSSIBLE' }[]; newCustomerMatchStatus: string } | ((saved: ReturnType<typeof proposal>) => { mentions: { sourceItemId: string; mention: string; status: string; candidates: { customerId: string; displayName: string; matchKind: 'EXACT' | 'POSSIBLE' }[] }[]; newCustomerCandidates: { customerId: string; displayName: string; matchKind: 'EXACT' | 'POSSIBLE' }[]; newCustomerMatchStatus: string }) = { mentions: [], newCustomerCandidates: [], newCustomerMatchStatus: 'NO_DRAFT' },
  includeCustomerMention = false, includeContactMention = false, warnings: string[] = [], initialProposal?: object) {
  const calls: { path: string; method: string; headers?: HeadersInit; body: string }[] = []
  const legacyProposal = existingJobStatus === 'COMPLETED' && !includeCustomerMention && !includeContactMention
  let storedProposal = (initialProposal ?? proposal(readyToConfirm, includeCustomerMention, legacyProposal, includeContactMention)) as ReturnType<typeof proposal>
  let jobRows: JobFixture[] = existingJobStatus ? [{
    id: jobId,
    privateNoteId: noteId,
    sourceClipIds: [clipId],
    status: existingJobStatus,
    result: existingJobStatus === 'COMPLETED' ? { schemaVersion: 3, transcriptions: [{ clipId, transcript: 'I visited a fictional customer.' }], extraction: { summary: 'Fictional visit', keyPoints: [] }, warnings } : null,
  }] : []
  let proposalRows = existingJobStatus === 'COMPLETED'
    ? [{ id: proposalId, aiJobId: jobId, privateNoteId: noteId, state: 'DRAFT' }]
    : []
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = String(input)
    const method = init?.method ?? 'GET'
    calls.push({ path, method, headers: init?.headers, body: String(init?.body ?? '') })
    if (path.startsWith('/api/v1/ai-jobs?')) return Response.json({ items: jobRows, page: 1, pageSize: 100, total: jobRows.length })
    if (path.startsWith('/api/v1/ai-proposals?')) return Response.json({ items: proposalRows, page: 1, pageSize: 100, total: proposalRows.length })
    if (path === `/api/v1/ai-proposals/${proposalId}` && method === 'GET') {
      calls[calls.length - 1].body = JSON.stringify(storedProposal.draft.activity)
      return Response.json(storedProposal, { headers: { ETag: '"proposal-version-1"' } })
    }
    if (path === `/api/v1/ai-proposals/${proposalId}/customer-matches`) return Response.json(typeof matches === 'function' ? matches(storedProposal) : matches, { headers: { 'Cache-Control': 'no-store' } })
    if (path === `/api/v1/customers/${customerId}/contacts?page=1&pageSize=100`) return Response.json({ items: [{ id: contactId, name: 'Laura Smith' }] })
    if (path.startsWith('/api/v1/users/active')) return Response.json({ items: [] })
    if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [{ id: customerId, legalName: 'Fictional Workshop' }], page: 1, pageSize: 25, total: 1 })
    if (path === `/api/v1/customers/${customerId}`) return Response.json({ id: customerId, legalName: 'Fictional Workshop' })
    if (path === `/api/v1/customers/${otherCustomerId}`) return Response.json({ id: otherCustomerId, legalName: 'Other exact Workshop' })
    if (path === '/api/v1/auth/csrf') return Response.json({ token: 'fictional-csrf-token' })
    if (path === '/api/v1/ai-jobs' && method === 'POST') {
      const request = JSON.parse(String(init?.body)) as { privateNoteId: string; clipIds: string[] }
      const next = {
        id: existingJobStatus ? reprocessedJobId : jobId,
        privateNoteId: request.privateNoteId,
        sourceClipIds: request.clipIds,
        status: 'COMPLETED',
        result: { schemaVersion: 3, transcriptions: [{ clipId, transcript: 'I visited a fictional customer on 2026-11-05. We discussed a fictional offer.' }], extraction: { summary: 'Fictional visit', keyPoints: [] }, warnings: [] },
      }
      jobRows = [next, ...jobRows]
      return Response.json(next, { status: 202 })
    }
    if (path === `/api/v1/ai-jobs/${jobId}/proposal` && method === 'POST') {
      storedProposal = proposal(readyToConfirm, includeCustomerMention, false, includeContactMention)
      proposalRows = [{ id: proposalId, aiJobId: jobId, privateNoteId: noteId, state: 'DRAFT' }]
      return Response.json(storedProposal, { status: 201, headers: { ETag: '"proposal-version-1"' } })
    }
    if (path === `/api/v1/ai-proposals/${proposalId}` && method === 'PATCH') {
      const body = JSON.parse(String(init?.body)) as { activity: ReturnType<typeof proposal>['draft']['activity']; commitments: ReturnType<typeof proposal>['draft']['commitments'] }
      storedProposal = { ...storedProposal, draft: { ...storedProposal.draft, activity: body.activity, commitments: body.commitments } }
      return Response.json(storedProposal, { headers: { ETag: '"proposal-version-2"' } })
    }
    if (path === `/api/v1/ai-proposals/${proposalId}/confirm` && method === 'POST') return Response.json({ activityId: '00000000-0000-0000-0000-000000000108', commitmentIds: [], confirmedAtUtc: '2026-11-05T12:00:00Z', confirmedByUserId: userId })
    throw new Error(`Unexpected request: ${method} ${path}`)
  })
  return calls
}

function renderWorkflow() {
  return render(<PrivateNoteAiWorkflow note={{ id: noteId, audioClips: [{ id: clipId }] }} readProblem={async response => `Request failed (${response.status}).`} />)
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); window.localStorage.clear() })

describe('PrivateNoteAiWorkflow', () => {
  it('localizes a persisted proposal, its access labels, and review dates without changing the original content', async () => {
    const base = proposal(true, true)
    const fixture = { ...base, draft: { ...base.draft,
      commitments: [{ ...base.draft.commitments[1], selected: true, assignedUserId: userId, dueDate: '2026-11-05' }],
      temporalSuggestions: [{ ...base.draft.temporalSuggestions[0], resolutionBasis: 'CONTEXTUAL_DATE',
        contextualMonthYear: true, originalText: 'el día 5',
        explanation: 'Legacy English explanation that should never render.',
        explanationMessages: [{ code: 'contextual_calendar_components' }, { code: 'operational_follow_up_window', days: 14 }, { code: '__proto__' }],
        warningCode: 'temporal_cue_conflict' }],
    } }
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    const calls = installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    render(<LocalizationProvider><LanguageSelector /><PrivateNoteAiWorkflow note={{ id: noteId, audioClips: [{ id: clipId }] }} readProblem={async () => 'Request failed.'} /></LocalizationProvider>)

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    expect((await screen.findAllByText(/Missing parts of the date were inferred/)).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/next 14 calendar days/).length).toBeGreaterThan(0)
    expect(screen.getAllByText('Review the proposed date or time together with its source evidence.').length).toBeGreaterThan(0)
    expect(screen.getByRole('combobox', { name: 'Category for Send the fictional offer' })).toBeInTheDocument()
    expect(screen.queryByText(/Legacy English explanation|__proto__/)).not.toBeInTheDocument()

    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(screen.getAllByText(/Los datos que faltaban se han deducido/).length).toBeGreaterThan(0)
    expect(screen.getAllByText(/próximos 14 días naturales/).length).toBeGreaterThan(0)
    expect(screen.getAllByText('Revisa la fecha o la hora propuesta junto con la evidencia original.').length).toBeGreaterThan(0)
    expect(screen.getByRole('combobox', { name: 'Categoría de Send the fictional offer' })).toBeInTheDocument()
    expect(screen.getByText(/Hay referencias temporales contradictorias/)).toHaveAttribute('role', 'status')
    expect(screen.getByDisplayValue('Fictional customer visit')).toBeInTheDocument()
    expect(screen.getByDisplayValue('Send the fictional offer')).toBeInTheDocument()
    expect(screen.getAllByText('I visited a fictional customer on 2026-11-05.', { selector: 'blockquote' }).length).toBeGreaterThan(0)
    expect(screen.queryByText(/Missing parts of the date|Legacy English explanation/)).not.toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: /Confirmar actividad/ }))
    const dialog = screen.getByRole('dialog')
    expect(within(dialog).getAllByText(/5 nov 2026/).length).toBeGreaterThan(0)
    expect(within(dialog).getByText('10:30:00')).toBeInTheDocument()
    expect(calls.every(call => call.method === 'GET')).toBe(true)
  })

  it('uses metadata to review historical contextual dates without showing persisted English prose', async () => {
    const base = proposal(true, true)
    const fixture = { ...base, draft: { ...base.draft, temporalSuggestions: [
      { ...base.draft.temporalSuggestions[0], resolutionBasis: 'CONTEXTUAL_DATE', contextualMonthYear: true,
        explanation: 'Missing calendar components were completed in a legacy draft.' },
    ] } }
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    render(<LocalizationProvider><LanguageSelector /><PrivateNoteAiWorkflow note={{ id: noteId, audioClips: [{ id: clipId }] }} readProblem={async () => 'Request failed.'} /></LocalizationProvider>)
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    expect((await screen.findAllByText(/Missing parts of the date were inferred/)).length).toBeGreaterThan(0)
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(screen.getAllByText(/Los datos que faltaban se han deducido/).length).toBeGreaterThan(0)
    expect(screen.queryByText(/completed in a legacy draft/)).not.toBeInTheDocument()
  })

  it.each(['HIGH', 'MEDIUM'])('preloads an approximate date with accessible %s confidence and keeps the edited value in final confirmation', async confidence => {
    const base = proposal(true, true)
    const fixture = { ...base, draft: { ...base.draft,
      commitments: [{ ...base.draft.commitments[1], selected: true, assignedUserId: userId, dueDate: '2026-12-04' }],
      temporalSuggestions: [{ ...base.draft.temporalSuggestions[0], target: 'COMMITMENT', targetItemId: offerCommitmentItemId,
        originalText: 'durante la primera semana de diciembre', proposedDateLocal: '2026-12-04', interpretation: 'APPROXIMATE_PERIOD',
        dateKind: 'APPROXIMATE', confidence, referenceSource: confidence === 'HIGH' ? 'EXPLICIT' : 'FILE_METADATA_HINT',
        explanation: 'First Friday inside the stated month; an operational planning assumption.', evidence: 'Enviaré la oferta durante la primera semana de diciembre.' }],
    } }
    const calls = installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    renderWorkflow()
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const due = await screen.findByLabelText('Due date for Send the fictional offer')
    expect(due).toHaveValue('2026-12-04')
    expect(screen.getByLabelText(`Date confidence ${confidence}`)).toHaveTextContent(`${confidence} confidence`)
    expect(screen.getByText('Approximate planning date')).toBeInTheDocument()
    if (confidence === 'MEDIUM') expect(screen.getByText(/Reference source: unverified file modification metadata/)).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Dates to resolve' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByText('Source evidence'))
    expect(within(due.closest('article')!).getByText('Enviaré la oferta durante la primera semana de diciembre.')).toBeInTheDocument()
    fireEvent.change(due, { target: { value: '2026-12-07' } })
    expect(screen.getByText(/Manually edited value: Dec 7, 2026/)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    const confirm = screen.getByRole('button', { name: 'Confirm Activity and 1 commitment' })
    await waitFor(() => expect(confirm).toBeEnabled())
    fireEvent.click(confirm)
    const dialog = await screen.findByRole('dialog', { name: 'Confirm CRM records?' })
    expect(dialog).toHaveTextContent('Dec 7, 2026')
    expect(dialog).toHaveTextContent('Approximate planning date')
    expect(dialog).toHaveTextContent(`${confidence} confidence`)
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
  })

  it('shows unresolved dates under their linked commitment and leaves only unlinked dates in the final review block', async () => {
    const base = proposal(true, true)
    const linkedReference = { ...base.draft.temporalSuggestions[0], sourceItemId: '00000000-0000-0000-0000-000000000128',
      originalText: 'antes de diez días', target: 'COMMITMENT' as const, targetItemId: offerCommitmentItemId,
      proposedDateLocal: null, interpretation: 'UNRESOLVED' }
    const unlinkedReference = { ...base.draft.temporalSuggestions[0], sourceItemId: '00000000-0000-0000-0000-000000000129',
      originalText: 'durante la campaña', target: null, targetItemId: null, proposedDateLocal: null, interpretation: 'UNRESOLVED' }
    const fixture = { ...base, draft: { ...base.draft, temporalSuggestions: [linkedReference, unlinkedReference] } }
    installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const dueDate = await screen.findByLabelText('Due date for Send the fictional offer')
    const commitment = within(dueDate.closest('article')!)
    expect(commitment.getByText('Date to resolve for this commitment')).toBeInTheDocument()
    expect(commitment.getByText(/Extracted reference: “antes de diez días”/)).toBeInTheDocument()

    const datesSection = screen.getByRole('heading', { name: 'Dates to resolve' }).closest('section')!
    expect(within(datesSection).getByText(/Extracted reference: “durante la campaña”/)).toBeInTheDocument()
    expect(within(datesSection).queryByText(/antes de diez días/)).not.toBeInTheDocument()
    expect(within(datesSection).getByRole('combobox', { name: /Apply temporal reference/ })).toBeInTheDocument()
  })

  it('keeps third-party timing as context without requiring an internal commitment assignment', async () => {
    const base = proposal(true, true)
    const ownerIndex = base.sourceItems.length
    const source = base.sourceItems.find(item => item.itemId === sourceDateItemId)!
    const fixture = { ...base, sourceItems: [
      ...base.sourceItems.map(item => item.itemId === sourceDateItemId ? { ...item,
        interpretation: { ...source.interpretation!, temporal: { ...source.interpretation!.temporal!, target: 'COMMITMENT', relatedItemIndex: ownerIndex } } } : item),
      { itemId: '00000000-0000-0000-0000-000000000127', kind: 'PENDING_ACTION', text: 'Customer reviews the quotation', evidence: 'El cliente revisará la oferta el viernes.', certainty: 'EXPLICIT', clipId,
        interpretation: { activityType: null, activityStatus: null, actorRole: 'CUSTOMER', actionIntent: 'AGREED', commitmentCategory: null, commercialSignal: null, temporal: null } },
    ], draft: { ...base.draft, temporalSuggestions: [{ ...base.draft.temporalSuggestions[0], target: null,
      originalText: 'el viernes', proposedDateLocal: null, interpretation: 'UNRESOLVED' }] } }
    installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    renderWorkflow()
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    expect(await screen.findByText('Customer and third-party timing (context only)')).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Dates to resolve' })).not.toBeInTheDocument()
    expect(screen.queryByRole('combobox', { name: /Apply temporal phrase/ })).not.toBeInTheDocument()
  })

  it('keeps deadline evidence with stable commitment IDs after reordering and shows conflicts before final confirmation', async () => {
    const base = proposal(true, true)
    const sheetsId = '00000000-0000-0000-0000-000000000121'
    const answerId = '00000000-0000-0000-0000-000000000122'
    const fixture = { ...base, draft: { ...base.draft,
      commitments: [
        { itemId: answerId, sourceItemId: answerId, description: 'Give the logistics answer', category: 'TASK', selected: true, assignedUserId: userId, dueDate: '2026-11-16' },
        { itemId: sheetsId, sourceItemId: sheetsId, description: 'Send technical sheets', category: 'DELIVERABLE', selected: false, assignedUserId: null, dueDate: '2026-11-09' },
        { itemId: offerCommitmentItemId, sourceItemId: offerCommitmentItemId, description: 'Send the fictional offer', category: 'DELIVERABLE', selected: false, assignedUserId: null, dueDate: '2026-11-13' },
      ],
      temporalSuggestions: [
        { ...base.draft.temporalSuggestions[0], sourceItemId: '00000000-0000-0000-0000-000000000123', target: 'COMMITMENT', targetItemId: offerCommitmentItemId, originalText: 'antes de una semana', proposedDateLocal: '2026-11-13', boundaryDateLocal: '2026-11-14', interpretation: 'BEFORE' },
        { ...base.draft.temporalSuggestions[0], sourceItemId: '00000000-0000-0000-0000-000000000124', target: 'COMMITMENT', targetItemId: sheetsId, originalText: 'como tarde el lunes que viene', proposedDateLocal: '2026-11-09' },
        { ...base.draft.temporalSuggestions[0], sourceItemId: '00000000-0000-0000-0000-000000000125', target: 'COMMITMENT', targetItemId: answerId, originalText: 'el día 16 como tarde, es decir, en diez días', proposedDateLocal: '2026-11-16', alternativeDateLocal: '2026-11-17', referenceDateLocal: '2026-11-07', contextualMonthYear: true, warningCode: 'day_duration_conflict', confidence: 'LOW', dateKind: 'CALCULATED' },
      ],
    } }
    const calls = installApi(true, 'COMPLETED', undefined, true, false, [], fixture)
    renderWorkflow()
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const answerInput = await screen.findByLabelText('Due date for Give the logistics answer')
    const answerCard = within(answerInput.closest('article')!)
    expect(answerCard.getByLabelText('Date confidence LOW')).toHaveTextContent('LOW confidence')
    expect(answerCard.getByText(/relative duration from Nov 7, 2026 gives Nov 17, 2026/)).toBeInTheDocument()
    expect(answerCard.getByText(/Month and year come from the Activity-date context/)).toBeInTheDocument()
    expect(answerCard.queryByText(/Extracted reference: “antes de una semana”/)).not.toBeInTheDocument()
    const sheetsCard = within(screen.getByLabelText('Due date for Send technical sheets').closest('article')!)
    expect(sheetsCard.getByText(/Extracted reference: “como tarde el lunes que viene”/)).toBeInTheDocument()
    expect(sheetsCard.queryByText(/relative duration from/)).not.toBeInTheDocument()
    fireEvent.change(answerInput, { target: { value: '2026-11-18' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    const confirm = screen.getByRole('button', { name: 'Confirm Activity and 1 commitment' })
    await waitFor(() => expect(confirm).toBeEnabled())
    fireEvent.click(confirm)
    const dialog = await screen.findByRole('dialog', { name: 'Confirm CRM records?' })
    expect(within(dialog).getByText('Give the logistics answer')).toBeInTheDocument()
    expect(within(dialog).getByText('Due date: Nov 18, 2026')).toBeInTheDocument()
    expect(dialog).toHaveTextContent('Nov 17, 2026')
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
  })

  it.each(['FAILED', 'COMPLETED'] as const)('reprocesses a terminal %s job as a new job while preserving its history', async status => {
    const calls = installApi(false, status)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const reprocessButton = await screen.findByRole('button', { name: 'Reprocess with AI' })
    await waitFor(() => expect(reprocessButton).toBeEnabled())
    fireEvent.click(reprocessButton)

    await waitFor(() => expect(calls.filter(call => call.path === '/api/v1/ai-jobs' && call.method === 'POST')).toHaveLength(1))
    const createCall = calls.find(call => call.path === '/api/v1/ai-jobs' && call.method === 'POST')!
    expect(JSON.parse(createCall.body)).toEqual({ privateNoteId: noteId, clipIds: [clipId] })
    expect(new Headers(createCall.headers).get('Idempotency-Key')).toHaveLength(72)
    expect(calls.some(call => call.path.endsWith('/retry'))).toBe(false)
    expect(calls.some(call => call.method === 'DELETE')).toBe(false)
    expect(screen.getByRole('combobox', { name: 'AI Job' })).toHaveValue(reprocessedJobId)

    if (status === 'COMPLETED') {
      fireEvent.change(screen.getByRole('combobox', { name: 'AI Job' }), { target: { value: jobId } })
      expect(await screen.findByRole('heading', { name: 'Activity' })).toBeInTheDocument()
      expect(calls.some(call => call.path === `/api/v1/ai-proposals/${proposalId}`)).toBe(true)
    }
  })

  it('shows a safe warning when unverified extracted items were omitted', async () => {
    installApi(false, 'COMPLETED', undefined, false, false, ['unverified_extraction_items_omitted'])
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    expect(await screen.findByText(/Some extracted details were omitted because their evidence could not be verified in the transcript/)).toBeInTheDocument()
    expect(screen.getByText(/Review the transcript and enter any missing details manually before confirming/)).toBeInTheDocument()
  })

  it('keeps the transcript readable and evidence collapsed, with no CRM mutation before confirmation', async () => {
    const calls = installApi(false)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const processButton = await screen.findByRole('button', { name: 'Process saved audio' })
    await waitFor(() => expect(processButton).toBeEnabled())
    fireEvent.click(processButton)
    const transcript = await screen.findByLabelText('Full transcript')
    expect(transcript).toHaveTextContent('I visited a fictional customer on 2026-11-05.')
    expect(transcript.textContent).toContain('\n\n')
    expect(transcript).toHaveStyle({ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' })
    const reviewButton = await screen.findByRole('button', { name: 'Review results' })
    await waitFor(() => expect(reviewButton).toBeEnabled())
    fireEvent.click(reviewButton)
    const evidenceSummary = await screen.findByText('View extracted evidence (2)')
    const evidenceDisclosure = evidenceSummary.closest('details')
    expect(evidenceDisclosure).not.toHaveAttribute('open')
    fireEvent.click(evidenceSummary)
    expect(within(evidenceDisclosure!).getAllByText('I visited a fictional customer on 2026-11-05.', { selector: 'blockquote' })).toHaveLength(3)
    expect(screen.getByText(/Suggested interpretation: Activity Visit · Status COMPLETED/)).toBeInTheDocument()
    expect(screen.getByText(/editable proposal/i)).toBeInTheDocument()

    expect(screen.getByRole('button', { name: 'Confirm Activity and 0 commitments' })).toBeDisabled()
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
    expect(calls.some(call => call.path.includes('/activities') || call.path.includes('/commitments'))).toBe(false)
  })

  it('preselects one exact Customer match only for an uninitialized private choice and keeps it after save and reopen', async () => {
    const calls = installApi(false, 'COMPLETED', { mentions: [{ sourceItemId: customerMentionItemId, mention: 'Fictional Workshop', status: 'EXACT_MATCH',
      candidates: [{ customerId, displayName: 'Fictional Workshop', matchKind: 'EXACT' }] }], newCustomerCandidates: [], newCustomerMatchStatus: 'NO_DRAFT' }, true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const customer = await screen.findByRole('combobox', { name: 'AI proposal Customer' })
    await waitFor(() => expect(customer).toHaveValue('Fictional Workshop'))
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PATCH')).toBe(true))
    const patch = calls.find(call => call.method === 'PATCH')!
    const savedActivity = (JSON.parse(patch.body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }).activity
    expect(savedActivity.customerDecisionState).toBe('AUTO_SUGGESTED')
    expect(savedActivity.customerId).toBe(customerId)

    fireEvent.click(screen.getByRole('button', { name: 'Hide AI review' }))
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'AI proposal Customer' })).toHaveValue('Fictional Workshop'))
    expect(calls.some(call => call.method === 'POST' && call.path === '/api/v1/customers')).toBe(false)
  })

  it('preserves a manually selected Customer and Activity date when exact suggestions refresh', async () => {
    const matches = { mentions: [{ sourceItemId: customerMentionItemId, mention: 'Fictional Workshop', status: 'EXACT_MATCH',
      candidates: [{ customerId: otherCustomerId, displayName: 'Other exact Workshop', matchKind: 'EXACT' as const }] }],
      newCustomerCandidates: [], newCustomerMatchStatus: 'NO_DRAFT' }
    const calls = installApi(true, null, matches, true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    fireEvent.click(await screen.findByRole('button', { name: 'Process saved audio' }))
    await screen.findByRole('button', { name: 'Review results' })
    fireEvent.click(screen.getByRole('button', { name: 'Review results' }))
    const title = await screen.findByRole('textbox', { name: 'Activity title' })
    expect(title.tagName).toBe('TEXTAREA')
    expect(title).toHaveAttribute('rows', '4')
    expect(title.parentElement).toHaveClass('ai-proposal-title-field', 'ai-proposal-wide-field')
    expect(title).toHaveValue('Fictional customer visit')
    const date = screen.getByLabelText('Activity date')
    fireEvent.change(date, { target: { value: '2026-11-06' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PATCH')).toBe(true))
    const firstSave = JSON.parse(calls.find(call => call.method === 'PATCH')!.body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }
    expect(firstSave.activity.customerDecisionState).toBe('USER_SELECTED')
    expect(firstSave.activity.customerId).toBe(customerId)
    expect(firstSave.activity.activityDateLocal).toBe('2026-11-06')
    expect(firstSave.activity.activityDateState).toBe('USER_EDITED')
    expect(firstSave.activity.activityDateSource).toBe('MANUAL')

    cleanup()
    renderWorkflow()
    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    await waitFor(() => expect(calls.filter(call => call.method === 'GET' && call.path === `/api/v1/ai-proposals/${proposalId}`).length).toBeGreaterThan(0))
    const reloadedProposal = JSON.parse(calls.filter(call => call.method === 'GET' && call.path === `/api/v1/ai-proposals/${proposalId}`).at(-1)!.body) as ReturnType<typeof proposal>['draft']['activity']
    expect(reloadedProposal.customerDecisionState).toBe('USER_SELECTED')
    expect(reloadedProposal.customerId).toBe(customerId)
    expect(reloadedProposal.activityDateLocal).toBe('2026-11-06')
  })

  it('suggests exact Contacts only within the selected Customer and preserves a dismissed suggestion', async () => {
    const calls = installApi(true, 'COMPLETED', { mentions: [], newCustomerCandidates: [], newCustomerMatchStatus: 'NO_DRAFT' }, false, true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    fireEvent.click(await screen.findByText('Associate existing contacts (optional)'))
    const contact = await screen.findByRole('combobox', { name: 'Contact for Laura Smith' })
    await waitFor(() => expect(contact).toHaveValue(contactId))
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(calls.filter(call => call.method === 'PATCH')).toHaveLength(1))
    const firstPatch = JSON.parse(calls.find(call => call.method === 'PATCH')!.body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }
    expect(firstPatch.activity.contactIds).toEqual([contactId])
    expect(firstPatch.activity.contactResolutions[0]).toMatchObject({ contactId, state: 'AUTO_SUGGESTED' })

    fireEvent.change(contact, { target: { value: '' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(calls.filter(call => call.method === 'PATCH')).toHaveLength(2))
    const secondPatch = JSON.parse(calls.filter(call => call.method === 'PATCH')[1].body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }
    expect(secondPatch.activity.contactIds).toEqual([])
    expect(secondPatch.activity.contactResolutions[0]).toMatchObject({ contactId: null, state: 'USER_DISMISSED' })
    expect(calls.some(call => call.path.startsWith('/api/v1/contacts'))).toBe(false)
  })

  it('prepares an editable private new-Customer draft when a clear mention has no match', async () => {
    const matches = (saved: ReturnType<typeof proposal>) => ({
      mentions: [{ sourceItemId: customerMentionItemId, mention: 'Fictional Workshop', status: 'NO_MATCH', candidates: [] }],
      newCustomerCandidates: [], newCustomerMatchStatus: saved.draft.activity.newCustomer ? 'NO_MATCH' : 'NO_DRAFT',
    })
    const calls = installApi(false, 'COMPLETED', matches, true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const legalName = await screen.findByRole('textbox', { name: 'Legal name' })
    await waitFor(() => expect(legalName).toHaveValue('Fictional Workshop'))
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(calls.some(call => call.method === 'PATCH')).toBe(true))
    const patch = calls.find(call => call.method === 'PATCH')!
    const savedActivity = (JSON.parse(patch.body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }).activity
    expect(savedActivity.customerDecisionState).toBe('AUTO_NEW_CUSTOMER_DRAFT')
    expect(savedActivity).toMatchObject({ newCustomer: { legalName: 'Fictional Workshop' } })
    expect(calls.some(call => call.method === 'POST' && call.path === '/api/v1/customers')).toBe(false)
  })

  it('loads duplicate candidates from the saved private draft and requires an explicit distinct-Customer acknowledgement', async () => {
    let matchRequests = 0
    const matches = () => ++matchRequests > 1
      ? { mentions: [{ sourceItemId: customerMentionItemId, mention: 'Fictional Workshop', status: 'NO_MATCH', candidates: [] }],
        newCustomerCandidates: [{ customerId, displayName: 'Fictional Workshop', matchKind: 'POSSIBLE' as const }], newCustomerMatchStatus: 'POSSIBLE_MATCHES' }
      : { mentions: [{ sourceItemId: customerMentionItemId, mention: 'Fictional Workshop', status: 'NO_MATCH', candidates: [] }],
        newCustomerCandidates: [], newCustomerMatchStatus: 'NO_DRAFT' }
    const calls = installApi(false, 'COMPLETED', matches, true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    await screen.findByRole('textbox', { name: 'Legal name' })
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    const acknowledge = await screen.findByRole('button', { name: 'Acknowledge matches and create a distinct Customer' })
    fireEvent.click(acknowledge)
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))

    await waitFor(() => expect(calls.filter(call => call.method === 'PATCH')).toHaveLength(2))
    const lastPatch = calls.filter(call => call.method === 'PATCH').at(-1)!
    const savedActivity = (JSON.parse(lastPatch.body) as { activity: ReturnType<typeof proposal>['draft']['activity'] }).activity
    expect(savedActivity.customerDecisionState).toBe('USER_CONFIRMED_DISTINCT')
    expect(savedActivity.acknowledgedDuplicateIds).toEqual([customerId])
    expect(calls.some(call => call.path.startsWith('/api/v1/customers/duplicate-check'))).toBe(false)
    expect(calls.some(call => call.method === 'POST' && call.path === '/api/v1/customers')).toBe(false)
  })

  it('does not assign a client action to the current user when it is selected', async () => {
    installApi(false)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const processButton = await screen.findByRole('button', { name: 'Process saved audio' })
    await waitFor(() => expect(processButton).toBeEnabled())
    fireEvent.click(processButton)
    const reviewButton = await screen.findByRole('button', { name: 'Review results' })
    await waitFor(() => expect(reviewButton).toBeEnabled())
    fireEvent.click(reviewButton)
    fireEvent.click((await screen.findAllByRole('checkbox', { name: 'Include in CRM' }))[0])

    expect(await screen.findByRole('combobox', { name: 'Owner for Laura reviews the fictional proposal internally' })).toHaveValue('')
    expect(screen.getByRole('button', { name: 'Confirm Activity and 1 commitment' })).toBeDisabled()
  })

  it('lets the owner correct a proposed date target without leaving it on both CRM records', async () => {
    installApi(true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const processButton = await screen.findByRole('button', { name: 'Process saved audio' })
    await waitFor(() => expect(processButton).toBeEnabled())
    fireEvent.click(processButton)
    const reviewButton = await screen.findByRole('button', { name: 'Review results' })
    await waitFor(() => expect(reviewButton).toBeEnabled())
    fireEvent.click(reviewButton)

    const evidenceSummary = await screen.findByText('View extracted evidence (2)')
    fireEvent.click(evidenceSummary)
    fireEvent.change(await screen.findByRole('combobox', { name: 'Target for 2026-11-05' }), { target: { value: `COMMITMENT:${offerCommitmentItemId}` } })

    expect(screen.getByLabelText('Activity date')).toHaveValue('')
    expect(screen.getByLabelText('Due date for Send the fictional offer')).toHaveValue('2026-11-05')
  })

  it('requires an explicit confirmation dialog action before submitting a persisted proposal', async () => {
    const calls = installApi(true)
    renderWorkflow()

    fireEvent.click(screen.getByRole('button', { name: 'Process and review' }))
    const processButton = await screen.findByRole('button', { name: 'Process saved audio' })
    await waitFor(() => expect(processButton).toBeEnabled())
    fireEvent.click(processButton)
    const reviewButton = await screen.findByRole('button', { name: 'Review results' })
    await waitFor(() => expect(reviewButton).toBeEnabled())
    fireEvent.click(reviewButton)
    const confirmButton = await screen.findByRole('button', { name: 'Confirm Activity and 0 commitments' })
    await waitFor(() => expect(confirmButton).toBeEnabled())
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)

    fireEvent.change(screen.getByRole('textbox', { name: 'Activity title' }), { target: { value: 'Reviewed fictional visit' } })
    expect(confirmButton).toBeDisabled()
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }))
    await waitFor(() => expect(confirmButton).toBeEnabled())
    expect(calls.some(call => call.method === 'PATCH' && call.path === `/api/v1/ai-proposals/${proposalId}`)).toBe(true)

    fireEvent.click(confirmButton)
    const dialog = await screen.findByRole('dialog', { name: 'Confirm CRM records?' })
    expect(within(dialog).getByText(/Fictional Workshop/)).toBeInTheDocument()
    expect(within(dialog).getByRole('heading', { name: 'Activity details' })).toBeInTheDocument()
    expect(within(dialog).getByRole('heading', { name: 'Selected commitments (0)' })).toBeInTheDocument()
    expect(within(dialog).getByText('Fictional discussion.')).toBeInTheDocument()
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm and create' }))

    await waitFor(() => expect(calls.filter(call => call.path.endsWith('/confirm'))).toHaveLength(1))
    expect(await screen.findByText(/Created Activity/)).toBeInTheDocument()
    expect(screen.getByText(/Activity date confirmed: Nov 5, 2026 \(manually entered by the owner\); start time confirmed: 10:30:00 AM\./)).toBeInTheDocument()
    expect(screen.getByText(/Confirmed from “2026-11-05”: Nov 5, 2026/)).toBeInTheDocument()
    expect(calls.some(call => call.path.includes('/activities') || call.path.includes('/commitments'))).toBe(false)
  })
})

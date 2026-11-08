import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PrivateNoteAiWorkflow } from './PrivateNoteAiWorkflow'

type JobFixture = { id: string; privateNoteId: string; sourceClipIds: string[]; status: string; result: { schemaVersion: number; transcriptions: { clipId: string; transcript: string }[]; extraction: { summary: string; keyPoints: string[] } } | null }

const noteId = '00000000-0000-0000-0000-000000000101'
const clipId = '00000000-0000-0000-0000-000000000102'
const jobId = '00000000-0000-0000-0000-000000000103'
const proposalId = '00000000-0000-0000-0000-000000000104'
const reprocessedJobId = '00000000-0000-0000-0000-000000000112'
const userId = '00000000-0000-0000-0000-000000000105'
const customerId = '00000000-0000-0000-0000-000000000106'
const sourceDateItemId = '00000000-0000-0000-0000-000000000110'
const offerCommitmentItemId = '00000000-0000-0000-0000-000000000111'

function proposal(readyToConfirm: boolean) {
  return {
    id: proposalId,
    aiJobId: jobId,
    privateNoteId: noteId,
    proposalSchemaVersion: 1,
    resultSchemaVersion: 2,
    extractionSchemaVersion: 3,
    state: 'DRAFT',
    sourceItems: [
      { itemId: '00000000-0000-0000-0000-000000000107', kind: 'ACTIVITY', text: 'Visit', evidence: 'I visited a fictional customer on 2026-11-05.', certainty: 'INFERRED', clipId, interpretation: { activityType: 'VISIT', activityStatus: 'COMPLETED', actorRole: 'NOT_APPLICABLE', actionIntent: 'NOT_APPLICABLE', commitmentCategory: null, commercialSignal: null, temporal: null } },
      { itemId: sourceDateItemId, kind: 'DATE', text: '2026-11-05', evidence: 'I visited a fictional customer on 2026-11-05.', certainty: 'EXPLICIT', clipId, interpretation: { activityType: null, activityStatus: null, actorRole: 'NOT_APPLICABLE', actionIntent: 'NOT_APPLICABLE', commitmentCategory: null, commercialSignal: null, temporal: { kind: 'ABSOLUTE_DATE', target: 'ACTIVITY', constraint: 'EXACT', localDate: '2026-11-05', endLocalDate: null, relativeOffsetDays: null, relativeAmount: null, relativeUnit: null, weekday: null, weekdayQualifier: null, localTime: null, timeRole: 'NOT_APPLICABLE', relatedItemIndex: 0, corroboratingDayOfMonth: null } } },
    ],
    draft: {
      timeZoneId: 'Europe/Madrid',
      activity: {
        customerId: readyToConfirm ? customerId : null,
        title: 'Fictional customer visit',
        type: 'VISIT',
        status: 'COMPLETED',
        activityDateLocal: readyToConfirm ? '2026-11-05' : null,
        activityTimeLocal: readyToConfirm ? '10:30:00' : null,
        activityEndTimeLocal: null,
        notes: null,
        summary: 'Fictional discussion.',
        location: null,
        responsibleUserId: null,
        contactIds: [],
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

function installApi(readyToConfirm: boolean, existingJobStatus: 'FAILED' | 'COMPLETED' | null = null) {
  const calls: { path: string; method: string; headers?: HeadersInit; body: string }[] = []
  let storedProposal = proposal(readyToConfirm)
  let jobRows: JobFixture[] = existingJobStatus ? [{
    id: jobId,
    privateNoteId: noteId,
    sourceClipIds: [clipId],
    status: existingJobStatus,
    result: existingJobStatus === 'COMPLETED' ? { schemaVersion: 2, transcriptions: [{ clipId, transcript: 'I visited a fictional customer.' }], extraction: { summary: 'Fictional visit', keyPoints: [] } } : null,
  }] : []
  const proposalRows = existingJobStatus === 'COMPLETED'
    ? [{ id: proposalId, aiJobId: jobId, privateNoteId: noteId, state: 'DRAFT' }]
    : []
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = String(input)
    const method = init?.method ?? 'GET'
    calls.push({ path, method, headers: init?.headers, body: String(init?.body ?? '') })
    if (path.startsWith('/api/v1/ai-jobs?')) return Response.json({ items: jobRows, page: 1, pageSize: 100, total: jobRows.length })
    if (path.startsWith('/api/v1/ai-proposals?')) return Response.json({ items: proposalRows, page: 1, pageSize: 100, total: proposalRows.length })
    if (path === `/api/v1/ai-proposals/${proposalId}`) return Response.json(storedProposal, { headers: { ETag: '"proposal-version-1"' } })
    if (path.startsWith('/api/v1/users/active')) return Response.json({ items: [] })
    if (path.startsWith('/api/v1/customers?')) return Response.json({ items: [{ id: customerId, legalName: 'Fictional Workshop' }], page: 1, pageSize: 25, total: 1 })
    if (path === `/api/v1/customers/${customerId}`) return Response.json({ id: customerId, legalName: 'Fictional Workshop' })
    if (path === '/api/v1/auth/csrf') return Response.json({ token: 'fictional-csrf-token' })
    if (path === '/api/v1/ai-jobs' && method === 'POST') {
      const request = JSON.parse(String(init?.body)) as { privateNoteId: string; clipIds: string[] }
      const next = {
        id: existingJobStatus ? reprocessedJobId : jobId,
        privateNoteId: request.privateNoteId,
        sourceClipIds: request.clipIds,
        status: 'COMPLETED',
        result: { schemaVersion: 2, transcriptions: [{ clipId, transcript: 'I visited a fictional customer on 2026-11-05. We discussed a fictional offer.' }], extraction: { summary: 'Fictional visit', keyPoints: [] } },
      }
      jobRows = [next, ...jobRows]
      return Response.json(next, { status: 202 })
    }
    if (path === `/api/v1/ai-jobs/${jobId}/proposal` && method === 'POST') return Response.json(proposal(readyToConfirm), { status: 201, headers: { ETag: '"proposal-version-1"' } })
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

afterEach(() => { cleanup(); vi.restoreAllMocks() })

describe('PrivateNoteAiWorkflow', () => {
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
    expect(await screen.findAllByText('I visited a fictional customer on 2026-11-05.', { selector: 'blockquote' })).toHaveLength(3)
    expect(screen.getByText(/Suggested interpretation: Activity VISIT · Status COMPLETED/)).toBeInTheDocument()
    expect(screen.getByText(/editable proposal/i)).toBeInTheDocument()

    expect(screen.getByRole('button', { name: 'Confirm Activity and 0 commitments' })).toBeDisabled()
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
    expect(calls.some(call => call.path.includes('/activities') || call.path.includes('/commitments'))).toBe(false)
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
    expect(calls.some(call => call.path.endsWith('/confirm'))).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm and create' }))

    await waitFor(() => expect(calls.filter(call => call.path.endsWith('/confirm'))).toHaveLength(1))
    expect(await screen.findByText(/Created Activity/)).toBeInTheDocument()
    expect(screen.getByText('Activity date confirmed: 2026-11-05; start time confirmed: 10:30:00.')).toBeInTheDocument()
    expect(screen.getByText(/Confirmed from “2026-11-05”: 2026-11-05/)).toBeInTheDocument()
    expect(calls.some(call => call.path.includes('/activities') || call.path.includes('/commitments'))).toBe(false)
  })
})

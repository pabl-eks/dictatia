import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { CalendarPage } from './CalendarPage'
import { LanguageSelector, LocalizationProvider } from '../localization'

afterEach(() => {
  cleanup()
  window.localStorage.removeItem('dictatia.preferredLanguage')
  vi.restoreAllMocks()
})

describe('FullCalendar localization', () => {
  it('uses localized calendar labels in the day, week and agenda views after a language switch', async () => {
    window.localStorage.setItem('dictatia.preferredLanguage', 'en')
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => Response.json({
      items: [], page: 1, pageSize: 100, total: 0, nextCursor: null, hasMore: false,
    }))

    render(<LocalizationProvider><LanguageSelector /><CalendarPage
      initialState={{ date: '2026-11-25', view: 'timeGridDay', includeCommitments: false, customer: undefined, type: '', status: '', responsible: '' }}
      onOpenActivity={vi.fn()} onCreateActivity={vi.fn()}
    /></LocalizationProvider>)

    expect(await screen.findByText('All-day')).toBeInTheDocument()
    fireEvent.change(screen.getByRole('combobox', { name: 'Language' }), { target: { value: 'es-ES' } })
    expect(await screen.findByText(/Todo\s+el día/)).toBeInTheDocument()
    expect(screen.getByText('Con hora')).toBeInTheDocument()

    const views = within(screen.getByRole('group', { name: 'Vista del calendario' }))
    fireEvent.click(views.getByRole('button', { name: 'Semana' }))
    expect(await views.findByRole('button', { name: 'Semana', pressed: true })).toBeInTheDocument()
    expect(screen.getByText(/Todo\s+el día/)).toBeInTheDocument()
    fireEvent.click(views.getByRole('button', { name: 'Agenda' }))
    expect(await screen.findByText('No hay eventos para mostrar')).toBeInTheDocument()
    expect(screen.queryByText('No events to display')).not.toBeInTheDocument()
  })
})

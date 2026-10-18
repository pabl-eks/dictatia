import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { SearchableMultiSelect, SearchableSelect } from './SearchableSelect'

describe('SearchableSelect', () => {
  it('reopens the options after clicking a selected value without leaving the field', () => {
    render(<SearchableSelect label="Responsible" value="alice" options={[{ value: 'alice', label: 'Alice' }, { value: 'bob', label: 'Bob' }]} onChange={vi.fn()} />)

    const input = screen.getByRole('combobox', { name: 'Responsible' })
    fireEvent.focus(input)
    const option = screen.getByRole('option', { name: 'Alice' })
    fireEvent.mouseDown(option)
    fireEvent.click(option)
    expect(input).toHaveValue('Alice')
    fireEvent.keyDown(input, { key: 'Escape' })
    expect(input).toHaveAttribute('aria-expanded', 'false')

    fireEvent.click(input)

    expect(input).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByRole('listbox', { name: 'Responsible options' })).toBeInTheDocument()
  })

  it('reopens the multi-value options after the field is closed while retaining selections', () => {
    render(<SearchableMultiSelect label="Contacts" values={['alice']} options={[{ value: 'alice', label: 'Alice' }, { value: 'bob', label: 'Bob' }]} onChange={vi.fn()} />)

    const input = screen.getByRole('combobox', { name: 'Contacts' })
    fireEvent.focus(input)
    fireEvent.keyDown(input, { key: 'Escape' })
    expect(input).toHaveAttribute('aria-expanded', 'false')

    fireEvent.click(input)

    expect(input).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByRole('listbox', { name: 'Contacts options' })).toBeInTheDocument()
  })
})

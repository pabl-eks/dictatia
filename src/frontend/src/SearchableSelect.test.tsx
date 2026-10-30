import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { SearchableMultiSelect, SearchableSelect } from './SearchableSelect'

afterEach(() => cleanup())

describe('SearchableSelect', () => {
  it('filters local options case- and accent-insensitively', () => {
    render(<SearchableSelect label="Customer" value="" options={[{ value: '', label: 'All customers' }, { value: 'customer-1', label: 'Talleres García' }]} onChange={vi.fn()} />)

    const input = screen.getByRole('combobox', { name: 'Customer' })
    fireEvent.focus(input)
    fireEvent.change(input, { target: { value: 'garcia' } })

    expect(screen.getByRole('option', { name: 'Talleres García' })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: 'All customers' })).not.toBeInTheDocument()
  })

  it('keeps an empty reference search empty after repeated Backspace presses', () => {
    const onChange = vi.fn()
    render(<SearchableSelect label="Customer" value="" options={[{ value: '', label: 'No customer' }, { value: 'customer-1', label: 'Talleres García' }]} onChange={onChange} />)

    const input = screen.getByRole('combobox', { name: 'Customer' })
    fireEvent.focus(input)
    fireEvent.change(input, { target: { value: 'Talleres' } })
    fireEvent.change(input, { target: { value: '' } })
    fireEvent.keyDown(input, { key: 'Backspace' })
    fireEvent.keyDown(input, { key: 'Backspace' })
    fireEvent.keyDown(input, { key: 'Delete' })

    expect(input).toHaveValue('')
    expect(onChange).not.toHaveBeenCalled()
  })

  it('does not select the active empty option until Enter confirms it', () => {
    const onChange = vi.fn()
    render(<SearchableSelect label="Customer" value="" options={[{ value: '', label: 'No customer' }, { value: 'customer-1', label: 'Talleres García' }]} onChange={onChange} />)

    const input = screen.getByRole('combobox', { name: 'Customer' })
    fireEvent.focus(input)
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    expect(onChange).not.toHaveBeenCalled()
    expect(input).toHaveValue('')

    fireEvent.keyDown(input, { key: 'ArrowUp' })
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onChange).toHaveBeenCalledWith('')
    expect(input).toHaveValue('')
  })

  it('keeps the input empty when No customer is explicitly selected', () => {
    const onChange = vi.fn()
    const view = render(<SearchableSelect label="Customer" value="customer-1" selectedOption={{ value: 'customer-1', label: 'Talleres García' }} options={[{ value: '', label: 'No customer' }, { value: 'customer-1', label: 'Talleres García' }]} onChange={onChange} />)

    const input = screen.getByRole('combobox', { name: 'Customer' })
    fireEvent.click(input)
    fireEvent.click(screen.getByRole('option', { name: 'No customer' }))
    view.rerender(<SearchableSelect label="Customer" value="" options={[{ value: '', label: 'No customer' }, { value: 'customer-1', label: 'Talleres García' }]} onChange={onChange} />)

    expect(onChange).toHaveBeenCalledWith('')
    expect(input).toHaveValue('')
  })

  it('keeps the selected label visible when remote results no longer include it', () => {
    const selected = { value: 'customer-42', label: 'Talleres García' }
    const { rerender } = render(<SearchableSelect label="Customer" value={selected.value} selectedOption={selected} options={[selected]} onChange={vi.fn()} />)
    const input = screen.getByRole('combobox', { name: 'Customer' })
    expect(input).toHaveValue(selected.label)

    rerender(<SearchableSelect label="Customer" value={selected.value} selectedOption={selected} options={[{ value: '', label: 'All customers' }]} onChange={vi.fn()} />)
    expect(input).toHaveValue(selected.label)
  })

  it('reopens the options after clicking a selected value without leaving the field', () => {
    render(<SearchableSelect label="Responsible" value="alice" options={[{ value: 'alice', label: 'Alice' }, { value: 'bob', label: 'Bob' }]} onChange={vi.fn()} />)

    const input = screen.getByRole('combobox', { name: 'Responsible' })
    fireEvent.focus(input)
    const option = screen.getByRole('option', { name: 'Alice' })
    fireEvent.mouseDown(option)
    fireEvent.click(option)
    expect(input).toHaveValue('Alice')
    expect(input).toHaveAttribute('aria-expanded', 'false')
    fireEvent.click(input)

    expect(input).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByRole('listbox', { name: 'Responsible options' })).toBeInTheDocument()
  })

  it('closes after keyboard selection and can be reopened without leaving the field', () => {
    const onChange = vi.fn()
    render(<SearchableSelect label="Responsible" value="" options={[{ value: 'alice', label: 'Alice' }, { value: 'bob', label: 'Bob' }]} onChange={onChange} />)

    const input = screen.getByRole('combobox', { name: 'Responsible' })
    fireEvent.focus(input)
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onChange).toHaveBeenCalledWith('alice')
    expect(input).toHaveAttribute('aria-expanded', 'false')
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

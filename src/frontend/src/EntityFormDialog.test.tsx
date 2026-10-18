import { cleanup, createEvent, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { EntityFormDialog } from './EntityFormDialog'

describe('EntityFormDialog', () => {
  afterEach(() => {
    cleanup()
    document.body.style.overflow = ''
  })

  it('focuses the first field, traps Tab in both directions and restores focus on close', async () => {
    const opener = document.createElement('button')
    opener.type = 'button'
    opener.textContent = 'Open form'
    document.body.append(opener)
    opener.focus()
    const onRequestClose = vi.fn()
    const { rerender } = render(
      <EntityFormDialog open title="Edit customer" returnFocus={opener} onRequestClose={onRequestClose}>
        <form>
          <label>Name<input data-dialog-autofocus /></label>
          <button type="submit">Save</button>
        </form>
      </EntityFormDialog>,
    )

    const dialog = screen.getByRole('dialog', { name: 'Edit customer' })
    const input = screen.getByRole('textbox', { name: 'Name' })
    const close = screen.getByRole('button', { name: 'Close form' })
    const save = screen.getByRole('button', { name: 'Save' })
    await waitFor(() => expect(input).toHaveFocus())
    expect(document.body.style.overflow).toBe('hidden')

    save.focus()
    fireEvent.keyDown(dialog, { key: 'Tab' })
    expect(close).toHaveFocus()
    close.focus()
    fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true })
    expect(save).toHaveFocus()

    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(onRequestClose).toHaveBeenCalledTimes(1)

    rerender(
      <EntityFormDialog open={false} title="Edit customer" returnFocus={opener} onRequestClose={onRequestClose}>
        <form />
      </EntityFormDialog>,
    )
    await waitFor(() => expect(opener).toHaveFocus())
    expect(document.body.style.overflow).toBe('')
    opener.remove()
  })

  it('does not close while a mutation is pending', () => {
    const onRequestClose = vi.fn()
    render(
      <EntityFormDialog open title="New contact" isSubmitting onRequestClose={onRequestClose}>
        <form><input data-dialog-autofocus /></form>
      </EntityFormDialog>,
    )

    const dialog = screen.getByRole('dialog', { name: 'New contact' })
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(onRequestClose).not.toHaveBeenCalled()
    expect(screen.getByRole('button', { name: 'Close form' })).toBeDisabled()
  })

  it('does not suppress mouse interaction with controls inside the form', () => {
    render(
      <EntityFormDialog open title="New activity" onRequestClose={vi.fn()}>
        <form><label>Responsible<input aria-label="Responsible" /></label></form>
      </EntityFormDialog>,
    )

    const input = screen.getByRole('textbox', { name: 'Responsible' })
    const mouseDown = createEvent.mouseDown(input)
    fireEvent(input, mouseDown)

    expect(mouseDown.defaultPrevented).toBe(false)
  })
})

import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { DurationInput } from './DurationInput'

describe('DurationInput', () => {
  afterEach(() => cleanup())
  it('converts hours and minutes to one duration value and clears it', () => {
    const onChange = vi.fn()
    const { rerender } = render(<DurationInput valueMinutes={null} onChange={onChange} />)

    fireEvent.change(screen.getByLabelText('Duration hours'), { target: { value: '1' } })
    expect(onChange).toHaveBeenLastCalledWith(60)
    rerender(<DurationInput valueMinutes={60} onChange={onChange} />)
    fireEvent.change(screen.getByLabelText('Duration minutes'), { target: { value: '30' } })
    expect(onChange).toHaveBeenLastCalledWith(90)
    fireEvent.change(screen.getByLabelText('Duration hours'), { target: { value: '' } })
    fireEvent.change(screen.getByLabelText('Duration minutes'), { target: { value: '' } })
    expect(onChange).toHaveBeenLastCalledWith(null)
  })

  it('rejects minutes outside the duration range', () => {
    const onChange = vi.fn()
    render(<DurationInput valueMinutes={null} onChange={onChange} />)
    fireEvent.change(screen.getByLabelText('Duration minutes'), { target: { value: '60' } })
    expect(screen.getByRole('alert')).toHaveTextContent('between 0 and 59')
    expect(onChange).not.toHaveBeenCalled()
  })
})

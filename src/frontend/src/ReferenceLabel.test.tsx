import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { ReferenceLabel, referenceOption } from './ReferenceLabel'

afterEach(() => cleanup())

describe('ReferenceLabel', () => {
  it('uses a stable loading label and never renders the opaque identifier', () => {
    const id = '00000000-0000-0000-0000-000000000901'
    const { rerender } = render(<ReferenceLabel loading loadingLabel="Loading customer…" unavailableLabel="Unavailable customer" />)

    expect(screen.getByText('Loading customer…')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(id)

    rerender(<ReferenceLabel label="Acme" loadingLabel="Loading customer…" unavailableLabel="Unavailable customer" />)
    expect(screen.getByText('Acme')).toBeInTheDocument()
    expect(document.body).not.toHaveTextContent(id)
  })

  it('provides neutral selected options after a missing reference without changing its value', () => {
    const id = '00000000-0000-0000-0000-000000000902'

    expect(referenceOption(id, undefined, true, 'Loading activity…', 'Unavailable activity')).toEqual({ value: id, label: 'Loading activity…' })
    expect(referenceOption(id, undefined, false, 'Loading activity…', 'Unavailable activity')).toEqual({ value: id, label: 'Unavailable activity' })
    expect(referenceOption('', undefined, false, 'Loading activity…', 'Unavailable activity')).toBeUndefined()
  })
})

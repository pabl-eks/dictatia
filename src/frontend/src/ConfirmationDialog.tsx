import { type KeyboardEvent, type ReactNode, useEffect, useId, useRef } from 'react'

export type ConfirmationDialogConfig = {
  title: string
  description: ReactNode
  confirmLabel: string
  confirmClassName?: string
  busyLabel?: string
  returnFocus?: HTMLElement | null
}

export function ConfirmationDialog({
  title,
  description,
  confirmLabel,
  confirmClassName,
  busyLabel,
  returnFocus,
  error,
  isSubmitting,
  onCancel,
  onConfirm,
}: ConfirmationDialogConfig & {
  error?: string | null
  isSubmitting?: boolean
  onCancel: () => void
  onConfirm: () => void
}) {
  const cancelButtonRef = useRef<HTMLButtonElement>(null)
  const returnFocusRef = useRef<HTMLElement | null>(null)
  const titleId = useId()
  const descriptionId = useId()

  useEffect(() => {
    returnFocusRef.current = returnFocus ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null)
    cancelButtonRef.current?.focus()
    return () => {
      const restoreFocus = () => {
        if (document.querySelector('.confirmation-dialog')) return
        const target = returnFocusRef.current
        if (target?.isConnected && !target.matches(':disabled')) {
          target.focus()
          return
        }
        document.querySelector<HTMLElement>('main.app-content')?.focus()
      }
      window.setTimeout(restoreFocus)
    }
  }, [])

  const handleKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape') {
      event.preventDefault()
      onCancel()
      return
    }
    if (event.key !== 'Tab') return
    const buttons = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>('button:not([disabled])'))
    if (buttons.length === 0) return
    const first = buttons[0]
    const last = buttons[buttons.length - 1]
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault()
      last.focus()
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault()
      first.focus()
    }
  }

  return <div className="confirmation-dialog-overlay">
    <div className="confirmation-dialog" role="dialog" aria-modal="true" aria-labelledby={titleId} aria-describedby={descriptionId} onKeyDown={handleKeyDown}>
      <h2 id={titleId}>{title}</h2>
      <div id={descriptionId} className="confirmation-dialog-description">{description}</div>
      {error && <p role="alert" className="feedback error-feedback">{error}</p>}
      <div className="confirmation-dialog-actions">
        <button ref={cancelButtonRef} type="button" className="secondary-button" disabled={isSubmitting} onClick={onCancel}>Cancel</button>
        <button type="button" className={confirmClassName} disabled={isSubmitting} onClick={onConfirm}>{isSubmitting ? busyLabel ?? 'Working…' : confirmLabel}</button>
      </div>
    </div>
  </div>
}

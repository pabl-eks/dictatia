import { KeyboardEvent, ReactNode, useEffect, useId, useRef } from 'react'
import { useLocalization } from './localization'

type EntityFormDialogProps = {
  open: boolean
  title: string
  description?: string
  size?: 'sm' | 'md' | 'lg'
  className?: string
  isSubmitting?: boolean
  returnFocus?: HTMLElement | null
  children: ReactNode
  footer?: ReactNode
  onRequestClose: () => void
}

const focusableSelector = [
  'a[href]',
  'button:not([disabled])',
  'input:not([disabled])',
  'select:not([disabled])',
  'textarea:not([disabled])',
  '[tabindex]:not([tabindex="-1"])',
].join(',')

export function EntityFormDialog({
  open,
  title,
  description,
  size = 'md',
  className,
  isSubmitting = false,
  returnFocus,
  children,
  footer,
  onRequestClose,
}: EntityFormDialogProps) {
  const { phrase } = useLocalization()
  const dialogRef = useRef<HTMLDivElement>(null)
  const returnFocusRef = useRef<HTMLElement | null>(null)
  const onRequestCloseRef = useRef(onRequestClose)
  const titleId = useId()
  const descriptionId = useId()

  onRequestCloseRef.current = onRequestClose

  useEffect(() => {
    if (!open) return
    returnFocusRef.current = returnFocus ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null)
    const previousOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    const focusInitialControl = () => {
      // A confirmation dialog may be opened asynchronously while the entity
      // form remains mounted. It owns focus whenever it is present.
      if (document.querySelector('.confirmation-dialog')) return
      const dialog = dialogRef.current
      if (!dialog) return
      const preferred = dialog.querySelector<HTMLElement>('[data-dialog-autofocus]')
      const first = preferred ?? dialog.querySelector<HTMLElement>(focusableSelector)
      first?.focus()
    }
    const timer = window.setTimeout(focusInitialControl, 0)
    return () => {
      window.clearTimeout(timer)
      document.body.style.overflow = previousOverflow
      window.setTimeout(() => {
        const target = returnFocusRef.current
        if (target?.isConnected && !target.matches(':disabled')) {
          target.focus()
          return
        }
        if (!target) document.querySelector<HTMLElement>('main.app-content')?.focus()
      })
    }
  }, [open, returnFocus])

  if (!open) return null

  const handleKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape') {
      event.preventDefault()
      if (!isSubmitting) onRequestCloseRef.current()
      return
    }
    if (event.key !== 'Tab') return
    const dialog = event.currentTarget
    const focusable = Array.from(dialog.querySelectorAll<HTMLElement>(focusableSelector))
    if (focusable.length === 0) return
    const first = focusable[0]
    const last = focusable[focusable.length - 1]
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault()
      last.focus()
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault()
      first.focus()
    }
  }

  return <div className="entity-form-dialog-overlay" onMouseDown={event => {
    // Only suppress the backdrop interaction. Let pointer events originating
    // inside the form reach native controls so a mouse click can focus them.
    if (event.target === event.currentTarget) {
      event.preventDefault()
      event.stopPropagation()
    }
  }}>
    <div
      ref={dialogRef}
      className={`entity-form-dialog entity-form-dialog-${size}${className ? ` ${className}` : ''}`}
      role="dialog"
      aria-modal="true"
      aria-labelledby={titleId}
      aria-describedby={description ? descriptionId : undefined}
      onKeyDown={handleKeyDown}
    >
      <header className="entity-form-dialog-header">
        <div>
          <h2 id={titleId}>{title}</h2>
          {description && <p id={descriptionId}>{description}</p>}
        </div>
        <button type="button" className="entity-form-dialog-close" aria-label={phrase('Close form')} disabled={isSubmitting} onClick={onRequestClose}>×</button>
      </header>
      <div className="entity-form-dialog-body">{children}</div>
      {footer && <footer className="entity-form-dialog-footer">{footer}</footer>}
    </div>
  </div>
}

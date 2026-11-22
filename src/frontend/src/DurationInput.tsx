import { useEffect, useState } from 'react'
import { useLocalization } from './localization'

type DurationInputProps = {
  valueMinutes: number | null
  onChange: (valueMinutes: number | null) => void
  disabled?: boolean
}

function parts(valueMinutes: number | null) {
  if (valueMinutes === null) return { hours: '', minutes: '' }
  return { hours: String(Math.floor(valueMinutes / 60)), minutes: String(valueMinutes % 60) }
}

/** A bounded, reusable duration editor. The API continues to use UTC instants. */
export function DurationInput({ valueMinutes, onChange, disabled = false }: DurationInputProps) {
  const { t, phrase } = useLocalization()
  const initial = parts(valueMinutes)
  const [hours, setHours] = useState(initial.hours)
  const [minutes, setMinutes] = useState(initial.minutes)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    const next = parts(valueMinutes)
    setHours(next.hours)
    setMinutes(next.minutes)
  }, [valueMinutes])

  const change = (nextHours: string, nextMinutes: string) => {
    setHours(nextHours)
    setMinutes(nextMinutes)
    if (!nextHours && !nextMinutes) {
      setError(null)
      onChange(null)
      return
    }
    const parsedHours = nextHours === '' ? 0 : Number(nextHours)
    const parsedMinutes = nextMinutes === '' ? 0 : Number(nextMinutes)
    if (!Number.isInteger(parsedHours) || parsedHours < 0 || !Number.isInteger(parsedMinutes) || parsedMinutes < 0 || parsedMinutes > 59) {
      setError(t('activity.durationInvalid'))
      return
    }
    setError(null)
    onChange(parsedHours * 60 + parsedMinutes)
  }

  return <fieldset className="duration-input" disabled={disabled}>
    <legend>{phrase('Duration (optional)')}</legend>
    <div className="duration-input-fields">
      <label>{phrase('Hours')}<input aria-label={phrase('Duration hours')} type="number" min="0" step="1" inputMode="numeric" value={hours} onChange={event => change(event.target.value, minutes)} /></label>
      <label>{phrase('Minutes')}<input aria-label={phrase('Duration minutes')} type="number" min="0" max="59" step="1" inputMode="numeric" value={minutes} onChange={event => change(hours, event.target.value)} /></label>
    </div>
    {error && <p role="alert" className="field-error">{error}</p>}
  </fieldset>
}

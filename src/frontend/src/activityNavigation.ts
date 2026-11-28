export type ActivityReference = {
  customerId: string
  activityId: string
}

export type ActivityCreationSeed = {
  localDate: string
  localTime?: string
  startAtUtc?: string
}

export type ActivityRouteState = {
  customerFilterId?: string
  activity: ActivityReference | null
  creation: ActivityCreationSeed | null
  error: string | null
}

const UUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
export const isRecordId = (value: string) => UUID_PATTERN.test(value)
const LOCAL_DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/
const LOCAL_TIME_PATTERN = /^(?:[01]\d|2[0-3]):[0-5]\d$/

function isValidLocalDate(value: string) {
  if (!LOCAL_DATE_PATTERN.test(value)) return false
  const date = new Date(value + 'T00:00:00.000Z')
  return !Number.isNaN(date.getTime()) && date.toISOString().slice(0, 10) === value
}

export function parseActivityRoute(search: string): ActivityRouteState {
  const query = new URLSearchParams(search.startsWith('?') ? search.slice(1) : search)
  const customerId = query.get('customerId') ?? undefined
  const activityId = query.get('activityId')
  const localDate = query.get('newActivityDate')
  const localTime = query.get('newActivityTime') ?? undefined
  const startAtUtc = query.get('newActivityStartsAtUtc') ?? undefined

  if (activityId !== null) {
    if (!customerId || !isRecordId(customerId) || !isRecordId(activityId)) {
      return { customerFilterId: customerId, activity: null, creation: null, error: 'This Activity link is invalid. Open the Activity again from its Customer, Calendar or Map.' }
    }
    if (localDate !== null || localTime !== undefined || startAtUtc !== undefined) {
      return { customerFilterId: customerId, activity: null, creation: null, error: 'This Activity link contains conflicting navigation options.' }
    }
    return { customerFilterId: customerId, activity: { customerId, activityId }, creation: null, error: null }
  }

  if ((localTime !== undefined || startAtUtc !== undefined) && localDate === null) {
    return { customerFilterId: customerId, activity: null, creation: null, error: 'A start time requires a selected local date.' }
  }
  if (localDate !== null) {
    if (!isValidLocalDate(localDate) || (localTime !== undefined && !LOCAL_TIME_PATTERN.test(localTime))) {
      return { customerFilterId: customerId, activity: null, creation: null, error: 'The selected Activity date or time is invalid.' }
    }
    if (startAtUtc !== undefined) {
      const instant = new Date(startAtUtc)
      const isCanonicalUtc = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/.test(startAtUtc) &&
        !Number.isNaN(instant.getTime()) && instant.toISOString() === startAtUtc
      const localDateFromInstant = [instant.getFullYear(), String(instant.getMonth() + 1).padStart(2, '0'), String(instant.getDate()).padStart(2, '0')].join('-')
      const localTimeFromInstant = String(instant.getHours()).padStart(2, '0') + ':' + String(instant.getMinutes()).padStart(2, '0')
      if (!isCanonicalUtc || !localTime || localDateFromInstant !== localDate || localTimeFromInstant !== localTime) {
        return { customerFilterId: customerId, activity: null, creation: null, error: 'The selected Activity start instant does not match its local date and time.' }
      }
    }
    return { customerFilterId: customerId, activity: null, creation: { localDate, localTime, startAtUtc }, error: null }
  }

  return { customerFilterId: customerId, activity: null, creation: null, error: null }
}

export function activityDetailPath(customerId: string, activityId: string) {
  const query = new URLSearchParams({ customerId, activityId })
  return '/activities?' + query.toString()
}

export function activityCreationPath(localDate: string, localTime?: string, startAtUtc?: string) {
  const query = new URLSearchParams({ newActivityDate: localDate })
  if (localTime) query.set('newActivityTime', localTime)
  if (startAtUtc) query.set('newActivityStartsAtUtc', startAtUtc)
  return '/activities?' + query.toString()
}

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { SearchableSelect, type SearchableSelectOption } from './SearchableSelect'
import { MapCanvas } from './MapCanvas'
import type { CoordinatePair } from './CoordinateEditor'
import './MapWorkspace.css'
import { useLocalization, type TranslationKey } from './localization'

export type MapViewport = { west: number; south: number; east: number; north: number }
export type MapCoordinateBounds = { southWest: CoordinatePair; northEast: CoordinatePair }
export type MapCustomerAddressItem = { addressId: string; customerId: string; legalName: string; tradeName: string | null; coordinates: CoordinatePair }
export type MapVisitItem = { activityId: string; customerId: string; customerLegalName: string; title: string; status: 'PLANNED' | 'COMPLETED' | 'CANCELLED'; startsAtUtc: string; coordinates: CoordinatePair }
export type MapMarker = ({ kind: 'customer' } & MapCustomerAddressItem) | ({ kind: 'visit' } & MapVisitItem)
type MapLayer = 'customers' | 'visits'
type MapResponse<T> = { items: T[]; nextCursor: string | null; hasMore: boolean }
type PageState<T> = { items: T[]; nextCursor: string | null; hasMore: boolean; loading: boolean; error: TranslationKey | null }
type CustomerSearchResult = { id: string; legalName: string; tradeName: string | null }
type GroupSearchResult = { id: string; name: string }

type MapWorkspaceProps = {
  tileLayerUrl: string | null
  tileAttribution: string | null
  onOpenActivity: (customerId: string, activityId: string) => void
  onOpenCustomer: (customerId: string) => void
}

const PAGE_SIZE = 100
const emptyPage = <T,>(): PageState<T> => ({ items: [], nextCursor: null, hasMore: false, loading: false, error: null })

class MapRequestError extends Error {
  constructor(readonly key: TranslationKey) { super(key) }
}

export function MapWorkspace({ tileLayerUrl, tileAttribution, onOpenActivity, onOpenCustomer }: MapWorkspaceProps) {
  const { t, phrase, formatDate, formatNumber } = useLocalization()
  const [layer, setLayer] = useState<MapLayer>('customers')
  const [viewport, setViewport] = useState<MapViewport>({ west: -180, south: -85, east: 180, north: 85 })
  const [customerPage, setCustomerPage] = useState<PageState<MapCustomerAddressItem>>(emptyPage)
  const [visitPage, setVisitPage] = useState<PageState<MapVisitItem>>(emptyPage)
  const [customerId, setCustomerId] = useState('')
  const [customerSelectedOption, setCustomerSelectedOption] = useState<SearchableSelectOption | undefined>()
  const [groupId, setGroupId] = useState('')
  const [groupSelectedOption, setGroupSelectedOption] = useState<SearchableSelectOption | undefined>()
  const [activeFilter, setActiveFilter] = useState('true')
  const [customerExtent, setCustomerExtent] = useState<MapCoordinateBounds | null>(null)
  const [customerFitVersion, setCustomerFitVersion] = useState(0)
  const [fromDate, setFromDate] = useState(() => localDateDaysAgo(30))
  const [toDate, setToDate] = useState(() => localDateDaysAgo(0))
  const [customerSearchOptions, setCustomerSearchOptions] = useState<SearchableSelectOption[]>([])
  const [groupSearchOptions, setGroupSearchOptions] = useState<SearchableSelectOption[]>([])
  const [customerSearching, setCustomerSearching] = useState(false)
  const [groupSearching, setGroupSearching] = useState(false)
  const requestController = useRef<AbortController | null>(null)
  const previousFilterKey = useRef<string | null>(null)
  const extentController = useRef<AbortController | null>(null)

  const onBoundsChange = useCallback((nextViewport: MapViewport) => {
    setViewport(current => sameViewport(current, nextViewport) ? current : nextViewport)
  }, [])

  const dateRange = useMemo(() => localDateRange(fromDate, toDate), [fromDate, toDate])
  const filterKey = layer === 'customers'
    ? `customers|${customerId}|${groupId}|${activeFilter}`
    : `visits|${customerId}|${groupId}|${dateRange.fromUtc}|${dateRange.toUtc}`
  const page = layer === 'customers' ? customerPage : visitPage
  const markers = useMemo<MapMarker[]>(() => layer === 'customers'
    ? customerPage.items.map(item => ({ kind: 'customer', ...item }))
    : visitPage.items.map(item => ({ kind: 'visit', ...item })), [layer, customerPage.items, visitPage.items])

  useEffect(() => {
    extentController.current?.abort()
    if (layer !== 'customers') return

    const controller = new AbortController()
    extentController.current = controller
    const query = new URLSearchParams()
    if (customerId) query.set('customerId', customerId)
    if (groupId) query.set('commercialGroupId', groupId)
    if (activeFilter) query.set('isActive', activeFilter)

    void Promise.resolve().then(() => fetch(`/api/v1/maps/customers/extent?${query}`, {
      credentials: 'include', cache: 'no-store', signal: controller.signal,
    })).then(async response => {
      if (!response.ok) throw new MapRequestError('maps.recordsFailed')
      return await response.json() as { bounds: MapCoordinateBounds | null }
    }).then(result => {
      if (controller.signal.aborted) return
      setCustomerExtent(result.bounds)
      setCustomerFitVersion(version => version + 1)
    }).catch(() => {
      if (controller.signal.aborted) return
      setCustomerExtent(null)
      setCustomerFitVersion(version => version + 1)
    })

    return () => controller.abort()
  }, [layer, customerId, groupId, activeFilter])

  useEffect(() => {
    requestController.current?.abort()
    const controller = new AbortController()
    requestController.current = controller
    const currentLayer = layer
    const filtersChanged = previousFilterKey.current !== filterKey
    previousFilterKey.current = filterKey
    if (currentLayer === 'customers') setCustomerPage(current => filtersChanged
      ? { ...emptyPage<MapCustomerAddressItem>(), loading: true }
      : { ...current, nextCursor: null, hasMore: false, loading: true, error: null })
    else setVisitPage(current => filtersChanged
      ? { ...emptyPage<MapVisitItem>(), loading: true, error: dateRange.error }
      : { ...current, nextCursor: null, hasMore: false, loading: true, error: dateRange.error })
    if (currentLayer === 'visits' && dateRange.error) {
      setVisitPage({ ...emptyPage<MapVisitItem>(), error: dateRange.error })
      return () => controller.abort()
    }

    const query = new URLSearchParams({
      west: String(viewport.west), south: String(viewport.south), east: String(viewport.east), north: String(viewport.north),
      limit: String(PAGE_SIZE),
    })
    if (customerId) query.set('customerId', customerId)
    if (groupId) query.set('commercialGroupId', groupId)

    const path = currentLayer === 'customers'
      ? (() => { if (activeFilter) query.set('isActive', activeFilter); return `/api/v1/maps/customers?${query}` })()
      : (() => { query.set('fromUtc', dateRange.fromUtc); query.set('toUtc', dateRange.toUtc); return `/api/v1/maps/visits?${query}` })()

    void fetchMapPage<MapCustomerAddressItem | MapVisitItem>(path, controller.signal).then(result => {
      if (controller.signal.aborted) return
      if (currentLayer === 'customers') setCustomerPage({ ...result, loading: false, error: null } as PageState<MapCustomerAddressItem>)
      else setVisitPage({ ...result, loading: false, error: null } as PageState<MapVisitItem>)
    }).catch(error => {
      if (controller.signal.aborted) return
      const message = error instanceof MapRequestError ? error.key : 'maps.recordsFailed'
      if (currentLayer === 'customers') setCustomerPage(current => ({ ...current, loading: false, error: message }))
      else setVisitPage(current => ({ ...current, loading: false, error: message }))
    })
    return () => controller.abort()
  }, [layer, viewport, customerId, groupId, activeFilter, dateRange, filterKey])

  const loadMore = async () => {
    if (!page.hasMore || !page.nextCursor || page.loading) return
    const controller = new AbortController()
    requestController.current?.abort()
    requestController.current = controller
    const currentLayer = layer
    const query = new URLSearchParams({
      west: String(viewport.west), south: String(viewport.south), east: String(viewport.east), north: String(viewport.north),
      limit: String(PAGE_SIZE), cursor: page.nextCursor,
    })
    if (customerId) query.set('customerId', customerId)
    if (groupId) query.set('commercialGroupId', groupId)
    const path = currentLayer === 'customers'
      ? (() => { if (activeFilter) query.set('isActive', activeFilter); return `/api/v1/maps/customers?${query}` })()
      : (() => { query.set('fromUtc', dateRange.fromUtc); query.set('toUtc', dateRange.toUtc); return `/api/v1/maps/visits?${query}` })()
    if (currentLayer === 'customers') setCustomerPage(current => ({ ...current, loading: true, error: null }))
    else setVisitPage(current => ({ ...current, loading: true, error: null }))
    try {
      const result = await fetchMapPage<MapCustomerAddressItem | MapVisitItem>(path, controller.signal)
      if (controller.signal.aborted) return
      if (currentLayer === 'customers') setCustomerPage(current => ({ ...result, items: [...current.items, ...(result.items as MapCustomerAddressItem[])], loading: false, error: null }))
      else setVisitPage(current => ({ ...result, items: [...current.items, ...(result.items as MapVisitItem[])], loading: false, error: null }))
    } catch (error) {
      if (controller.signal.aborted) return
      const message = error instanceof MapRequestError ? error.key : 'maps.recordsFailed'
      if (currentLayer === 'customers') setCustomerPage(current => ({ ...current, loading: false, error: message }))
      else setVisitPage(current => ({ ...current, loading: false, error: message }))
    }
  }

  const searchCustomers = useCallback(async (text: string) => {
    if (!text) { setCustomerSearchOptions([]); return }
    setCustomerSearching(true)
    try {
      const response = await fetch(`/api/v1/customers?q=${encodeURIComponent(text)}&page=1&pageSize=25&sort=legalName`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) throw new MapRequestError('maps.customerSearchFailed')
      const result = await response.json() as { items?: CustomerSearchResult[] }
      setCustomerSearchOptions((result.items ?? []).map(item => ({ value: item.id, label: `${item.legalName}${item.tradeName ? ` (${item.tradeName})` : ''}` })))
    } catch { setCustomerSearchOptions([]) }
    finally { setCustomerSearching(false) }
  }, [])

  const searchGroups = useCallback(async (text: string) => {
    setGroupSearching(true)
    try {
      const query = new URLSearchParams({ page: '1', pageSize: '25' })
      if (text) query.set('query', text)
      const response = await fetch(`/api/v1/commercial-groups?${query}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) throw new MapRequestError('maps.groupSearchFailed')
      const result = await response.json() as { items?: GroupSearchResult[] }
      setGroupSearchOptions((result.items ?? []).map(item => ({ value: item.id, label: item.name })))
    } catch { setGroupSearchOptions([]) }
    finally { setGroupSearching(false) }
  }, [])

  useEffect(() => { void searchGroups('') }, [searchGroups])

  const showMore = () => { void loadMore() }
  const recordCount = page.items.length

  return <main className="maps-workspace" aria-labelledby="maps-heading">
    <header className="maps-header">
      <div><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="maps-heading">{t('maps.title')}</h1></div>
      <div className="maps-layer-switch" role="group" aria-label={t('maps.layer')}>
        <button type="button" aria-pressed={layer === 'customers'} onClick={() => setLayer('customers')}>{t('maps.customers')}</button>
        <button type="button" aria-pressed={layer === 'visits'} onClick={() => setLayer('visits')}>{t('maps.visits')}</button>
      </div>
    </header>

    <section className="maps-filters" aria-label={t('maps.filters')}>
      <SearchableSelect label={phrase('Customer')} value={customerId} options={customerSearchOptions}
        selectedOption={customerSelectedOption} onChange={value => {
          setCustomerId(value)
          setCustomerSelectedOption(value ? customerSearchOptions.find(option => option.value === value) : undefined)
        }} onQueryChange={searchCustomers} loading={customerSearching} placeholder={phrase('Search customers')}
        emptyLabel={phrase('Type a customer name to search.')} />
      <SearchableSelect label={phrase('Commercial group')} value={groupId} options={groupSearchOptions}
        selectedOption={groupSelectedOption} onChange={value => {
          setGroupId(value)
          setGroupSelectedOption(value ? groupSearchOptions.find(option => option.value === value) : undefined)
        }} onQueryChange={searchGroups} loading={groupSearching} placeholder={phrase('Search groups')} />
      {layer === 'customers' ? <label>{t('maps.customerState')}
        <select value={activeFilter} onChange={event => setActiveFilter(event.target.value)}>
          <option value="true">{t('common.active')}</option><option value="">{phrase('All')}</option><option value="false">{t('common.inactive')}</option>
        </select>
      </label> : <>
        <label>{t('maps.fromLocalDate')}<input type="date" value={fromDate} onChange={event => setFromDate(event.target.value)} /></label>
        <label>{t('maps.toLocalDate')}<input type="date" value={toDate} onChange={event => setToDate(event.target.value)} /></label>
      </>}
      {(customerId || groupId) && <button type="button" className="link-button maps-clear-filters" onClick={() => {
        setCustomerId(''); setCustomerSelectedOption(undefined); setGroupId(''); setGroupSelectedOption(undefined)
      }}>{t('maps.clearFilters')}</button>}
    </section>

    <MapCanvas tileLayerUrl={tileLayerUrl} tileAttribution={tileAttribution} markers={markers}
      customerExtent={customerExtent} customerFitVersion={customerFitVersion} onBoundsChange={onBoundsChange}
      onOpenActivity={onOpenActivity} onOpenCustomer={onOpenCustomer} />

    <section className="map-record-list" aria-labelledby="map-record-list-heading">
      <header><h2 id="map-record-list-heading">{layer === 'customers' ? t('maps.primaryAddresses') : t('maps.locatedVisits')}</h2>
        <span>{t('maps.viewportCount', { count: recordCount, more: page.hasMore ? '+' : '' })}</span></header>
      {page.loading && <p role="status">{page.items.length > 0 ? t('maps.updatingRecords') : t('maps.loadingRecords')}</p>}
      {page.error && <p role="alert">{t(page.error)}</p>}
      {!page.loading && !page.error && recordCount === 0 && <p>{t('maps.noLocatedRecords')}</p>}
      {layer === 'customers' ? <ul>{customerPage.items.map(address => <li key={address.addressId}>
        <div><strong>{address.legalName}</strong>{address.tradeName && <span> ({address.tradeName})</span>}
          <small>{formatNumber(address.coordinates.latitude, { maximumFractionDigits: 6 })}, {formatNumber(address.coordinates.longitude, { maximumFractionDigits: 6 })}</small></div>
        <button type="button" onClick={() => onOpenCustomer(address.customerId)}>{t('maps.openCustomer')}</button>
      </li>)}</ul> : <ul>{visitPage.items.map(visit => <li key={visit.activityId}>
        <div><strong>{visit.customerLegalName}</strong><span> · {visit.title}</span>
          <small>{formatDate(visit.startsAtUtc, { dateStyle: 'medium', timeStyle: 'short' })} · {t(visit.status === 'PLANNED' ? 'activityStatus.planned' : visit.status === 'COMPLETED' ? 'activityStatus.completed' : 'activityStatus.cancelled')} · {formatNumber(visit.coordinates.latitude, { maximumFractionDigits: 6 })}, {formatNumber(visit.coordinates.longitude, { maximumFractionDigits: 6 })}</small></div>
        <button type="button" onClick={() => onOpenActivity(visit.customerId, visit.activityId)}>{t('maps.openVisit')}</button>
      </li>)}</ul>}
      {page.hasMore && <button type="button" onClick={showMore} disabled={page.loading}>{t('maps.loadingVisibleRecords')}</button>}
    </section>
  </main>
}

async function fetchMapPage<T>(path: string, signal: AbortSignal): Promise<MapResponse<T>> {
  const response = await fetch(path, { credentials: 'include', cache: 'no-store', signal })
  if (!response.ok) {
    const key = response.status === 401 ? 'maps.signInToView'
      : response.status === 403 ? 'maps.permissionDenied'
        : response.status === 429 ? 'maps.rateLimited' : 'maps.recordsFailed'
    throw new MapRequestError(key)
  }
  return await response.json() as MapResponse<T>
}

function localDateDaysAgo(days: number) {
  const date = new Date()
  date.setDate(date.getDate() - days)
  const pad = (value: number) => String(value).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

export function localDateRange(fromDate: string, toDate: string): { fromUtc: string; toUtc: string; error: TranslationKey | null } {
  const fromParts = parseDateParts(fromDate)
  const toParts = parseDateParts(toDate)
  if (!fromParts || !toParts) return { fromUtc: '', toUtc: '', error: 'maps.chooseDateBounds' }
  const from = new Date(fromParts.year, fromParts.month - 1, fromParts.day)
  const to = new Date(toParts.year, toParts.month - 1, toParts.day + 1)
  if (from.getTime() >= to.getTime()) return { fromUtc: '', toUtc: '', error: 'maps.dateOrder' }
  if (to.getTime() - from.getTime() > 93 * 24 * 60 * 60 * 1000) return { fromUtc: '', toUtc: '', error: 'maps.rangeLimit' }
  return { fromUtc: from.toISOString(), toUtc: to.toISOString(), error: null }
}

function parseDateParts(value: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  return match ? { year: Number(match[1]), month: Number(match[2]), day: Number(match[3]) } : null
}

function sameViewport(left: MapViewport, right: MapViewport) {
  return left.west === right.west && left.south === right.south && left.east === right.east && left.north === right.north
}

import { Fragment, FormEvent, KeyboardEvent, ReactNode, Suspense, lazy, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { NavigationIcon, type NavigationIconName } from './icons'
import { ActivityTimelinePage } from './Activities'
import type { CalendarViewState } from './Calendar/CalendarPage'
import { activityCreationPath, activityDetailPath, parseActivityRoute } from './activityNavigation'
import { useMapTileConfiguration } from './mapTileConfiguration'
import { AddressAutocomplete, type AddressSuggestion } from './AddressAutocomplete'
import { CommitmentsWorkspace } from './CommitmentsWorkspace'
import { HomeDashboard } from './HomeDashboard'
import { AssistantQueryPanel } from './AssistantQueryPanel'
import { AssistantQuerySessionProvider, useAssistantQuerySession } from './AssistantQuerySession'
import { isFromAssistant, useSelectedRecordFocus } from './assistantNavigation'
import { PrivateNotesPage } from './PrivateNotes'
import { LoginExperience } from './LoginExperience'
import { ConfirmationDialog, type ConfirmationDialogConfig } from './ConfirmationDialog'
import { EntityFormDialog } from './EntityFormDialog'
import { SearchableSelect } from './SearchableSelect'
import { cacheContextKey, isAccessFailure, queryKey, serverStateCache, ServerQueryError } from './serverStateCache'
import type { CoordinatePair } from './CoordinateEditor'
import { localizedFailureMessage, PageCount, Phrase, LanguageSelector, LocalizationProvider, isSupportedLanguage, useLocalization, type Locale } from './localization'

const CalendarPage = lazy(() => import('./Calendar/CalendarPage').then(module => ({ default: module.CalendarPage })))
const MapWorkspace = lazy(() => import('./MapWorkspace').then(module => ({ default: module.MapWorkspace })))
const CoordinateEditor = lazy(() => import('./CoordinateEditor').then(module => ({ default: module.CoordinateEditor })))

type Screen = 'checking' | 'unavailable' | 'bootstrap' | 'login' | 'invite-request' | 'invite-accept' | 'password-recovery-request' | 'password-recovery-confirm' | 'change-password' | 'authenticated'
type User = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER'; preferredLanguage: Locale | null }
type Problem = { code?: string; title?: string; detail?: string; errors?: Record<string, string[]> }
type Invitation = { id: string; email: string; preferredLanguage: Locale; status: string; createdAtUtc: string; expiresAtUtc: string; lastOtpDeliveryStatus?: string | null; lastInvitationEmailAttemptAtUtc?: string | null; lastInvitationEmailDeliveryStatus?: 'PENDING' | 'SENT' | 'FAILED' | null }
type AdminUser = { id: string; email: string; displayName: string; role: 'ADMIN' | 'MEMBER'; isActive: boolean }
type IntegrationStatus = 'ACTIVE' | 'DEACTIVATED'
type CredentialStatus = 'ACTIVE' | 'EXPIRED' | 'REVOKED'
type Integration = { id: string; identifier: string; name: string; status: IntegrationStatus; createdAtUtc: string; deactivatedAtUtc: string | null }
type IntegrationCredential = { id: string; integrationId: string; keyId: string; name: string; permissions: string[]; status: CredentialStatus; createdAtUtc: string; expiresAtUtc: string; revokedAtUtc: string | null }
type IntegrationSecretResponse = { integration: Integration; credential: IntegrationCredential; secret: string | null; replayed: boolean }
type PagedResponse<T> = { items: T[]; page: number; pageSize: number; totalCount: number }
type CommercialGroup = { id: string; name: string; description: string | null }
type Customer = { id: string; legalName: string; tradeName: string | null; taxIdentifier: string | null; taxCountryCode: string; commercialGroupId: string | null; email: string | null; phone: string | null; website: string | null; notes: string | null; isActive: boolean; addresses: CustomerAddress[] }
type CustomerAddress = { id: string; customerId: string; label: string | null; addressLine1: string | null; addressLine2: string | null; addressLine3: string | null; postalCode: string | null; locality: string | null; province: string | null; countryCode: string; isPrimary: boolean; coordinates?: CoordinatePair | null }
type Contact = { id: string; customerId: string; name: string; role: string | null; email: string | null; phone: string | null; createdAtUtc: string; updatedAtUtc: string; createdByUserId: string | null; createdByIntegrationId: string | null; updatedByUserId: string | null; updatedByIntegrationId: string | null }
type CustomerListItem = Pick<Customer, 'id' | 'legalName' | 'tradeName' | 'taxIdentifier' | 'taxCountryCode' | 'commercialGroupId' | 'email' | 'phone' | 'isActive'> & { updatedAtUtc: string }
type AdminSection = 'users' | 'invitations' | 'integrations' | 'demo-data'
type CustomerTab = 'general' | 'addresses' | 'contacts' | 'activities' | 'commitments'
const ADDRESS_EDITING_REASON = 'Finish editing the address to continue.'
const ADDRESS_EDITING_HELP_ID = 'address-editing-help'
const COMMERCIAL_GROUP_EDITING_REASON = 'Finish editing the commercial group to continue.'
const COMMERCIAL_GROUP_EDITING_TITLE = 'Discard unsaved commercial group changes?'
const COMMERCIAL_GROUP_EDITING_DESCRIPTION = 'Finish editing the commercial group to continue.'
const ACTIVITY_EDITING_REASON = 'Finish the activity operation or discard the activity draft to continue.'
const ACTIVITY_EDITING_TITLE = 'Discard unsaved activity changes?'
const ACTIVITY_EDITING_DESCRIPTION = 'Finish editing the activity to continue.'
const COMMITMENT_EDITING_TITLE = 'Discard unsaved commitment changes?'
const COMMITMENT_EDITING_REASON = 'Finish the commitment operation or discard the commitment draft to continue.'
const COMMITMENT_EDITING_DESCRIPTION = 'Finish editing the commitment to continue.'
const PRIVATE_NOTE_EDITING_TITLE = 'Discard unsaved private note changes?'
const PRIVATE_NOTE_EDITING_REASON = 'Finish editing the private note to continue.'
const PRIVATE_NOTE_EDITING_DESCRIPTION = 'Finish editing the private note to continue.'
const WITHOUT_GROUP_FILTER = '__without_group__'
const DETAIL_PAGE_SIZE = 10

function defaultPathForUser() {
  return '/'
}

function getPathWithoutQuery(path: string) {
  return path.split('?')[0] || '/'
}

function customerIdFromPath(path: string) {
  const match = getPathWithoutQuery(path).match(/^\/customers\/([^/]+)$/)
  return match?.[1] && match[1] !== 'new' ? match[1] : undefined
}

function adminSectionFromPath(path: string): AdminSection | null {
  const section = getPathWithoutQuery(path).match(/^\/admin\/(users|invitations|integrations|demo-data)$/)?.[1]
  return section ? section as AdminSection : null
}

function isHomePath(path: string) {
  return getPathWithoutQuery(path) === '/'
}

function isCustomerPath(path: string) {
  return getPathWithoutQuery(path) === '/customers' || getPathWithoutQuery(path) === '/customers/new' || customerIdFromPath(path) !== undefined
}

function isCommercialGroupsPath(path: string) {
  return getPathWithoutQuery(path) === '/commercial-groups'
}

function isActivitiesPath(path: string) {
  return getPathWithoutQuery(path) === '/activities'
}

function isCalendarPath(path: string) {
  return getPathWithoutQuery(path) === '/calendar'
}

function isMapsPath(path: string) {
  return getPathWithoutQuery(path) === '/maps'
}

function isCommitmentsPath(path: string) {
  return getPathWithoutQuery(path) === '/commitments'
}

function isPrivateNotesPath(path: string) {
  return getPathWithoutQuery(path) === '/private-notes'
}

function authenticatedNotificationContext(path: string) {
  const route = getPathWithoutQuery(path)
  const customerId = customerIdFromPath(path)
  if (customerId) return `customer:${customerId}`
  if (route === '/customers/new') return 'customers:new'
  if (route === '/customers') return 'customers:list'
  if (route === '/activities') return 'activities:global'
  if (route === '/commitments') return 'commitments:workspace'
  if (route === '/private-notes') return 'private-notes:workspace'
  const adminSection = adminSectionFromPath(path)
  if (adminSection) return `admin:${adminSection}`
  return route
}

function withQuery(path: string, params: URLSearchParams) {
  const query = params.toString()
  return query ? `${path}?${query}` : path
}

function parseRetryAfterSeconds(value: string | null) {
  if (value === null || !/^\d+$/.test(value.trim())) return null
  const seconds = Number(value.trim())
  return Number.isSafeInteger(seconds) && seconds > 0 ? seconds : null
}

function formatCountdown(seconds: number) {
  const minutes = Math.floor(seconds / 60).toString().padStart(2, '0')
  const remainingSeconds = (seconds % 60).toString().padStart(2, '0')
  return `${minutes}:${remainingSeconds}`
}

const CREATION_LOCK_REASON = 'Finish or cancel the new record before navigating.'

export default function App() {
  return <LocalizationProvider><DictatiaApplication /></LocalizationProvider>
}

async function savePreferredLanguage(language: Locale): Promise<boolean> {
  const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
  if (!csrfResponse.ok) return false
  const csrf = await csrfResponse.json() as { token: string }
  const response = await fetch('/api/v1/auth/preferred-language', {
    method: 'PUT',
    credentials: 'include',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token },
    body: JSON.stringify({ preferredLanguage: language }),
    cache: 'no-store',
  })
  return response.ok
}

function DictatiaApplication() {
  const { locale, t, formatNumber, getSelectionRevision, reconcileUserPreference } = useLocalization()
  const mapTiles = useMapTileConfiguration()
  const tRef = useRef(t)
  tRef.current = t
  const [screen, setScreen] = useState<Screen>('checking')
  const [statusCode, setStatusCode] = useState<number | null>(null)
  const [user, setUser] = useState<User | null>(null)
  const [invitationEmail, setInvitationEmail] = useState('')
  const [recoveryEmail, setRecoveryEmail] = useState('')
  const [invitations, setInvitations] = useState<Invitation[]>([])
  const [users, setUsers] = useState<AdminUser[]>([])
  const [integrations, setIntegrations] = useState<Integration[]>([])
  const [integrationsLoaded, setIntegrationsLoaded] = useState(false)
  const [integrationPage, setIntegrationPage] = useState(1)
  const [integrationTotalCount, setIntegrationTotalCount] = useState(0)
  const [credentialsByIntegration, setCredentialsByIntegration] = useState<Record<string, IntegrationCredential[]>>({})
  const [credentialPages, setCredentialPages] = useState<Record<string, number>>({})
  const [credentialTotals, setCredentialTotals] = useState<Record<string, number>>({})
  const [secretResponse, setSecretResponse] = useState<IntegrationSecretResponse | null>(null)
  const [showDemoDataPrompt, setShowDemoDataPrompt] = useState(false)
  const [demoDataSeedPending, setDemoDataSeedPending] = useState(false)
  const [demoDataError, setDemoDataError] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [workspaceError, updateWorkspaceError] = useState<string | null>(null)
  const [workspaceMessage, updateWorkspaceMessage] = useState<string | null>(null)
  const [emailSendingMessage, setEmailSendingMessage] = useState<string | null>(null)
  const [locationPath, setLocationPath] = useState(() => window.location.pathname + window.location.search)
  const [mobileNavigationOpen, setMobileNavigationOpen] = useState(false)
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false)
  const [addressEditing, setAddressEditing] = useState(false)
  const [generalEditing, setGeneralEditing] = useState(false)
  const [commercialGroupEditing, setCommercialGroupEditing] = useState(false)
  const [commercialGroupOperationPending, setCommercialGroupOperationPending] = useState(false)
  const [activityEditing, setActivityEditing] = useState(false)
  const [activityOperationPending, setActivityOperationPending] = useState(false)
  const [commitmentEditing, setCommitmentEditing] = useState(false)
  const [commitmentOperationPending, setCommitmentOperationPending] = useState(false)
  const [privateNoteEditing, setPrivateNoteEditing] = useState(false)
  const [privateNoteOperationPending, setPrivateNoteOperationPending] = useState(false)
  const [creationLock, setCreationLock] = useState(false)
  const [pendingNavigation, setPendingNavigation] = useState<{ path: string; replace: boolean; returnFocus: HTMLElement | null } | null>(null)
  const [navigationWarning, setNavigationWarning] = useState<string | null>(null)
  const [loginRetryUntil, setLoginRetryUntil] = useState<number | null>(null)
  const [loginRateLimitError, setLoginRateLimitError] = useState(false)
  const [loginRetryNow, setLoginRetryNow] = useState(() => Date.now())
  const adminLoadStarted = useRef(false)
  const demoDataIdempotencyKey = useRef<string | null>(null)
  const locationPathRef = useRef(locationPath)
  const addressEditingRef = useRef(addressEditing)
  const generalEditingRef = useRef(generalEditing)
  const commercialGroupEditingRef = useRef(commercialGroupEditing)
  const commercialGroupOperationPendingRef = useRef(commercialGroupOperationPending)
  const activityEditingRef = useRef(activityEditing)
  const activityOperationPendingRef = useRef(activityOperationPending)
  const commitmentEditingRef = useRef(commitmentEditing)
  const commitmentOperationPendingRef = useRef(commitmentOperationPending)
  const privateNoteEditingRef = useRef(privateNoteEditing)
  const privateNoteOperationPendingRef = useRef(privateNoteOperationPending)
  const creationLockRef = useRef(creationLock)
  const pendingNavigationRef = useRef<{ path: string; replace: boolean; returnFocus: HTMLElement | null } | null>(null)
  const previousNotificationContext = useRef<string | null>(null)
  const sessionCacheContext = useRef<string | null>(null)
  const workspaceGeneration = useRef(0)
  const emailActionGeneration = useRef(0)
  const calendarCreationOrigin = useRef<{ path: string; view: CalendarViewState } | null>(null)
  const calendarReturnView = useRef<CalendarViewState | undefined>(undefined)
  const workspaceEpoch = workspaceGeneration.current
  const isCurrentWorkspace = () => workspaceGeneration.current === workspaceEpoch && sessionCacheContext.current !== null
  const setWorkspaceError = (value: string | null) => { if (isCurrentWorkspace()) updateWorkspaceError(value) }
  const setWorkspaceMessage = (value: string | null) => { if (isCurrentWorkspace()) updateWorkspaceMessage(value) }


  locationPathRef.current = locationPath
  addressEditingRef.current = addressEditing
  generalEditingRef.current = generalEditing
  commercialGroupEditingRef.current = commercialGroupEditing
  commercialGroupOperationPendingRef.current = commercialGroupOperationPending
  activityEditingRef.current = activityEditing
  activityOperationPendingRef.current = activityOperationPending
  commitmentEditingRef.current = commitmentEditing
  commitmentOperationPendingRef.current = commitmentOperationPending
  privateNoteEditingRef.current = privateNoteEditing
  privateNoteOperationPendingRef.current = privateNoteOperationPending
  creationLockRef.current = creationLock

  const setCreationLockImmediate = useCallback((locked: boolean) => {
    creationLockRef.current = locked
    setCreationLock(locked)
  }, [])

  const loginRetryAfterSeconds = loginRetryUntil === null
    ? 0
    : Math.max(0, Math.ceil((loginRetryUntil - loginRetryNow) / 1_000))

  const notificationContext = screen === 'authenticated' ? authenticatedNotificationContext(locationPath) : null
  const localizedNavigationWarning = navigationWarning === CREATION_LOCK_REASON ? t('navigation.creationLock')
    : navigationWarning === ADDRESS_EDITING_REASON ? t('navigation.addressEdit')
    : navigationWarning === ACTIVITY_EDITING_REASON ? t('navigation.activityEdit')
    : navigationWarning === COMMITMENT_EDITING_REASON ? t('navigation.commitmentEdit')
    : navigationWarning === PRIVATE_NOTE_EDITING_REASON ? t('navigation.privateNoteEdit')
    : navigationWarning === COMMERCIAL_GROUP_EDITING_REASON ? t('navigation.groupEdit')
    : navigationWarning

  useEffect(() => {
    if (notificationContext !== null && previousNotificationContext.current !== null && previousNotificationContext.current !== notificationContext) {
      updateWorkspaceMessage(null)
      updateWorkspaceError(null)
    }
    if (notificationContext !== null) previousNotificationContext.current = notificationContext
  }, [notificationContext])

  useEffect(() => {
    if (!isCalendarPath(locationPath)) calendarReturnView.current = undefined
  }, [locationPath])

  const navigate = useCallback((path: string, replace = false) => {
    const previousPath = locationPathRef.current
    if (getPathWithoutQuery(path) === getPathWithoutQuery(previousPath) &&
        customerIdFromPath(path) && isFromAssistant(previousPath) && !isFromAssistant(path)) {
      path += (path.includes('?') ? '&' : '?') + 'from=assistant'
    }
    if (replace) window.history.replaceState({}, '', path)
    else window.history.pushState({}, '', path)
    setLocationPath(path)
    setMobileNavigationOpen(false)
  }, [])

  const resetWorkspaceFeedback = useCallback(() => {
    workspaceGeneration.current += 1
    emailActionGeneration.current += 1
    previousNotificationContext.current = null
    calendarCreationOrigin.current = null
    calendarReturnView.current = undefined
    adminLoadStarted.current = false
    demoDataIdempotencyKey.current = null
    updateWorkspaceMessage(null)
    updateWorkspaceError(null)
    setEmailSendingMessage(null)
    setSecretResponse(null)
    setShowDemoDataPrompt(false)
    setDemoDataSeedPending(false)
    setDemoDataError(null)
    setNavigationWarning(null)
    pendingNavigationRef.current = null
    setPendingNavigation(null)
    setInvitations([])
    setUsers([])
    setIntegrations([])
    setIntegrationsLoaded(false)
    setIntegrationPage(1)
    setIntegrationTotalCount(0)
    setCredentialsByIntegration({})
    setCredentialPages({})
    setCredentialTotals({})
  }, [])

  const expireAuthenticatedSession = useCallback(() => {
    if (sessionCacheContext.current === null) return
    resetWorkspaceFeedback()
    serverStateCache.clear()
    sessionCacheContext.current = null
    setError(null)
    setMessage(null)
    setUser(null)
    setScreen('login')
    navigate('/', true)
  }, [navigate, resetWorkspaceFeedback])

  const guardedNavigate = useCallback((path: string, replace = false): boolean => {
    if (creationLockRef.current) {
      setNavigationWarning(CREATION_LOCK_REASON)
      return false
    }
    if (addressEditingRef.current) {
      setNavigationWarning(ADDRESS_EDITING_REASON)
      return false
    }
    if (commercialGroupOperationPendingRef.current) {
      setNavigationWarning(COMMERCIAL_GROUP_EDITING_REASON)
      return false
    }
    if (commercialGroupEditingRef.current) {
      if (pendingNavigationRef.current) return false
      const activeElement = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const next = { path, replace, returnFocus: activeElement }
      pendingNavigationRef.current = next
      setPendingNavigation(next)
      return false
    }
    if (activityOperationPendingRef.current) {
      setNavigationWarning(ACTIVITY_EDITING_REASON)
      return false
    }
    if (commitmentOperationPendingRef.current) {
      setNavigationWarning(COMMITMENT_EDITING_REASON)
      return false
    }
    if (privateNoteOperationPendingRef.current) {
      setNavigationWarning(PRIVATE_NOTE_EDITING_REASON)
      return false
    }
    if (privateNoteEditingRef.current) {
      if (pendingNavigationRef.current) return false
      const activeElement = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const next = { path, replace, returnFocus: activeElement }
      pendingNavigationRef.current = next
      setPendingNavigation(next)
      return false
    }
    if (commitmentEditingRef.current) {
      if (pendingNavigationRef.current) return false
      const activeElement = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const next = { path, replace, returnFocus: activeElement }
      pendingNavigationRef.current = next
      setPendingNavigation(next)
      return false
    }
    if (activityEditingRef.current) {
      if (pendingNavigationRef.current) return false
      const activeElement = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const next = { path, replace, returnFocus: activeElement }
      pendingNavigationRef.current = next
      setPendingNavigation(next)
      return false
    }
    if (generalEditingRef.current) {
      if (pendingNavigationRef.current) return false
      const activeElement = document.activeElement instanceof HTMLElement ? document.activeElement : null
      const returnFocus = activeElement?.getAttribute('role') === 'tab'
        ? document.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]') ?? activeElement
        : activeElement
      const next = { path, replace, returnFocus }
      pendingNavigationRef.current = next
      setPendingNavigation(next)
      return false
    }
    navigate(path, replace)
    return true
  }, [navigate, pendingNavigation])

  const enterAuthenticatedSession = useCallback((nextUser: User, resetCustomerDetail = false, revisionAtRequest = getSelectionRevision()) => {
    const languageDecision = reconcileUserPreference(nextUser.preferredLanguage, revisionAtRequest)
    const localizedUser = { ...nextUser, preferredLanguage: languageDecision.locale }
    const nextContext = cacheContextKey(localizedUser.id, localizedUser.role)
    if (sessionCacheContext.current !== nextContext) serverStateCache.clear()
    resetWorkspaceFeedback()
    const generation = workspaceGeneration.current
    sessionCacheContext.current = nextContext
    setMessage(null)
    setError(null)
    if (resetCustomerDetail && customerIdFromPath(window.location.pathname + window.location.search) !== undefined) navigate('/customers', true)
    setUser(localizedUser)
    setScreen('authenticated')
    if (languageDecision.shouldPersist && Object.prototype.hasOwnProperty.call(nextUser, 'preferredLanguage')) {
      const warn = () => {
        if (workspaceGeneration.current === generation) updateWorkspaceMessage(tRef.current('language.saveFailed'))
      }
      void savePreferredLanguage(languageDecision.locale).then(saved => { if (!saved) warn() }).catch(warn)
    }
  }, [getSelectionRevision, navigate, reconcileUserPreference, resetWorkspaceFeedback])

  const onAuthenticatedLanguageChange = useCallback((language: Locale) => {
    const generation = workspaceGeneration.current
    const warn = () => {
      if (workspaceGeneration.current === generation) updateWorkspaceMessage(tRef.current('language.saveFailed'))
    }
    updateWorkspaceMessage(null)
    void savePreferredLanguage(language).then(saved => {
      if (workspaceGeneration.current !== generation) return
      if (!saved) warn()
      else setUser(current => current ? { ...current, preferredLanguage: language } : current)
    }).catch(warn)
  }, [])

  useEffect(() => {
    const handlePopState = () => {
      const nextPath = window.location.pathname + window.location.search
      if (creationLockRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(CREATION_LOCK_REASON)
        return
      }
      if (addressEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(ADDRESS_EDITING_REASON)
        return
      }
      if (commercialGroupOperationPendingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(COMMERCIAL_GROUP_EDITING_REASON)
        return
      }
      if (commercialGroupEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        if (!pendingNavigationRef.current) {
          const next = { path: nextPath, replace: false, returnFocus: null }
          pendingNavigationRef.current = next
          setPendingNavigation(next)
        }
        return
      }
      if (activityOperationPendingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(ACTIVITY_EDITING_REASON)
        return
      }
      if (commitmentOperationPendingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(COMMITMENT_EDITING_REASON)
        return
      }
      if (privateNoteOperationPendingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        setNavigationWarning(PRIVATE_NOTE_EDITING_REASON)
        return
      }
      if (privateNoteEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        if (!pendingNavigationRef.current) {
          const next = { path: nextPath, replace: false, returnFocus: null }
          pendingNavigationRef.current = next
          setPendingNavigation(next)
        }
        return
      }
      if (commitmentEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        if (!pendingNavigationRef.current) {
          const next = { path: nextPath, replace: false, returnFocus: null }
          pendingNavigationRef.current = next
          setPendingNavigation(next)
        }
        return
      }
      if (activityEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        if (!pendingNavigationRef.current) {
          const next = { path: nextPath, replace: false, returnFocus: null }
          pendingNavigationRef.current = next
          setPendingNavigation(next)
        }
        return
      }
      if (generalEditingRef.current) {
        window.history.pushState({}, '', locationPathRef.current)
        if (!pendingNavigationRef.current) {
          const next = { path: nextPath, replace: false, returnFocus: null }
          pendingNavigationRef.current = next
          setPendingNavigation(next)
        }
        return
      }
      setLocationPath(nextPath)
    }
    window.addEventListener('popstate', handlePopState)
    return () => window.removeEventListener('popstate', handlePopState)
  }, [])

  useEffect(() => {
    if (!addressEditing && !generalEditing && !commercialGroupEditing && !commercialGroupOperationPending && !activityEditing && !activityOperationPending && !commitmentEditing && !commitmentOperationPending && !privateNoteEditing && !privateNoteOperationPending && !creationLock) {
      setNavigationWarning(null)
      return
    }
    const handleBeforeUnload = (event: BeforeUnloadEvent) => {
      event.preventDefault()
      event.returnValue = ''
    }
    window.addEventListener('beforeunload', handleBeforeUnload)
    return () => window.removeEventListener('beforeunload', handleBeforeUnload)
  }, [addressEditing, generalEditing, commercialGroupEditing, commercialGroupOperationPending, activityEditing, commitmentEditing, commitmentOperationPending, privateNoteEditing, privateNoteOperationPending, creationLock])

  const confirmPendingNavigation = useCallback(() => {
    const next = pendingNavigation
    if (!next) return
    pendingNavigationRef.current = null
    setPendingNavigation(null)
    setGeneralEditing(false)
    setCommercialGroupEditing(false)
    setActivityEditing(false)
    setCommitmentEditing(false)
    setPrivateNoteEditing(false)
    navigate(next.path, next.replace)
  }, [navigate, pendingNavigation])

  useEffect(() => {
    if (loginRetryUntil === null) return
    const updateNow = () => setLoginRetryNow(Date.now())
    updateNow()
    const timer = window.setInterval(updateNow, 1_000)
    return () => window.clearInterval(timer)
  }, [loginRetryUntil])

  useEffect(() => {
    if (loginRetryUntil !== null && loginRetryAfterSeconds <= 0) {
      setLoginRetryUntil(null)
      if (loginRateLimitError) {
        setError(null)
        setLoginRateLimitError(false)
      }
    }
  }, [loginRateLimitError, loginRetryAfterSeconds, loginRetryUntil])

  const runEmailAction = async (label: string, action: () => Promise<Response>) => {
    const generation = ++emailActionGeneration.current
    setEmailSendingMessage(label)
    try { return await action() } finally {
      if (emailActionGeneration.current === generation) setEmailSendingMessage(null)
    }
  }

  const initialize = useCallback(async () => {
    const preferenceRevision = getSelectionRevision()
    setScreen('checking')
    setError(null)
    try {
      const statusResponse = await fetch('/api/v1/auth/bootstrap/status', { credentials: 'include' })
      setStatusCode(statusResponse.status)
      if (!statusResponse.ok) { setScreen('unavailable'); return }
      const status = await statusResponse.json() as { available: boolean }
      if (status.available) { setScreen('bootstrap'); return }
      const meResponse = await fetch('/api/v1/auth/me', { credentials: 'include' })
      if (meResponse.ok) {
        enterAuthenticatedSession(await meResponse.json() as User, false, preferenceRevision)
      } else {
        const query = new URLSearchParams(window.location.search)
        if (query.get('flow') === 'invitation-registration') {
          const fragment = new URLSearchParams(window.location.hash.replace(/^#/, ''))
          setInvitationEmail(fragment.get('email') ?? '')
          setScreen('invite-request')
        } else {
          setScreen('login')
        }
      }
    } catch {
      setStatusCode(null)
      setScreen('unavailable')
    }
  }, [enterAuthenticatedSession, getSelectionRevision])

  useEffect(() => { void initialize() }, [initialize])

  useEffect(() => {
    if (screen !== 'authenticated' || !user) return
    const path = getPathWithoutQuery(locationPath)
    if (user.role !== 'ADMIN' && adminSectionFromPath(locationPath) !== null) {
      navigate('/customers', true)
      return
    }
    if (path === '/' && window.location.pathname !== '/') return
    if (path !== '/' && (!isCustomerPath(locationPath) && !isActivitiesPath(locationPath) && !isCalendarPath(locationPath) && !isMapsPath(locationPath) && !isCommitmentsPath(locationPath) && !isCommercialGroupsPath(locationPath) && !isPrivateNotesPath(locationPath) && adminSectionFromPath(locationPath) === null)) {
      navigate(defaultPathForUser(), true)
    }
  }, [locationPath, navigate, screen, user])

  useEffect(() => {
    if (screen !== 'authenticated' || user?.role !== 'ADMIN') return
    if (adminLoadStarted.current) return
    adminLoadStarted.current = true
    void loadAdministration()
  }, [screen, user?.role])

  useEffect(() => {
    if (screen !== 'authenticated' || user?.role !== 'ADMIN' || adminSectionFromPath(locationPath) !== 'integrations' || integrationsLoaded) return
    void loadIntegrations(1)
  }, [integrationsLoaded, locationPath, screen, user?.role])

  const postWithCsrf = async (path: string, body?: unknown, headers: Record<string, string> = {}) => {
    const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
    const csrf = await csrfResponse.json() as { token: string }
    if (workspaceGeneration.current !== workspaceEpoch) throw new DOMException('Session changed', 'AbortError')
    return fetch(path, {
      method: 'POST', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token, ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
      cache: 'no-store',
    })
  }

  const patchWithCsrf = async (path: string, body: unknown) => {
    const csrfResponse = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!csrfResponse.ok) throw new Error(t('error.csrfTokenUnavailable'))
    const csrf = await csrfResponse.json() as { token: string }
    if (workspaceGeneration.current !== workspaceEpoch) throw new DOMException('Session changed', 'AbortError')
    return fetch(path, {
      method: 'PATCH', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf.token },
      body: JSON.stringify(body),
    })
  }

  const readProblem = useCallback(async (response: Response) => {
    if (response.status === 401 && workspaceGeneration.current === workspaceEpoch) expireAuthenticatedSession()
    let problem: Problem = {}
    try { problem = await response.json() as Problem } catch { /* use the status fallback below */ }

    if (problem.code === 'commercial_group_name_conflict') return t('error.commercialGroupConflict')
    if (problem.code === 'commercial_group_in_use') return t('error.commercialGroupInUse')
    if (problem.code === 'commercial_group_not_found') return t('error.commercialGroupNotFound')
    if (problem.code === 'idempotency_conflict') return t('error.idempotencyConflict')
    if (problem.code === 'activity_ai_unavailable') return t('error.activityAiUnavailable')
    if (problem.code === 'activity_ai_timeout') return t('error.activityAiTimeout')
    if (problem.code === 'activity_ai_invalid_response') return t('error.activityAiInvalid')
    if (problem.code === 'activity_has_commitments') return t('error.activityHasCommitments')
    if (problem.code === 'audio_duration_exceeded') return t('error.audioDurationExceeded')
    if (problem.code === 'audio_duration_unknown') return t('error.audioDurationUnknown')
    if (problem.code === 'invalid_audio') return t('error.invalidAudio')
    if (problem.code === 'customer_has_contacts') return t('error.customerDeletionBlocked')
    if (problem.code === 'demo_data_workspace_not_empty') return t('admin.demoDataWorkspaceNotEmpty')
    if (problem.code === 'demo_data_already_seeded') return t('admin.demoDataAlreadySeeded')
    if (problem.code === 'demo_data_concurrent_change') return t('admin.demoDataConcurrentChange')
    if (problem.code === 'contact_not_found') return t('error.contactNotFound')
    if (problem.code === 'address_not_found') return t('error.addressNotFound')
    if (problem.code === 'authentication_failed') return t('auth.authenticationFailed')
    if (problem.code === 'password_change_failed') return t('auth.passwordChangeFailed')
    if (problem.code === 'unauthorized' || response.status === 401) return t('error.sessionExpired')
    if (problem.code === 'forbidden' || response.status === 403) return t('error.permissionDenied')
    if (problem.code === 'idempotency_conflict') return t('error.idempotencyConflict')
    if (response.status === 412) return t('error.conflict')
    if (response.status === 409) return t('error.conflict')
    if (response.status === 428) return t('error.preconditionRequired')
    if (response.status === 422) return t('error.validation')
    if (response.status === 502 || response.status === 503) return t('error.serviceUnavailable')
    if (response.status === 429) {
      const retryAfter = parseRetryAfterSeconds(response.headers.get('Retry-After'))
      if (retryAfter === null) return t('error.rateLimited')
      const duration = retryAfter < 60
        ? t('time.seconds', { count: retryAfter })
        : t('time.minutesSeconds', { minutes: Math.floor(retryAfter / 60), seconds: retryAfter % 60 })
      return t('error.rateLimitedAfter', { duration })
    }
    if (problem.errors) {
      const fields = Object.keys(problem.errors)
      if (fields.length > 0) {
        const field = fields[0].toLowerCase()
        if (field.includes('email')) return t('error.fieldEmail')
        if (field.includes('password')) return t('error.fieldPassword')
        if (field.includes('displayname')) return t('error.fieldDisplayName')
        return t('error.validation')
      }
    }
    if (problem.code === 'not_found') return t('error.notFound')
    if (problem.code === 'validation_error') return t('error.validation')
    return t('error.unknownStatus', { status: response.status })
  }, [expireAuthenticatedSession, t, workspaceEpoch])

  const readWorkspaceProblem = async (response: Response) =>
    isCurrentWorkspace() ? await readProblem(response) : ''

  const submitBootstrap = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    await submitAuth('/api/v1/auth/bootstrap', { email: form.get('email'), displayName: form.get('displayName'), password: form.get('password') }, true)
  }

  const submitLogin = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (loginRetryAfterSeconds > 0) return
    const preferenceRevision = getSelectionRevision()
    const form = new FormData(event.currentTarget)
    setError(null)
    setLoginRateLimitError(false)
    try {
      const response = await postWithCsrf('/api/v1/auth/login', { email: form.get('email'), password: form.get('password') })
      if (!response.ok) {
        if (response.status === 429) {
          setLoginRateLimitError(true)
          const retryAfter = parseRetryAfterSeconds(response.headers.get('Retry-After'))
          if (retryAfter === null) {
            setLoginRetryUntil(null)
            setError(t('auth.tooManyLoginAttempts'))
          } else {
            const now = Date.now()
            setLoginRetryNow(now)
            setLoginRetryUntil(now + retryAfter * 1_000)
            const retryMinutes = Math.max(1, Math.ceil(retryAfter / 60))
            const minutesLabel = t(retryMinutes === 1 ? 'time.minute' : 'time.minutes', { count: formatNumber(retryMinutes) })
            setError(t('auth.retryInMinutes', { minutes: minutesLabel }))
          }
          return
        }
        setLoginRetryUntil(null)
        setError(await readProblem(response)); return
      }
      setLoginRetryUntil(null)
      const meResponse = await fetch('/api/v1/auth/me', { credentials: 'include' })
      if (!meResponse.ok) { setError(t('auth.sessionUnverified')); return }
      enterAuthenticatedSession(await meResponse.json() as User, true, preferenceRevision)
    } catch { setError(t('error.requestFailed')) }
  }

  const submitAuth = async (path: string, body: unknown, created: boolean) => {
    const preferenceRevision = getSelectionRevision()
    setError(null)
    try {
      const response = await postWithCsrf(path, body)
      if (!response.ok) { setError(await readProblem(response)); return }
      const nextUser = created ? await response.json() as User : await (await fetch('/api/v1/auth/me', { credentials: 'include' })).json() as User
      enterAuthenticatedSession(nextUser, true, preferenceRevision)
      if (created && nextUser.role === 'ADMIN') setShowDemoDataPrompt(true)
    } catch { setError(t('error.requestFailed')) }
  }

  const seedDemoData = async () => {
    if (!isCurrentWorkspace()) return
    if (demoDataSeedPending) return
    setWorkspaceError(null); setWorkspaceMessage(null); setDemoDataSeedPending(true)
    setDemoDataError(null)
    const key = demoDataIdempotencyKey.current ?? crypto.randomUUID()
    demoDataIdempotencyKey.current = key
    try {
      const response = await postWithCsrf('/api/v1/admin/demo-data/seed', undefined, { 'Idempotency-Key': key })
      if (!isCurrentWorkspace()) return
      if (!response.ok) {
        const problem = await readWorkspaceProblem(response)
        if (isCurrentWorkspace()) { setWorkspaceError(problem); setDemoDataError(problem) }
        return
      }
      const result = await response.json() as { groupCount: number; customerCount: number; contactCount: number; activityCount: number; commitmentCount: number; replayed: boolean }
      if (!isCurrentWorkspace()) return
      setWorkspaceMessage(t('admin.demoDataLoaded', {
        groups: formatNumber(result.groupCount),
        customers: formatNumber(result.customerCount),
        contacts: formatNumber(result.contactCount),
        activities: formatNumber(result.activityCount),
        commitments: formatNumber(result.commitmentCount),
      }))
      setShowDemoDataPrompt(false)
    } catch { setWorkspaceError(t('error.requestFailed')); if (isCurrentWorkspace()) setDemoDataError(t('error.requestFailed')) } finally { if (isCurrentWorkspace()) setDemoDataSeedPending(false) }
  }

  const submitOtpRequest = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const email = String(form.get('email') ?? '')
    setError(null); setMessage(null)
    try {
      const response = await runEmailAction(t('auth.sendingInvitationEmail'), () => postWithCsrf('/api/v1/auth/invitations/otp/request', { email }))
      if (!response.ok) { setError(await readProblem(response)); return }
      setInvitationEmail(email)
      setMessage(t('auth.otpRequested'))
      setScreen('invite-accept')
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const submitInvitation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const preferenceRevision = getSelectionRevision()
    const form = new FormData(event.currentTarget)
    setError(null)
    if (form.get('password') !== form.get('retypePassword')) {
      setError(t('auth.passwordMismatch'))
      return
    }
    try {
      const response = await postWithCsrf('/api/v1/auth/invitations/accept', {
        email: form.get('email'), code: form.get('code'), displayName: form.get('displayName'), password: form.get('password'),
      })
      if (!response.ok) { setError(await readProblem(response)); return }
        enterAuthenticatedSession(await response.json() as User, true, preferenceRevision)
      setMessage(null)
      setScreen('authenticated')
    } catch { setError(t('error.requestFailed')) }
  }

  const submitPasswordRecoveryRequest = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const email = String(form.get('email') ?? '')
    setError(null); setMessage(null)
    try {
      const response = await runEmailAction(t('auth.sendingRecoveryEmail'), () => postWithCsrf('/api/v1/auth/password-recovery/request', { email }))
      if (!response.ok) { setError(await readProblem(response)); return }
      setRecoveryEmail(email)
      setMessage(t('auth.passwordRecoveryRequested'))
      setScreen('password-recovery-confirm')
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const submitPasswordRecoveryConfirmation = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/password-recovery/confirm', {
        email: form.get('email'), code: form.get('code'), newPassword: form.get('newPassword'),
      })
      if (!response.ok) { setError(await readProblem(response)); return }
      serverStateCache.clear(); sessionCacheContext.current = null; setUser(null)
      navigate('/', true)
      setMessage(t('auth.passwordRecoveryCompleted'))
      setScreen('login')
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const submitPasswordChange = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setError(null)
    if (form.get('newPassword') !== form.get('confirmNewPassword')) {
      setError(t('auth.passwordMismatch'))
      return
    }
    try {
      const response = await postWithCsrf('/api/v1/auth/password/change', {
        currentPassword: form.get('currentPassword'), newPassword: form.get('newPassword'),
      })
      if (!isCurrentWorkspace()) return
      if (!response.ok) {
        if (response.status === 401) { expireAuthenticatedSession(); return }
        const problem = await readProblem(response)
        if (isCurrentWorkspace()) setError(problem)
        return
      }
      expireAuthenticatedSession()
      setMessage(t('auth.passwordChangeCompleted'))
    } catch (reason) { if (isCurrentWorkspace()) setError(localizedFailureMessage(reason, t)) }
  }

  const logout = async () => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await postWithCsrf('/api/v1/auth/logout')
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      expireAuthenticatedSession()
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const loadIntegrationCredentials = async (integration: Integration, page = credentialPages[integration.id] ?? 1) => {
    if (!isCurrentWorkspace()) return
    try {
      const response = await fetch(`/api/v1/admin/integrations/${integration.id}/credentials?page=${page}&pageSize=25`, { credentials: 'include', cache: 'no-store' })
      if (!isCurrentWorkspace()) return
      if (!response.ok) { if (response.status === 401) expireAuthenticatedSession(); return }
      const result = await response.json() as PagedResponse<IntegrationCredential>
      if (!isCurrentWorkspace()) return
      setCredentialsByIntegration(previous => ({ ...previous, [integration.id]: result.items }))
      setCredentialPages(previous => ({ ...previous, [integration.id]: result.page }))
      setCredentialTotals(previous => ({ ...previous, [integration.id]: result.totalCount }))
    } catch { setWorkspaceError(t('error.integrationCredentialsLoad')) }
  }

  const loadIntegrations = async (page = integrationPage) => {
    if (!isCurrentWorkspace()) return
    try {
      const response = await fetch(`/api/v1/admin/integrations?page=${page}&pageSize=10`, { credentials: 'include', cache: 'no-store' })
      if (!isCurrentWorkspace()) return
      if (!response.ok) { if (response.status === 401) expireAuthenticatedSession(); else setIntegrationsLoaded(true); return }
      const result = await response.json() as PagedResponse<Integration>
      if (!isCurrentWorkspace()) return
      setIntegrations(result.items)
      setIntegrationsLoaded(true)
      setIntegrationPage(result.page)
      setIntegrationTotalCount(result.totalCount)
      setCredentialsByIntegration({})
      setCredentialPages({})
      setCredentialTotals({})
      await Promise.all(result.items.map(integration => loadIntegrationCredentials(integration, 1)))
    } catch { setWorkspaceError(t('error.integrationDataLoad')) }
  }

  const loadAdministration = async (page = integrationPage) => {
    if (!isCurrentWorkspace()) return
    try {
      const [invitationResponse, usersResponse] = await Promise.all([
        fetch('/api/v1/admin/invitations?page=1&pageSize=25', { credentials: 'include', cache: 'no-store' }),
        fetch('/api/v1/admin/users?page=1&pageSize=25', { credentials: 'include', cache: 'no-store' }),
      ])
      if (!isCurrentWorkspace()) return
      if (invitationResponse.status === 401 || usersResponse.status === 401) { expireAuthenticatedSession(); return }
      if (invitationResponse.ok) {
        const invitationResult = await invitationResponse.json() as { items: Invitation[] }
        if (!isCurrentWorkspace()) return
        setInvitations(invitationResult.items)
        if ((getPathWithoutQuery(locationPath) === '/' || getPathWithoutQuery(locationPath) === '/admin/invitations') && invitationResult.items.length === 0 && usersResponse.ok) {
          const usersResult = await usersResponse.clone().json() as { items: AdminUser[] }
          if (!isCurrentWorkspace()) return
          if (usersResult.items.length > 0) navigate('/admin/users', true)
        }
      }
      if (usersResponse.ok) {
        const result = await usersResponse.json() as { items: AdminUser[] }
        if (isCurrentWorkspace()) setUsers(result.items)
      }
    } catch { setWorkspaceError(t('error.administrationDataLoad')) }
  }

  const createIntegration = async (event: FormEvent<HTMLFormElement>) => {
    if (!isCurrentWorkspace()) return
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setWorkspaceError(null); setWorkspaceMessage(null)
    try {
      const response = await postWithCsrf('/api/v1/admin/integrations', {
        identifier: form.get('identifier'),
        name: form.get('name'),
        credentialName: form.get('credentialName'),
        permissions: ['integration.self.read'],
        expiresInDays: Number(form.get('expiresInDays') || 365),
      }, { 'Idempotency-Key': crypto.randomUUID() })
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      const result = await response.json() as IntegrationSecretResponse
      if (!isCurrentWorkspace()) return
      if (result.secret) setSecretResponse(result)
      setWorkspaceMessage(t(result.replayed ? 'admin.integrationReplayed' : 'admin.integrationCreated'))
      formElement.reset()
      await loadIntegrations()
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const createIntegrationCredential = async (integration: Integration, event: FormEvent<HTMLFormElement>) => {
    if (!isCurrentWorkspace()) return
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setWorkspaceError(null); setWorkspaceMessage(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/credentials`, {
        credentialName: form.get('credentialName'),
        permissions: ['integration.self.read'],
        expiresInDays: Number(form.get('expiresInDays') || 365),
      }, { 'Idempotency-Key': crypto.randomUUID() })
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      const result = await response.json() as IntegrationSecretResponse
      if (!isCurrentWorkspace()) return
      if (result.secret) setSecretResponse(result)
      setWorkspaceMessage(t(result.replayed ? 'admin.credentialReplayed' : 'admin.credentialCreated'))
      formElement.reset()
      await loadIntegrationCredentials(integration, credentialPages[integration.id] ?? 1)
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const revokeIntegrationCredential = async (integration: Integration, credential: IntegrationCredential) => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/credentials/${credential.id}/revoke`)
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      await loadIntegrationCredentials(integration)
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const deactivateIntegration = async (integration: Integration) => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/integrations/${integration.id}/deactivate`)
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      await loadIntegrations()
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const createInvitation = async (event: FormEvent<HTMLFormElement>) => {
    if (!isCurrentWorkspace()) return
    event.preventDefault()
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setWorkspaceError(null); setWorkspaceMessage(null)
    try {
      const preferredLanguage = form.get('preferredLanguage')
      const response = await runEmailAction(t('admin.invitationSending'), () => postWithCsrf('/api/v1/admin/invitations', { email: form.get('email'), preferredLanguage: isSupportedLanguage(preferredLanguage) ? preferredLanguage : locale }, { 'Idempotency-Key': crypto.randomUUID() }))
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      const invitation = await response.json() as Invitation
      if (!isCurrentWorkspace()) return
      setWorkspaceMessage(invitation.lastInvitationEmailDeliveryStatus === 'FAILED'
        ? t('admin.invitationEmailFailed')
        : t('admin.invitationCreated'))
      formElement.reset()
      await loadAdministration()
    } catch { setWorkspaceError(t('error.requestFailed')) }
  }

  const revokeInvitation = async (invitation: Invitation) => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await postWithCsrf(`/api/v1/admin/invitations/${invitation.id}/revoke`)
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      await loadAdministration()
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const resendInvitation = async (invitation: Invitation) => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await runEmailAction(t('admin.resendingInvitation'), () => postWithCsrf(`/api/v1/admin/invitations/${invitation.id}/resend`, undefined, { 'Idempotency-Key': crypto.randomUUID() }))
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      const result = await response.json() as { status: 'PENDING' | 'SENT' | 'FAILED' }
      if (!isCurrentWorkspace()) return
      setWorkspaceMessage(result.status === 'FAILED'
        ? t('admin.invitationResendFailed')
        : result.status === 'PENDING'
          ? t('admin.deliveryUnknown')
          : t('admin.emailAccepted'))
      await loadAdministration()
    } catch { setWorkspaceError(t('error.requestFailed')) }
  }

  const updateUserStatus = async (member: AdminUser) => {
    if (!isCurrentWorkspace()) return
    setWorkspaceError(null)
    try {
      const response = await patchWithCsrf(`/api/v1/admin/users/${member.id}`, { isActive: !member.isActive })
      if (!isCurrentWorkspace()) return
      if (!response.ok) { setWorkspaceError(await readWorkspaceProblem(response)); return }
      await loadAdministration()
    } catch (reason) { setWorkspaceError(localizedFailureMessage(reason, t)) }
  }

  const renderContent = () => {
    if (screen === 'checking') return <StatusCard message={t('auth.checking')} statusCode={statusCode} />
    if (screen === 'unavailable') return <StatusCard message={t('auth.apiNotReady')} statusCode={statusCode} onRetry={() => void initialize()} />
    if (screen === 'bootstrap') return <AuthForm title={t('auth.initializeTitle')} submitLabel={t('auth.createAdministrator')} onSubmit={submitBootstrap} fields={['displayName', 'email', 'password']} passwordMinLength={12} error={error} />
    if (screen === 'login') return <LoginExperience
      onSubmit={submitLogin}
      error={error}
      message={message}
      loginRetryAfterSeconds={loginRetryAfterSeconds}
      onForgotPassword={() => { setError(null); setMessage(null); setScreen('password-recovery-request') }}
      onCompleteInvitation={() => { setError(null); setMessage(null); setScreen('invite-request') }}
    />
    if (screen === 'invite-request') return <AuthForm title={t('auth.requestInvitationCode')} submitLabel={t('auth.sendVerificationCode')} onSubmit={submitOtpRequest} fields={['email']} initialEmail={invitationEmail} error={error} message={message} footer={<button className="link-button" type="button" onClick={() => { setError(null); setMessage(null); setScreen('login') }}>{t('auth.backToSignIn')}</button>} />
    if (screen === 'invite-accept') return <InvitationForm email={invitationEmail} onSubmit={submitInvitation} error={error} message={message} onBack={() => setScreen('invite-request')} />
    if (screen === 'password-recovery-request') return <AuthForm title={t('auth.recoverPassword')} submitLabel={t('auth.sendRecoveryCode')} onSubmit={submitPasswordRecoveryRequest} fields={['email']} error={error} message={message} footer={<button className="link-button" type="button" onClick={() => { setError(null); setMessage(null); setScreen('login') }}>{t('auth.backToSignIn')}</button>} />
    if (screen === 'password-recovery-confirm') return <PasswordRecoveryForm email={recoveryEmail} onSubmit={submitPasswordRecoveryConfirmation} error={error} message={message} onBack={() => setScreen('password-recovery-request')} />

    if (screen === 'change-password') return <ChangePasswordForm onSubmit={submitPasswordChange} error={error} onBack={() => setScreen('authenticated')} />

    const adminSection = adminSectionFromPath(locationPath) ?? 'invitations'
    const routeQuery = new URLSearchParams(locationPath.split('?')[1])
    const activityRoute = parseActivityRoute(routeQuery.toString())
    const fromAssistant = isFromAssistant(locationPath)
    const calendarOrigin = calendarCreationOrigin.current?.path === locationPath ? calendarCreationOrigin.current : null
    const cancelCalendarCreation = activityRoute.creation && calendarOrigin ? () => {
      calendarReturnView.current = calendarOrigin.view
      navigate('/calendar', true)
    } : undefined

    const dismissSelection = (...keys: string[]) => {
      const query = new URLSearchParams(routeQuery)
      keys.forEach(key => query.delete(key))
      return guardedNavigate(getPathWithoutQuery(locationPath) + (query.size ? '?' + query.toString() : ''), true)
    }
    const navigationBlocked = creationLock || addressEditing || commercialGroupOperationPending || activityOperationPending || commitmentOperationPending || privateNoteOperationPending
    const navigationBlockedReason = activityOperationPending
      ? ACTIVITY_EDITING_REASON
      : commitmentOperationPending ? COMMITMENT_EDITING_REASON
      : privateNoteOperationPending ? PRIVATE_NOTE_EDITING_REASON
      : commercialGroupOperationPending ? COMMERCIAL_GROUP_EDITING_REASON : commercialGroupEditing ? COMMERCIAL_GROUP_EDITING_REASON : ADDRESS_EDITING_REASON
    return <ApplicationShell user={user as User} path={locationPath} mobileOpen={mobileNavigationOpen} collapsed={sidebarCollapsed} navigationBlocked={navigationBlocked} navigationBlockedReason={navigationBlockedReason} onToggleMobile={() => setMobileNavigationOpen(value => !value)} onToggleCollapsed={() => setSidebarCollapsed(value => !value)} onNavigate={guardedNavigate} onLanguageChange={onAuthenticatedLanguageChange} onChangePassword={() => { if (!creationLockRef.current && !addressEditingRef.current && !generalEditingRef.current && !commercialGroupEditingRef.current && !commercialGroupOperationPendingRef.current && !activityEditingRef.current && !commitmentEditingRef.current && !commitmentOperationPendingRef.current && !privateNoteEditingRef.current && !privateNoteOperationPendingRef.current) setScreen('change-password') }} onLogout={() => { if (!creationLockRef.current && !addressEditingRef.current && !generalEditingRef.current && !commercialGroupEditingRef.current && !commercialGroupOperationPendingRef.current && !activityEditingRef.current && !commitmentEditingRef.current && !commitmentOperationPendingRef.current && !privateNoteEditingRef.current && !privateNoteOperationPendingRef.current) void logout() }}>
      {fromAssistant && <AssistantReturn navigate={guardedNavigate} />}
      {workspaceMessage && <p role="status" className="feedback success-feedback">{workspaceMessage}</p>}{workspaceError && <p role="alert" className="feedback error-feedback">{workspaceError}</p>}{localizedNavigationWarning && <p role="status" className="feedback warning-feedback">{localizedNavigationWarning}</p>}
      {isHomePath(locationPath) && <HomeDashboard readProblem={readProblem} navigate={guardedNavigate} assistantSlot={<AssistantQueryPanel navigate={guardedNavigate} />} />}
      {isCustomerPath(locationPath) && <CustomerArea locationPath={locationPath} navigate={guardedNavigate} forceNavigate={navigate} readProblem={readProblem} role={user!.role} creationLock={creationLock} activityOperationPending={activityOperationPending} commitmentEditing={commitmentEditing} commitmentOperationPending={commitmentOperationPending} onAddressEditingChange={setAddressEditing} onGeneralEditingChange={setGeneralEditing} onActivityEditingChange={setActivityEditing} onActivityOperationPendingChange={setActivityOperationPending} onCommitmentEditingChange={setCommitmentEditing} onCommitmentOperationPendingChange={setCommitmentOperationPending} onCreationLockChange={setCreationLockImmediate} currentUserId={user!.id} />}
      {isActivitiesPath(locationPath) && <ActivityTimelinePage scope="global" groupId={new URLSearchParams(locationPath.split('?')[1] ?? '').get('commercialGroupId') ?? undefined} customerFilterId={fromAssistant && activityRoute.activity ? undefined : activityRoute.customerFilterId} directActivity={activityRoute.activity} onDismissActivity={activityRoute.activity ? () => dismissSelection('activityId', 'customerId') : undefined} creationSeed={activityRoute.creation} onCancelCreation={cancelCalendarCreation} navigationError={activityRoute.error} currentUserId={user!.id} role={user!.role} readProblem={readProblem} onEditingChange={setActivityEditing} onOperationPendingChange={setActivityOperationPending} onCreationLockChange={setCreationLockImmediate} />}
      {isCalendarPath(locationPath) && <Suspense fallback={<p role="status">{t('calendar.loading')}</p>}><CalendarPage initialState={calendarReturnView.current} onOpenActivity={(customerId, activityId) => { guardedNavigate(activityDetailPath(customerId, activityId)) }} onCreateActivity={(localDate, localTime, startsAtUtc, view) => {
        const path = activityCreationPath(localDate, localTime, startsAtUtc)
        if (guardedNavigate(path)) calendarCreationOrigin.current = { path, view }
      }} /></Suspense>}
      {isMapsPath(locationPath) && <Suspense fallback={<p role="status">{t('maps.loading')}</p>}>{mapTiles.problem && <p role="status" className="feedback warning-feedback">{t('maps.tilesConfigurationProblem')}</p>}<MapWorkspace tileLayerUrl={mapTiles.tileLayerUrl} tileAttribution={mapTiles.tileAttribution} onOpenActivity={(customerId, activityId) => { guardedNavigate(activityDetailPath(customerId, activityId)) }} onOpenCustomer={customerId => { guardedNavigate('/customers/' + encodeURIComponent(customerId)) }} /></Suspense>}
      {isCommitmentsPath(locationPath) && <CommitmentsWorkspace currentUserId={user!.id} role={user!.role} readProblem={readProblem} onEditingChange={setCommitmentEditing} onOperationPendingChange={setCommitmentOperationPending} navigate={guardedNavigate} directCommitmentId={routeQuery.get('commitmentId')} onDismissCommitment={() => dismissSelection('commitmentId')} />}
      {isCommercialGroupsPath(locationPath) && <CommercialGroupsPage currentUserId={user!.id} role={user!.role} readProblem={readProblem} onEditingChange={setCommercialGroupEditing} onOperationPendingChange={setCommercialGroupOperationPending} navigate={guardedNavigate} onCreationLockChange={setCreationLockImmediate} />}
      {isPrivateNotesPath(locationPath) && <PrivateNotesPage currentUserId={user!.id} readProblem={readProblem} onEditingChange={setPrivateNoteEditing} onOperationPendingChange={setPrivateNoteOperationPending} onCreationLockChange={setCreationLockImmediate} />}
      {user?.role === 'ADMIN' && adminSectionFromPath(locationPath) !== null && <AdminPanel section={adminSection} invitations={invitations} users={users} integrations={integrations} integrationsLoaded={integrationsLoaded} integrationPage={integrationPage} integrationTotalCount={integrationTotalCount} credentialsByIntegration={credentialsByIntegration} credentialPages={credentialPages} credentialTotals={credentialTotals} onCreate={createInvitation} onRevokeInvitation={revokeInvitation} onResendInvitation={resendInvitation} onToggleUser={updateUserStatus} onCreateIntegration={createIntegration} onCreateCredential={createIntegrationCredential} onRevokeCredential={revokeIntegrationCredential} onDeactivateIntegration={deactivateIntegration} onLoadIntegrations={loadIntegrations} onLoadCredentials={loadIntegrationCredentials} onSeedDemoData={seedDemoData} demoDataSeedPending={demoDataSeedPending} demoDataError={demoDataError} />}
      {!isHomePath(locationPath) && !isCustomerPath(locationPath) && !isActivitiesPath(locationPath) && !isCalendarPath(locationPath) && !isMapsPath(locationPath) && !isCommitmentsPath(locationPath) && !isCommercialGroupsPath(locationPath) && !isPrivateNotesPath(locationPath) && adminSectionFromPath(locationPath) === null && <section className="page-section welcome-page"><h2>{t('workspace.chooseArea')}</h2><p className="page-description">{t('workspace.chooseAreaDescription', { adminSuffix: user?.role === 'ADMIN' ? t('workspace.administrationSuffix') : '' })}</p></section>}
    </ApplicationShell>
  }

  return <>{user ? <AssistantQuerySessionProvider key={user.id} onSessionExpired={expireAuthenticatedSession}>{renderContent()}</AssistantQuerySessionProvider> : renderContent()}{pendingNavigation && <ConfirmationDialog title={privateNoteEditing ? t('navigation.privateNoteDiscardTitle') : commitmentEditing ? t('navigation.commitmentDiscardTitle') : activityEditing ? t('navigation.activityDiscardTitle') : commercialGroupEditing ? t('navigation.groupDiscardTitle') : t('navigation.customerDiscardTitle')} description={privateNoteEditing ? t('navigation.privateNoteDiscardDescription') : commitmentEditing ? t('navigation.commitmentDiscardDescription') : activityEditing ? t('navigation.activityDiscardDescription') : commercialGroupEditing ? t('navigation.groupDiscardDescription') : t('navigation.customerDiscardDescription')} confirmLabel={t('common.discardChanges')} returnFocus={pendingNavigation.returnFocus} onCancel={() => { pendingNavigationRef.current = null; setPendingNavigation(null) }} onConfirm={confirmPendingNavigation} />}{showDemoDataPrompt && user?.role === 'ADMIN' && <DemoDataWelcomeDialog error={demoDataError} isSubmitting={demoDataSeedPending} onLoad={() => void seedDemoData()} onSkip={() => setShowDemoDataPrompt(false)} />}{emailSendingMessage && <EmailSendingOverlay message={emailSendingMessage} />}{secretResponse && <IntegrationSecretModal result={secretResponse} onClose={() => setSecretResponse(null)} />}</>
}

function AssistantReturn({ navigate }: { navigate: (path: string) => boolean }) {
  const { conversation } = useAssistantQuerySession()
  const { t } = useLocalization()
  if (!conversation.length) return null
  return <a className="link-button assistant-return-link" href="/" onClick={event => {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
    event.preventDefault()
    navigate('/')
  }}>{t('assistant.backToConversation')}</a>
}

function ApplicationShell({ user, path, mobileOpen, collapsed, navigationBlocked, navigationBlockedReason, onToggleMobile, onToggleCollapsed, onNavigate, onLanguageChange, onChangePassword, onLogout, children }: {
  user: User
  path: string
  mobileOpen: boolean
  collapsed: boolean
  navigationBlocked: boolean
  navigationBlockedReason: string
  onToggleMobile: () => void
  onToggleCollapsed: () => void
  onNavigate: (path: string) => void
  onLanguageChange: (locale: Locale) => void
  onChangePassword: () => void
  onLogout: () => void
  children: ReactNode
}) {
  const { t } = useLocalization()
  const activePath = getPathWithoutQuery(path)
  const isAdmin = user.role === 'ADMIN'
  const homeActive = activePath === '/'
  const customerActive = activePath === '/customers' || activePath === '/customers/new' || activePath.startsWith('/customers/')
  const commercialGroupsActive = activePath === '/commercial-groups'
  const activitiesActive = activePath === '/activities'
  const calendarActive = activePath === '/calendar'
  const mapsActive = activePath === '/maps'
  const commitmentsActive = activePath === '/commitments'
  const privateNotesActive = activePath === '/private-notes'
  const adminSection = adminSectionFromPath(path)
  const localizedNavigationReason = navigationBlockedReason === ADDRESS_EDITING_REASON ? t('navigation.addressEdit')
    : navigationBlockedReason === ACTIVITY_EDITING_REASON ? t('navigation.activityEdit')
    : navigationBlockedReason === COMMITMENT_EDITING_REASON ? t('navigation.commitmentEdit')
    : navigationBlockedReason === PRIVATE_NOTE_EDITING_REASON ? t('navigation.privateNoteEdit')
    : navigationBlockedReason === CREATION_LOCK_REASON ? t('navigation.creationLock')
    : t('navigation.groupEdit')
  const navigationProps = navigationBlocked ? { title: localizedNavigationReason, 'aria-describedby': ADDRESS_EDITING_HELP_ID } : {}
  const navButton = (label: string, target: string, active: boolean, icon: NavigationIconName) => <button type="button" className={`nav-item${active ? ' active' : ''}`} aria-label={label} title={label} aria-current={active ? 'page' : undefined} disabled={navigationBlocked} {...navigationProps} onClick={() => onNavigate(target)}><NavigationIcon name={icon} /><span className="nav-item-label">{label}</span></button>
  return <div className={`app-shell${collapsed ? ' sidebar-collapsed' : ''}`}>
    <aside className={`app-sidebar${mobileOpen ? ' mobile-open' : ''}`} aria-label={t('nav.primary')}>
      <div className="brand"><span className="brand-mark" aria-hidden="true">D</span><span className="brand-name"><Phrase source={"Dictatia"} /></span></div>
      <nav className="main-nav">
        <p className="nav-label">{t('home.workspace')}</p>
        {navButton(t('nav.home'), '/', homeActive, 'home')}
        {navButton(t('nav.customers'), '/customers', customerActive, 'users')}
        {navButton(t('nav.commercialGroups'), '/commercial-groups', commercialGroupsActive, 'network')}
        {navButton(t('nav.activities'), '/activities', activitiesActive, 'calendar-clock')}
        {navButton(t('nav.calendar'), '/calendar', calendarActive, 'calendar-days')}
        {navButton(t('nav.map'), '/maps', mapsActive, 'map-pin')}
        {navButton(t('nav.commitments'), '/commitments', commitmentsActive, 'clipboard-check')}
        {navButton(t('nav.privateNotes'), '/private-notes', privateNotesActive, 'file-text')}
        {isAdmin && <>
          <p className="nav-label admin-nav-label">{t('nav.administration')}</p>
          {navButton(t('nav.users'), '/admin/users', adminSection === 'users', 'user-cog')}
          {navButton(t('nav.invitations'), '/admin/invitations', adminSection === 'invitations', 'mail')}
          {navButton(t('nav.integrations'), '/admin/integrations', adminSection === 'integrations', 'plug')}
        {navButton(t('nav.demoData'), '/admin/demo-data', adminSection === 'demo-data', 'database')}
        </>}
      </nav>
      <div className="sidebar-footer session-actions">
        <div className="user-summary"><span className="user-avatar" aria-hidden="true">{user.displayName.slice(0, 1).toUpperCase()}</span><span className="user-summary-copy"><strong>{user.displayName}</strong><small>{t(user.role === 'ADMIN' ? 'identity.role.admin' : 'identity.role.member')}</small></span></div>
        <button type="button" className="nav-item secondary-nav-item" aria-label={t('auth.changePassword')} title={t('auth.changePassword')} disabled={navigationBlocked} {...navigationProps} onClick={onChangePassword}><NavigationIcon name="key-round" /><span className="nav-item-label">{t('auth.changePassword')}</span></button>
        <button type="button" className="nav-item secondary-nav-item" aria-label={t('nav.signOut')} title={t('nav.signOut')} disabled={navigationBlocked} {...navigationProps} onClick={onLogout}><NavigationIcon name="log-out" /><span className="nav-item-label">{t('nav.signOut')}</span></button>
      </div>
    </aside>
    {navigationBlocked && <p id={ADDRESS_EDITING_HELP_ID} className="visually-hidden">{localizedNavigationReason}</p>}
    {mobileOpen && <button type="button" className="mobile-scrim" aria-label={t('nav.close')} onClick={onToggleMobile} />}
    <div className="app-main">
      <header className="app-header"><button type="button" className="menu-toggle" aria-label={t('nav.open')} onClick={onToggleMobile}>☰</button><div><strong><Phrase source={"Dictatia"} /></strong><span className="header-context">{t('nav.sharedWorkspace')}</span></div><LanguageSelector onChange={onLanguageChange} /><div className="header-user"><span>{user.displayName}</span><span className="role-pill">{t(user.role === 'ADMIN' ? 'identity.role.admin' : 'identity.role.member')}</span></div><button type="button" className="collapse-toggle" aria-label={collapsed ? t('nav.expand') : t('nav.collapse')} onClick={onToggleCollapsed}>{collapsed ? '»' : '«'}</button></header>
      <main className="app-content" tabIndex={-1}>{children}</main>
    </div>
  </div>
}

/* LegacyCustomerArea is retained in history but the authenticated route uses the current CustomerArea below.
function LegacyCustomerArea({ readProblem }: { readProblem: (response: Response) => Promise<string> }) {
  const { t, phrase, formatNumber, formatCountryName } = useLocalization()
  const [open, setOpen] = useState(false)
  const [items, setItems] = useState<CustomerListItem[]>([])
  const [total, setTotal] = useState(0)
  const [query, setQuery] = useState('')
  const [locality, setLocality] = useState('')
  const [countryCode, setCountryCode] = useState('')
  const [activeFilter, setActiveFilter] = useState('')
  const [page, setPage] = useState(1)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [selected, setSelected] = useState<Customer | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [countries, setCountries] = useState<{ code: string; name: string }[]>([])
  const [showCreate, setShowCreate] = useState(false)

  const csrf = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error(t('error.csrfTokenUnavailable'))
    return (await response.json() as { token: string }).token
  }

  const load = async (search = query, targetPage = page) => {
    setLoading(true); setError(null)
    try {
      const params = new URLSearchParams({ page: String(targetPage), pageSize: '25', sort: 'legalName', direction: 'asc' })
      if (search.trim()) params.set('q', search.trim())
      if (locality.trim()) params.set('locality', locality.trim())
      if (countryCode) params.set('countryCode', countryCode)
      if (activeFilter) params.set('isActive', activeFilter)
      const response = await fetch(`/api/v1/customers?${params.toString()}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setError(await readProblem(response)); return }
      const result = await response.json() as { items: CustomerListItem[]; total: number }
      setItems(result.items); setTotal(result.total)
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
    finally { setLoading(false) }
  }

  useEffect(() => {
    if (!open) return
    void fetch('/api/v1/reference/countries', { credentials: 'include', cache: 'no-store' }).then(async response => response.ok ? setCountries(await response.json() as { code: string; name: string }[]) : undefined).catch(() => undefined)
  }, [open])

  useEffect(() => {
    if (!open) return
    const timer = window.setTimeout(() => void load(query, page), 300)
    return () => window.clearTimeout(timer)
  }, [open, query, locality, countryCode, activeFilter, page])

  const openCustomer = async (id: string) => {
    setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${id}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) { setError(await readProblem(response)); return }
      setSelected(await response.json() as Customer); setEtag(response.headers.get('ETag'))
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const confirmPossibleDuplicate = async (legalName: string, tradeName: string | null, excludeCustomerId?: string, returnFocus?: HTMLElement | null) => {
    const params = new URLSearchParams({ legalName })
    if (tradeName) params.set('tradeName', tradeName)
    if (excludeCustomerId) params.set('excludeCustomerId', excludeCustomerId)
    try {
      const response = await fetch(`/api/v1/customers/duplicate-check?${params.toString()}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) return true
      const candidates = await response.json() as { legalName: string }[]
      return candidates.length === 0 || legacyConfirmation(`Possible duplicate customer: ${candidates[0].legalName}. Continue?`)
    } catch { return true }
  }

  const createCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); const form = new FormData(event.currentTarget); setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '')
      if (!await confirmPossibleDuplicate(legalName, null)) return
      const addressLine1 = String(form.get('addressLine1') ?? '').trim()
      const response = await fetch('/api/v1/customers', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrf(), 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ legalName, taxIdentifier: form.get('taxIdentifier') || null, taxCountryCode: form.get('taxCountryCode') || 'ES', addresses: addressLine1 ? [{ addressLine1, countryCode: form.get('addressCountryCode') || 'ES', isPrimary: true }] : [] }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      const created = await response.json() as Customer; setSelected(created); setEtag(response.headers.get('ETag')); setShowCreate(false); setPage(1); await load(query, 1)
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const updateCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '').trim()
      const tradeName = String(form.get('tradeName') ?? '').trim() || null
      if ((legalName !== selected.legalName || tradeName !== selected.tradeName) && !await confirmPossibleDuplicate(legalName, tradeName, selected.id)) return
      const response = await fetch(`/api/v1/customers/${selected.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag }, body: JSON.stringify({ legalName: form.get('legalName'), tradeName: form.get('tradeName') || null, email: form.get('email') || null, phone: form.get('phone') || null, notes: form.get('notes') || null }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      setSelected(await response.json() as Customer); setEtag(response.headers.get('ETag')); await load()
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const addAddress = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag, 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ label: form.get('label') || null, addressLine1: form.get('addressLine1') || null, locality: form.get('locality') || null, countryCode: form.get('countryCode') || 'ES', isPrimary: form.get('isPrimary') === 'on' }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id); event.currentTarget.reset()
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const updateAddress = async (address: CustomerAddress, event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (!selected || !etag) return
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses/${address.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag }, body: JSON.stringify({ addressLine1: form.get('addressLine1'), isPrimary: form.get('isPrimary') === 'on' }) })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id)
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const deleteAddress = async (address: CustomerAddress) => {
    if (!selected || !etag || !legacyConfirmation('Delete this address?')) return
    setError(null)
    try {
      const response = await fetch(`/api/v1/customers/${selected.id}/addresses/${address.id}`, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': await csrf(), 'If-Match': etag } })
      if (!response.ok) { setError(await readProblem(response)); return }
      await openCustomer(selected.id)
    } catch (reason) { setError(localizedFailureMessage(reason, t)) }
  }

  const pageCount = Math.max(1, Math.ceil(total / 25))
  if (!open) return <button type="button" onClick={() => { setPage(1); setOpen(true) }}><Phrase source={"Customers"} /></button>
  return <div className="customer-panel" aria-label="Customers">
    <div className="customer-panel-header"><h2><Phrase source={"Customers"} /></h2><button type="button" onClick={() => setOpen(false)}><Phrase source={"Hide customers"} /></button><button type="button" onClick={() => setShowCreate(value => !value)}><Phrase source={"New customer"} /></button></div>
    {showCreate && <form className="auth-form" onSubmit={createCustomer}><label><Phrase source={"Legal name"} /><input name="legalName" required maxLength={100} /></label><label><Phrase source={"Tax identifier"} /><input name="taxIdentifier" maxLength={20} /></label><label><Phrase source={"Tax country"} /><select name="taxCountryCode" defaultValue="ES"><option value="ES"><Phrase source={"Spain (ES)"} /></option>{countries.filter(country => country.code !== 'ES').map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><label><Phrase source={"Initial address"} /><input name="addressLine1" maxLength={50} /></label><label><Phrase source={"Address country"} /><select name="addressCountryCode" defaultValue="ES">{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><button type="submit"><Phrase source={"Create customer"} /></button></form>}
    <div className="customer-filters"><label><Phrase source={"Search customers"} /><input aria-label="Search customers" value={query} maxLength={100} onChange={event => { setPage(1); setQuery(event.target.value) }} /></label><label><Phrase source={"Locality"} /><input aria-label="Filter by locality" value={locality} maxLength={50} onChange={event => { setPage(1); setLocality(event.target.value) }} /></label><label><Phrase source={"Status"} /><select aria-label="Filter by status" value={activeFilter} onChange={event => { setPage(1); setActiveFilter(event.target.value) }}><option value=""><Phrase source={"All statuses"} /></option><option value="true"><Phrase source={"Active"} /></option><option value="false"><Phrase source={"Inactive"} /></option></select></label><label><Phrase source={"Country"} /><select aria-label="Filter by country" value={countryCode} onChange={event => { setPage(1); setCountryCode(event.target.value) }}><option value=""><Phrase source={"All countries"} /></option>{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label></div>
    {loading && <p role="status"><Phrase source={"Loading customers…"} /></p>}{error && <p role="alert">{error}</p>}{!loading && items.length === 0 && <p role="status"><Phrase source={"No customers found."} /></p>}
    {items.length > 0 && <ul className="admin-list customer-list">{items.map(item => <li className="admin-list-item" key={item.id}><button type="button" className="admin-list-content customer-link" onClick={() => void openCustomer(item.id)}><strong>{item.legalName}</strong><br /><small>{item.tradeName ?? item.taxIdentifier ?? t('customer.noAdditionalIdentification')} · {t(item.isActive ? 'common.active' : 'common.inactive')}</small></button></li>)}</ul>}
    <p>{t(total === 1 ? 'customer.customerCount.one' : 'customer.customerCount.many', { count: formatNumber(total) })}</p><nav aria-label="Customer pagination" className="customer-pagination"><button type="button" disabled={page <= 1} onClick={() => setPage(value => Math.max(1, value - 1))}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={pageCount} /></span><button type="button" disabled={page >= pageCount} onClick={() => setPage(value => Math.min(pageCount, value + 1))}><Phrase source={"Next"} /></button></nav>
    {selected && <section className="customer-detail" aria-labelledby="customer-detail-title"><div className="customer-panel-header"><h3 id="customer-detail-title"><Phrase source={"Customer detail"} /></h3><button type="button" onClick={() => setSelected(null)}><Phrase source={"Close"} /></button></div><form className="auth-form" onSubmit={updateCustomer}><label><Phrase source={"Legal name"} /><input name="legalName" required maxLength={100} defaultValue={selected.legalName} /></label><label><Phrase source={"Trade name"} /><input name="tradeName" maxLength={100} defaultValue={selected.tradeName ?? ''} /></label><label><Phrase source={"Email"} /><input name="email" type="email" defaultValue={selected.email ?? ''} /></label><label><Phrase source={"Phone"} /><input name="phone" defaultValue={selected.phone ?? ''} /></label><label><Phrase source={"Notes"} /><textarea name="notes" defaultValue={selected.notes ?? ''} maxLength={4000} /></label><button type="submit"><Phrase source={"Save customer"} /></button></form><h4><Phrase source={"Addresses"} /></h4><ul className="admin-list">{selected.addresses.map(address => <li className="admin-list-item" key={address.id}><form className="address-edit-form" onSubmit={event => void updateAddress(address, event)}><label><Phrase source={"Address line"} /><input name="addressLine1" maxLength={50} defaultValue={address.addressLine1 ?? ''} /></label><label className="checkbox-label"><input name="isPrimary" type="checkbox" defaultChecked={address.isPrimary} /> <Phrase source={"Primary"} /></label><button type="submit"><Phrase source={"Save address"} /></button><button type="button" onClick={() => void deleteAddress(address)}><Phrase source={"Delete address"} /></button></form></li>)}</ul><form className="auth-form" onSubmit={addAddress}><label><Phrase source={"Label"} /><input name="label" maxLength={50} /></label><label><Phrase source={"Address line"} /><input name="addressLine1" maxLength={50} /></label><label><Phrase source={"Locality"} /><input name="locality" maxLength={50} /></label><label><Phrase source={"Country"} /><select name="countryCode" defaultValue="ES">{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><label className="checkbox-label"><input name="isPrimary" type="checkbox" /> <Phrase source={"Primary"} /></label><button type="submit"><Phrase source={"Add address"} /></button></form></section>}
  </div>
}
*/

type AddressFieldValue = Omit<Partial<Pick<CustomerAddress, 'label' | 'addressLine1' | 'addressLine2' | 'addressLine3' | 'locality' | 'province' | 'postalCode' | 'countryCode' | 'isPrimary' | 'coordinates'>>, 'countryCode'> & { countryCode?: string | null }

type AddressFormDraft = AddressFieldValue & {
  coordinates: CoordinatePair | null
  coordinatesAreValid: boolean
  coordinatesLatitude: string
  coordinatesLongitude: string
}

function formText(form: FormData, name: string) {
  return String(form.get(name) ?? '').trim()
}

function optionalFormValue(form: FormData, name: string) {
  const value = form.get(name)
  return value === null || value === '' ? null : String(value)
}

function readGeneralFormValues(value: FormData | Customer) {
  if (value instanceof FormData) {
    return {
      legalName: String(value.get('legalName') ?? ''),
      tradeName: optionalFormValue(value, 'tradeName'),
      taxIdentifier: optionalFormValue(value, 'taxIdentifier'),
      commercialGroupId: optionalFormValue(value, 'commercialGroupId'),
      email: optionalFormValue(value, 'email'),
      phone: optionalFormValue(value, 'phone'),
      website: optionalFormValue(value, 'website'),
      notes: optionalFormValue(value, 'notes'),
    }
  }

  return {
    legalName: value.legalName,
    tradeName: value.tradeName ?? null,
    taxIdentifier: value.taxIdentifier ?? null,
    commercialGroupId: value.commercialGroupId ?? null,
    email: value.email ?? null,
    phone: value.phone ?? null,
    website: value.website ?? null,
    notes: value.notes ?? null,
  }
}

function readAddressForm(form: FormData): AddressFormDraft {
  const coordinatesLatitude = formText(form, 'coordinatesLatitude').trim()
  const coordinatesLongitude = formText(form, 'coordinatesLongitude').trim()
  let coordinates: CoordinatePair | null = null
  let coordinatesAreValid = !coordinatesLatitude && !coordinatesLongitude
  if (coordinatesLatitude && coordinatesLongitude) {
    const latitude = Number(coordinatesLatitude)
    const longitude = Number(coordinatesLongitude)
    coordinatesAreValid = Number.isFinite(latitude) && Number.isFinite(longitude) && latitude >= -90 && latitude <= 90 && longitude >= -180 && longitude <= 180
    if (coordinatesAreValid) coordinates = { latitude: Math.round(latitude * 1_000_000) / 1_000_000, longitude: Math.round(longitude * 1_000_000) / 1_000_000 }
  }
  return {
    label: formText(form, 'label'),
    addressLine1: formText(form, 'addressLine1'),
    addressLine2: formText(form, 'addressLine2') || null,
    addressLine3: formText(form, 'addressLine3') || null,
    locality: formText(form, 'locality') || null,
    province: formText(form, 'province') || null,
    postalCode: formText(form, 'postalCode') || null,
    countryCode: formText(form, 'countryCode') || formText(form, 'addressCountryCode') || null,
    isPrimary: form.get('isPrimary') === 'on',
    coordinates,
    coordinatesAreValid,
    coordinatesLatitude,
    coordinatesLongitude,
  }
}

function addressPayload(value: AddressFormDraft): AddressFieldValue {
  return {
    label: value.label,
    addressLine1: value.addressLine1,
    addressLine2: value.addressLine2,
    addressLine3: value.addressLine3,
    locality: value.locality,
    province: value.province,
    postalCode: value.postalCode,
    countryCode: value.countryCode,
    isPrimary: value.isPrimary,
    coordinates: value.coordinates,
  }
}

function addressFormSnapshot(value: FormData | CustomerAddress) {
  if (value instanceof FormData) return readAddressForm(value)
  return {
    label: value.label?.trim() ?? '',
    addressLine1: value.addressLine1?.trim() ?? '',
    addressLine2: value.addressLine2?.trim() || null,
    addressLine3: value.addressLine3?.trim() || null,
    locality: value.locality?.trim() || null,
    province: value.province?.trim() || null,
    postalCode: value.postalCode?.trim() || null,
    countryCode: value.countryCode?.trim() || null,
    isPrimary: value.isPrimary,
    coordinates: value.coordinates ?? null,
    coordinatesAreValid: true,
    coordinatesLatitude: value.coordinates ? String(value.coordinates.latitude) : '',
    coordinatesLongitude: value.coordinates ? String(value.coordinates.longitude) : '',
  }
}

function AddressFields({ value, countries, countryFieldName = 'countryCode', requiredFields = true, autoFocusFirstField = false, getCsrfToken, onProgrammaticChange }: { value?: AddressFieldValue; countries: { code: string; name: string }[]; countryFieldName?: string; requiredFields?: boolean; autoFocusFirstField?: boolean; getCsrfToken: () => Promise<string>; onProgrammaticChange?: () => void }) {
  const { formatCountryName } = useLocalization()
  const primaryId = useId()
  const autocompleteId = `address-${primaryId.replaceAll(':', '')}`
  const [addressLine1, setAddressLine1] = useState(value?.addressLine1 ?? '')
  const [addressLine2, setAddressLine2] = useState(value?.addressLine2 ?? '')
  const [addressLine3, setAddressLine3] = useState(value?.addressLine3 ?? '')
  const [locality, setLocality] = useState(value?.locality ?? '')
  const [province, setProvince] = useState(value?.province ?? '')
  const [postalCode, setPostalCode] = useState(value?.postalCode ?? '')
  const [countryCode, setCountryCode] = useState(value?.countryCode ?? '')
  const [coordinates, setCoordinates] = useState<CoordinatePair | null>(value?.coordinates ?? null)
  const [programmaticChangeVersion, setProgrammaticChangeVersion] = useState(0)
  const notifiedChangeVersion = useRef(0)
  const mapTiles = useMapTileConfiguration()

  useEffect(() => {
    setAddressLine1(value?.addressLine1 ?? '')
    setAddressLine2(value?.addressLine2 ?? '')
    setAddressLine3(value?.addressLine3 ?? '')
    setLocality(value?.locality ?? '')
    setProvince(value?.province ?? '')
    setPostalCode(value?.postalCode ?? '')
    setCountryCode(value?.countryCode ?? '')
    setCoordinates(value?.coordinates ?? null)
  }, [value?.addressLine1, value?.addressLine2, value?.addressLine3, value?.locality, value?.province, value?.postalCode, value?.countryCode, value?.coordinates?.latitude, value?.coordinates?.longitude])

  useEffect(() => {
    if (programmaticChangeVersion <= notifiedChangeVersion.current) return
    notifiedChangeVersion.current = programmaticChangeVersion
    onProgrammaticChange?.()
  }, [programmaticChangeVersion, onProgrammaticChange])

  const applySuggestion = (suggestion: AddressSuggestion) => {
    setAddressLine1(suggestion.addressLine1)
    setAddressLine2(suggestion.addressLine2 ?? '')
    setAddressLine3(suggestion.addressLine3 ?? '')
    setLocality(suggestion.locality ?? '')
    setProvince(suggestion.province ?? '')
    setPostalCode(suggestion.postalCode ?? '')
    setCountryCode(suggestion.countryCode)
    setCoordinates(suggestion.coordinates)
    setProgrammaticChangeVersion(version => version + 1)
  }

  return <div className="form-grid">
    <label><Phrase source={"Label *"} /><input name="label" required={requiredFields} maxLength={80} defaultValue={value?.label ?? ''} autoFocus={autoFocusFirstField} data-dialog-autofocus={autoFocusFirstField ? true : undefined} /></label>
    <AddressAutocomplete value={addressLine1} locality={locality} countryCode={countryCode || 'ES'} required={requiredFields} idPrefix={autocompleteId} getCsrfToken={getCsrfToken}
      onTextChange={next => { setAddressLine1(next); if (coordinates) setCoordinates(null) }} onSelect={applySuggestion} />
    <label><Phrase source={"Address line 2"} /><input name="addressLine2" maxLength={200} value={addressLine2} onChange={event => setAddressLine2(event.target.value)} /></label>
    <label><Phrase source={"Address line 3"} /><input name="addressLine3" maxLength={200} value={addressLine3} onChange={event => setAddressLine3(event.target.value)} /></label>
    <label><Phrase source={"City"} /><input name="locality" maxLength={120} value={locality} onChange={event => { setLocality(event.target.value); if (coordinates) setCoordinates(null) }} /></label>
    <label><Phrase source={"Province"} /><input name="province" maxLength={120} value={province} onChange={event => setProvince(event.target.value)} /></label>
    <label><Phrase source={"Postal code"} /><input name="postalCode" maxLength={32} pattern="[A-Za-z0-9 -]*" value={postalCode} onChange={event => setPostalCode(event.target.value)} /></label>
    <label><Phrase source={"Country"} /><select name={countryFieldName} value={countryCode} onChange={event => { setCountryCode(event.target.value); if (coordinates) setCoordinates(null) }}><option value=""><Phrase source={"Select a country (optional)"} /></option>{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label>
    <label className="checkbox-label" htmlFor={primaryId}><input id={primaryId} name="isPrimary" type="checkbox" defaultChecked={value?.isPrimary ?? false} /> <Phrase source={"Primary"} /></label>
    <div className="address-coordinate-editor"><Suspense fallback={<p role="status"><Phrase source={"Loading coordinate editor…"} /></p>}><CoordinateEditor value={coordinates} onChange={setCoordinates} tileLayerUrl={mapTiles.tileLayerUrl} tileAttribution={mapTiles.tileAttribution} idPrefix={`address-coordinates-${primaryId}`} /></Suspense></div>
  </div>
}

function AddressReadOnlyCard({ address, countryName, onEdit, onDelete, disabled }: { address: CustomerAddress; countryName: string; onEdit: (trigger: HTMLButtonElement) => void; onDelete: (trigger: HTMLButtonElement) => void; disabled: boolean }) {
  const { t } = useLocalization()
  return <li className="record-card address-card">
    <div className="address-readonly">
      <div className="address-card-header"><h4 className="address-label">{address.label ?? t('customer.addressDefaultLabel')}</h4>{address.isPrimary && <span className="status-pill status-active"><Phrase source={"Primary"} /></span>}</div>
      <address className="address-lines">
         {(address.addressLine1 || address.addressLine2 || address.addressLine3) && <div className="address-lines-column">
           {address.addressLine1 && <div>{address.addressLine1}</div>}
           {address.addressLine2 && <div>{address.addressLine2}</div>}
           {address.addressLine3 && <div>{address.addressLine3}</div>}
         </div>}
         {(address.locality || address.province || address.postalCode || address.countryCode) && <div className="address-lines-column">
           {address.locality && <div><span className="address-field-name"><Phrase source={"City:"} /></span> {address.locality}</div>}
           {address.province && <div><span className="address-field-name"><Phrase source={"Province:"} /></span> {address.province}</div>}
           {address.postalCode && <div><span className="address-field-name"><Phrase source={"Postal code:"} /></span> {address.postalCode}</div>}
           {address.countryCode && <div><span className="address-field-name"><Phrase source={"Country:"} /></span> {countryName || address.countryCode}</div>}
         </div>}
      </address>
       <div className="record-actions address-actions"><button type="button" disabled={disabled} title={disabled ? t('navigation.addressEdit') : undefined} aria-describedby={disabled ? ADDRESS_EDITING_HELP_ID : undefined} onClick={event => onEdit(event.currentTarget)}><Phrase source={"Edit address"} /></button><button type="button" className="danger-action" disabled={disabled} title={disabled ? t('navigation.addressEdit') : undefined} aria-describedby={disabled ? ADDRESS_EDITING_HELP_ID : undefined} onClick={event => onDelete(event.currentTarget)}><Phrase source={"Delete address"} /></button></div>
    </div>
  </li>
}

function AddressEditCard({ address, countries, onSubmit, onCancel, onDelete, onDirtyChange, isSubmitting, returnFocus, getCsrfToken }: { address: CustomerAddress; countries: { code: string; name: string }[]; onSubmit: (event: FormEvent<HTMLFormElement>) => void; onCancel: (returnFocus?: HTMLElement | null) => void; onDelete: () => void; onDirtyChange: (form: HTMLFormElement) => void; isSubmitting: boolean; returnFocus?: HTMLElement | null; getCsrfToken: () => Promise<string> }) {
  const { t, phrase } = useLocalization()
  const formRef = useRef<HTMLFormElement>(null)
  return <EntityFormDialog open size="md" title={phrase('Edit address')} description={phrase('Update the address without changing its customer.')} isSubmitting={isSubmitting} returnFocus={returnFocus} onRequestClose={onCancel}>
    <form ref={formRef} className="address-edit-form" aria-busy={isSubmitting} onSubmit={onSubmit} onChange={event => onDirtyChange(event.currentTarget)}>
      <AddressFields value={address} countries={countries} autoFocusFirstField getCsrfToken={getCsrfToken} onProgrammaticChange={() => { if (formRef.current) onDirtyChange(formRef.current) }} />
      <div className="record-actions address-actions"><button type="submit" disabled={isSubmitting}>{isSubmitting ? t('customer.addressSaving') : phrase('Save address')}</button><button type="button" className="secondary-button" disabled={isSubmitting} onClick={event => onCancel(event.currentTarget)}><Phrase source={"Cancel"} /></button><button type="button" className="danger-action" disabled title={t('navigation.addressEdit')} aria-describedby={ADDRESS_EDITING_HELP_ID} onClick={onDelete}><Phrase source={"Delete address"} /></button></div>
    </form>
  </EntityFormDialog>
}

function ContactsSection({ contacts, total, page, query, loading, error, formMode, editingContact, submitting, deleteSubmitting, onQueryChange, onPageChange, onStartCreate, onStartEdit, onCancel, onCreate, onUpdate, onDelete, onDirtyChange }: {
  contacts: Contact[]; total: number | null; page: number; query: string; loading: boolean; error: string | null;
  formMode: 'create' | 'edit' | null; editingContact: Contact | null; submitting: boolean; deleteSubmitting: boolean;
  onQueryChange: (value: string) => void; onPageChange: (value: number) => void; onStartCreate: () => void; onStartEdit: (contact: Contact) => void;
  onCancel: (returnFocus?: HTMLElement | null) => void; onCreate: (event: FormEvent<HTMLFormElement>) => void; onUpdate: (event: FormEvent<HTMLFormElement>) => void;
  onDelete: (contact: Contact, returnFocus?: HTMLButtonElement) => void; onDirtyChange: (form: HTMLFormElement) => void
}) {
  const { t, phrase, formatNumber } = useLocalization()
  const pageCount = Math.max(1, Math.ceil((total ?? 0) / DETAIL_PAGE_SIZE))
  const addContactButtonRef = useRef<HTMLButtonElement>(null)
  const formTriggerRef = useRef<HTMLElement | null>(null)
  const wasCreateFormOpen = useRef(false)

  useEffect(() => {
    if (formMode === 'create') {
      wasCreateFormOpen.current = true
      return
    }
    if (wasCreateFormOpen.current) {
      wasCreateFormOpen.current = false
      addContactButtonRef.current?.focus()
    }
  }, [formMode])

  const navigationBlocked = formMode !== null

  return <section className="address-section" aria-labelledby="contacts-title">
    <div className="section-heading"><div><h3 id="contacts-title"><Phrase source={"Contacts"} /></h3><p className="page-description"><Phrase source={"Shared people associated with this customer."} /></p></div></div>
    <div className="customer-filters"><label><Phrase source={"Search contacts"} /><input aria-label={phrase('Search contacts')} value={query} maxLength={100} disabled={navigationBlocked || submitting || deleteSubmitting} title={navigationBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationBlocked ? ADDRESS_EDITING_HELP_ID : undefined} onChange={event => onQueryChange(event.target.value)} /></label></div>
    {loading && <p role="status"><Phrase source={"Loading contacts…"} /></p>}
    {error && <p role="alert" className="feedback error-feedback">{error}</p>}
    {!loading && !error && total === 0 && <p role="status" className="empty-state"><Phrase source={"No contacts found."} /></p>}
    {contacts.length > 0 && <ul className="record-list">{contacts.map(contact => <li className="record-card" key={contact.id}>
      <div className="form-grid contact-readonly-grid">{contact.name && <div aria-describedby={`contact-${contact.id}-name-label`}><span id={`contact-${contact.id}-name-label`} className="visually-hidden"><Phrase source={"Name"} /></span><h4>{contact.name}</h4></div>}{contact.role && <div aria-describedby={`contact-${contact.id}-role-label`}><span id={`contact-${contact.id}-role-label`} className="visually-hidden"><Phrase source={"Role / Job title"} /></span><p>{contact.role}</p></div>}{contact.email && <div aria-describedby={`contact-${contact.id}-email-label`}><span id={`contact-${contact.id}-email-label`} className="visually-hidden"><Phrase source={"Email"} /></span><p><a className="contact-email-link" href={`mailto:${contact.email}`}>{contact.email}</a></p></div>}{contact.phone && <div aria-describedby={`contact-${contact.id}-phone-label`}><span id={`contact-${contact.id}-phone-label`} className="visually-hidden"><Phrase source={"Phone"} /></span><p>{contact.phone}</p></div>}</div>
      <div className="record-actions"><button type="button" onClick={event => { formTriggerRef.current = event.currentTarget; onStartEdit(contact) }} disabled={navigationBlocked || submitting || deleteSubmitting} title={navigationBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationBlocked ? ADDRESS_EDITING_HELP_ID : undefined}><Phrase source={"Edit contact"} /></button><button type="button" className="danger-action" onClick={event => onDelete(contact, event.currentTarget)} disabled={navigationBlocked || submitting || deleteSubmitting} title={navigationBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationBlocked ? ADDRESS_EDITING_HELP_ID : undefined}><Phrase source={"Delete contact"} /></button></div>
    </li>)}</ul>}
    {total !== null && <div className="list-footer"><span>{t(total === 1 ? 'customer.contactCount.one' : 'customer.contactCount.many', { count: formatNumber(total) })}</span>{pageCount > 1 && <Pagination ariaLabel={phrase('Contact pagination')} page={page} pageCount={pageCount} disabled={navigationBlocked || loading || submitting || deleteSubmitting} onPageChange={onPageChange} />}</div>}
    {!formMode && <button ref={addContactButtonRef} type="button" className="secondary-button address-create-toggle" onClick={event => { formTriggerRef.current = event.currentTarget; onStartCreate() }} disabled={submitting || deleteSubmitting}><Phrase source={"Add contact"} /></button>}
    <EntityFormDialog open={formMode !== null} size="md" title={phrase(formMode === 'create' ? 'Create contact' : 'Edit contact')} description={phrase('Shared contact details for this customer.')} isSubmitting={submitting} returnFocus={formTriggerRef.current} onRequestClose={() => onCancel(formTriggerRef.current)}>
      {formMode && <form key={`${formMode}-${editingContact?.id ?? 'new'}`} className="customer-form" onSubmit={formMode === 'create' ? onCreate : onUpdate} onChange={event => onDirtyChange(event.currentTarget)}>
        <fieldset><legend>{phrase(formMode === 'create' ? 'Contact details' : 'Edit contact details')}</legend><div className="form-grid contact-form-grid"><label><Phrase source={"Name"} /><input name="name" required maxLength={150} defaultValue={editingContact?.name ?? ''} data-dialog-autofocus /></label><label><Phrase source={"Role / Job title"} /><input name="role" maxLength={100} defaultValue={editingContact?.role ?? ''} /></label><label><Phrase source={"Email"} /><input name="email" type="email" maxLength={254} defaultValue={editingContact?.email ?? ''} /></label><label><Phrase source={"Phone"} /><input name="phone" maxLength={40} defaultValue={editingContact?.phone ?? ''} /></label></div></fieldset>
        <div className="record-actions"><button type="submit" disabled={submitting}>{submitting ? phrase('Saving…') : phrase('Save contact')}</button><button type="button" className="secondary-button" onClick={event => onCancel(event.currentTarget)} disabled={submitting}><Phrase source={"Cancel"} /></button></div>
      </form>}
    </EntityFormDialog>
  </section>
}

function CommercialGroupSelect({ groups, loading, error, currentGroupId, defaultValue = '', onRetry }: { groups: CommercialGroup[]; loading: boolean; error: string | null; currentGroupId?: string | null; defaultValue?: string; onRetry: () => void }) {
  const hasCurrentGroup = Boolean(currentGroupId && !groups.some(group => group.id === currentGroupId))
  return <div className="commercial-group-field">
    <label><Phrase source={"Commercial Group"} /><select name="commercialGroupId" defaultValue={defaultValue} aria-describedby={error ? 'commercial-group-catalog-error' : undefined}><option value=""><Phrase source={"Without group"} /></option>{hasCurrentGroup && <option value={currentGroupId as string}><Phrase source={"Current group (catalog unavailable)"} /></option>}{groups.map(group => <option key={group.id} value={group.id}>{group.name}</option>)}</select></label>
    {loading && <span className="field-hint" role="status"><Phrase source={"Loading commercial groups…"} /></span>}
    {error && <span id="commercial-group-catalog-error" className="field-error" role="alert">{error} <button type="button" className="link-button inline-action" onClick={onRetry}><Phrase source={"Retry"} /></button></span>}
  </div>
}

function CustomerArea({ locationPath, navigate, forceNavigate, readProblem, role, currentUserId, creationLock, activityOperationPending, commitmentEditing, commitmentOperationPending, onAddressEditingChange, onGeneralEditingChange, onActivityEditingChange, onActivityOperationPendingChange, onCommitmentEditingChange, onCommitmentOperationPendingChange, onCreationLockChange }: { locationPath: string; navigate: (path: string) => boolean; forceNavigate: (path: string, replace?: boolean) => void; readProblem: (response: Response) => Promise<string>; role: User['role']; currentUserId: string; creationLock: boolean; activityOperationPending: boolean; commitmentEditing: boolean; commitmentOperationPending: boolean; onAddressEditingChange: (editing: boolean) => void; onGeneralEditingChange: (editing: boolean) => void; onActivityEditingChange: (editing: boolean) => void; onActivityOperationPendingChange: (pending: boolean) => void; onCommitmentEditingChange: (editing: boolean) => void; onCommitmentOperationPendingChange: (pending: boolean) => void; onCreationLockChange: (locked: boolean) => void }) {
  const { t, phrase, formatNumber, formatCountryName } = useLocalization()
  const cacheContext = cacheContextKey(currentUserId, role)
  const [items, setItems] = useState<CustomerListItem[]>([])
  const [total, setTotal] = useState(0)
  const [query, setQuery] = useState('')
  const [locality, setLocality] = useState('')
  const [countryCode, setCountryCode] = useState('')
  const [activeFilter, setActiveFilter] = useState('')
  const [groupFilter, setGroupFilter] = useState('')
  const [sort, setSort] = useState('legalName')
  const [page, setPage] = useState(1)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [selected, setSelected] = useState<Customer | null>(null)
  const [etag, setEtag] = useState<string | null>(null)
  const [countries, setCountries] = useState<{ code: string; name: string }[]>([])
  const [commercialGroups, setCommercialGroups] = useState<CommercialGroup[]>([])
  const [commercialGroupFilterOptions, setCommercialGroupFilterOptions] = useState<CommercialGroup[]>([])
  const [commercialGroupsLoading, setCommercialGroupsLoading] = useState(false)
  const [commercialGroupsError, setCommercialGroupsError] = useState<string | null>(null)
  const [commercialGroupFilterLoading, setCommercialGroupFilterLoading] = useState(false)
  const [commercialGroupFilterError, setCommercialGroupFilterError] = useState<string | null>(null)
  const [groupCatalogReload, setGroupCatalogReload] = useState(0)
  const [detailTab, setDetailTab] = useState<CustomerTab>('general')
  const [generalFormOpen, setGeneralFormOpen] = useState(false)
  const [contacts, setContacts] = useState<Contact[]>([])
  const [contactsTotal, setContactsTotal] = useState<number | null>(null)
  const [{ total: contactCount, revision: contactCountRevision }, setContactCount] =
    useState<{ total: number | null; revision: number }>({ total: null, revision: 0 })
  const [contactsPage, setContactsPage] = useState(1)
  const [contactsQuery, setContactsQuery] = useState('')
  const [contactsAppliedQuery, setContactsAppliedQuery] = useState('')
  const [addressesPage, setAddressesPage] = useState(1)
  const [contactsLoading, setContactsLoading] = useState(false)
  const [contactsError, setContactsError] = useState<string | null>(null)
  const [contactFormMode, setContactFormMode] = useState<'create' | 'edit' | null>(null)
  const [editingContact, setEditingContact] = useState<Contact | null>(null)
  const [contactSubmitting, setContactSubmitting] = useState(false)
  const [contactDeleteSubmitting, setContactDeleteSubmitting] = useState(false)
  const [deleteDialogOpen, setDeleteDialogOpen] = useState(false)
  const [confirmationDialog, setConfirmationDialog] = useState<ConfirmationDialogConfig | null>(null)
  const [deleteSubmitting, setDeleteSubmitting] = useState(false)
  const [addressSubmitting, setAddressSubmitting] = useState(false)
  const [addressUpdatingId, setAddressUpdatingId] = useState<string | null>(null)
  const [customerSubmitting, setCustomerSubmitting] = useState(false)
  const [editingAddressId, setEditingAddressId] = useState<string | null>(null)
  const [addressEditDirty, setAddressEditDirty] = useState(false)
  const [addAddressOpen, setAddAddressOpen] = useState(false)
  const addressCreateInFlight = useRef(false)
  const addressUpdateInFlight = useRef(false)
  const customerCreateInFlight = useRef(false)
  const customerUpdateInFlight = useRef(false)
  const groupCatalogRequestId = useRef(0)
  const commercialGroupFilterRequestId = useRef(0)
  const commercialGroupFilterAbort = useRef<AbortController | null>(null)
  const customerListRequestId = useRef(0)
  const customerLoadRequestId = useRef(0)
  const contactsRequestId = useRef(0)
  const selectedCustomerRef = useRef<Customer | null>(null)
  const customerEtagRef = useRef<string | null>(null)
  const locationPathRef = useRef(locationPath)
  const generalFormDirtyRef = useRef(false)
  const generalFormBaseline = useRef<string | null>(null)
  const addressEditDirtyRef = useRef(false)
  const contactFormDirtyRef = useRef(false)
  const contactFormBaseline = useRef<string | null>(null)
  const previousLocationPath = useRef(locationPath)
  const route = getPathWithoutQuery(locationPath)
  const customerId = customerIdFromPath(locationPath)
  const customerFromAssistant = isFromAssistant(locationPath)
  const selectedCustomerHeading = useSelectedRecordFocus(customerFromAssistant && selected?.id === customerId ? selected?.id : null)
  const isList = route === '/customers'
  const isCreate = route === '/customers/new'
  const isDetail = customerId !== undefined
  const searchParams = useMemo(() => new URLSearchParams(locationPath.split('?')[1] ?? ''), [locationPath])
  const confirmationResolver = useRef<((confirmed: boolean) => void) | null>(null)
  const addAddressButtonRef = useRef<HTMLButtonElement>(null)
  const addressEditTriggerRef = useRef<HTMLButtonElement | null>(null)
  const generalEditTriggerRef = useRef<HTMLElement | null>(null)
  const wasAddAddressOpen = useRef(false)
  const previousRoute = useRef(route)
  const addressEditActive = editingAddressId !== null || addAddressOpen
  // Creation is a strict navigation lock. An edit form follows the shared
  // dirty-draft guard instead, so opening an unchanged contact does not make
  // the surrounding customer navigation unavailable.
  const navigationBlocked = creationLock || activityOperationPending || commitmentOperationPending || addAddressOpen || addressSubmitting || Boolean(addressUpdatingId) || contactFormMode === 'create' || contactSubmitting || contactDeleteSubmitting

  useEffect(() => {
    onCreationLockChange(isCreate || addAddressOpen || contactFormMode === 'create')
    return () => onCreationLockChange(false)
  }, [isCreate, addAddressOpen, contactFormMode, onCreationLockChange])

  locationPathRef.current = locationPath

  const setGeneralFormDirtyState = (dirty: boolean) => {
    if (generalFormDirtyRef.current === dirty) return
    generalFormDirtyRef.current = dirty
    onGeneralEditingChange(dirty)
  }

  const setContactFormDirtyState = (dirty: boolean) => {
    if (contactFormDirtyRef.current === dirty) return
    contactFormDirtyRef.current = dirty
    onGeneralEditingChange(dirty)
  }

  const contactFormValues = (value: FormData | Contact | null) => {
    if (!value) return { name: '', role: null, email: null, phone: null }
    if (value instanceof FormData) return {
      name: String(value.get('name') ?? ''),
      role: optionalFormValue(value, 'role'),
      email: optionalFormValue(value, 'email'),
      phone: optionalFormValue(value, 'phone')
    }
    return { name: value.name, role: value.role ?? null, email: value.email ?? null, phone: value.phone ?? null }
  }

  const updateContactFormDirty = (formElement: HTMLFormElement) => {
    if (contactFormBaseline.current === null) return
    setContactFormDirtyState(JSON.stringify(contactFormValues(new FormData(formElement))) !== contactFormBaseline.current)
  }

  const resetContactForm = (contact: Contact | null = null) => {
    contactFormBaseline.current = JSON.stringify(contactFormValues(contact))
    setContactFormDirtyState(false)
  }

  const resetGeneralFormBaseline = (customer: Customer | null) => {
    generalFormBaseline.current = customer ? JSON.stringify(readGeneralFormValues(customer)) : null
    setGeneralFormDirtyState(false)
  }

  const setAddressEditDirtyState = (dirty: boolean) => {
    addressEditDirtyRef.current = dirty
    setAddressEditDirty(dirty)
    onGeneralEditingChange(dirty)
  }

  const updateAddressEditDirty = (formElement: HTMLFormElement) => {
    if (!editingAddressId) return
    const address = selectedCustomerRef.current?.addresses.find(item => item.id === editingAddressId)
    if (!address) return
    setAddressEditDirtyState(JSON.stringify(addressFormSnapshot(new FormData(formElement))) !== JSON.stringify(addressFormSnapshot(address)))
  }

  const updateGeneralFormDirty = (formElement: HTMLFormElement) => {
    if (generalFormBaseline.current === null) return
    const current = JSON.stringify(readGeneralFormValues(new FormData(formElement)))
    setGeneralFormDirtyState(current !== generalFormBaseline.current)
  }

  const setCurrentCustomer = (customer: Customer | null, currentEtag: string | null) => {
    const customerChanged = selectedCustomerRef.current?.id !== customer?.id
    selectedCustomerRef.current = customer
    customerEtagRef.current = currentEtag
    setSelected(customer)
    setEtag(currentEtag)
    resetGeneralFormBaseline(customer)
    if (!customer || customerChanged) {
      setContacts([])
      setContactsTotal(null)
      setContactCount(count => ({ total: null, revision: count.revision + 1 }))
      setContactsLoading(false)
      setContactsPage(1)
      setContactsQuery('')
      setContactsAppliedQuery('')
      setAddressesPage(1)
      setEditingContact(null)
      setContactFormMode(null)
      setContactsError(null)
      resetContactForm()
    }
  }

  const currentDetail = () => {
    const customer = selectedCustomerRef.current
    const currentEtag = customerEtagRef.current
    if (!customer || !currentEtag || customerIdFromPath(locationPathRef.current) !== customer.id) return null
    return { customer, etag: currentEtag }
  }

  const isCurrentCustomerLoad = (id: string, requestId: number) =>
    customerLoadRequestId.current === requestId && customerIdFromPath(locationPathRef.current) === id

  const requestConfirmation = (config: ConfirmationDialogConfig) => {
    if (confirmationResolver.current) return Promise.resolve(false)
    return new Promise<boolean>(resolve => {
      confirmationResolver.current = resolve
      setConfirmationDialog(config)
    })
  }

  const settleConfirmation = (confirmed: boolean) => {
    const resolve = confirmationResolver.current
    confirmationResolver.current = null
    setConfirmationDialog(null)
    resolve?.(confirmed)
  }

  const closeGeneralForm = async (returnFocus?: HTMLElement | null) => {
    if (customerUpdateInFlight.current) return
    if (generalFormDirtyRef.current && !await requestConfirmation({ title: t('navigation.customerDiscardTitle'), description: t('navigation.customerDiscardDescription'), confirmLabel: t('common.discardChanges'), returnFocus })) return
    setGeneralFormOpen(false)
    resetGeneralFormBaseline(selectedCustomerRef.current)
  }

  const openGeneralForm = (trigger?: HTMLElement | null) => {
    generalEditTriggerRef.current = trigger ?? null
    resetGeneralFormBaseline(selectedCustomerRef.current)
    setGeneralFormOpen(true)
  }

  useEffect(() => {
    if (previousLocationPath.current !== locationPath) {
      const previousCustomerId = customerIdFromPath(previousLocationPath.current)
      const nextCustomerId = customerIdFromPath(locationPath)
      const previousTab = new URLSearchParams(previousLocationPath.current.split('?')[1] ?? '').get('tab') ?? 'general'
      const nextTab = new URLSearchParams(locationPath.split('?')[1] ?? '').get('tab') ?? 'general'
      previousLocationPath.current = locationPath
      resetGeneralFormBaseline(previousCustomerId !== undefined && previousCustomerId === nextCustomerId
        ? selectedCustomerRef.current
        : null)
      if (previousCustomerId !== undefined && previousCustomerId === nextCustomerId && previousTab === 'contacts' && previousTab !== nextTab) {
        setContactFormMode(null)
        setEditingContact(null)
        resetContactForm()
      }
    }
  }, [locationPath])

  useEffect(() => {
    if (previousRoute.current !== route) {
      previousRoute.current = route
      settleConfirmation(false)
    }
  }, [route])

  useEffect(() => {
    onAddressEditingChange(navigationBlocked)
  }, [navigationBlocked, onAddressEditingChange])

  useEffect(() => () => onAddressEditingChange(false), [onAddressEditingChange])

  useEffect(() => () => onGeneralEditingChange(false), [onGeneralEditingChange])
  useEffect(() => () => onActivityEditingChange(false), [onActivityEditingChange])
  useEffect(() => () => { onCommitmentEditingChange(false); onCommitmentOperationPendingChange(false) }, [onCommitmentEditingChange, onCommitmentOperationPendingChange])

  useEffect(() => () => {
    const resolve = confirmationResolver.current
    confirmationResolver.current = null
    resolve?.(false)
  }, [])

  useEffect(() => {
    setQuery(searchParams.get('q') ?? '')
    setLocality(searchParams.get('locality') ?? '')
    setCountryCode(searchParams.get('countryCode') ?? '')
    setActiveFilter(searchParams.get('isActive') ?? '')
    setGroupFilter(searchParams.get('withoutGroup') === 'true' ? WITHOUT_GROUP_FILTER : searchParams.get('groupId') ?? '')
    setSort(searchParams.get('sort') ?? 'legalName')
    setPage(Math.max(1, Number(searchParams.get('page') ?? '1') || 1))
    setDetailTab(searchParams.get('tab') === 'addresses' ? 'addresses' : searchParams.get('tab') === 'contacts' ? 'contacts' : searchParams.get('tab') === 'activities' ? 'activities' : searchParams.get('tab') === 'commitments' ? 'commitments' : 'general')
  }, [searchParams])

  useEffect(() => {
    const requestedTab = searchParams.get('tab') ?? 'general'
    if (!isDetail || requestedTab !== 'general') {
      setGeneralFormOpen(false)
      return
    }
  }, [isDetail, searchParams])

  const customerListStateMatchesRoute = isList
    && query === (searchParams.get('q') ?? '')
    && locality === (searchParams.get('locality') ?? '')
    && countryCode === (searchParams.get('countryCode') ?? '')
    && activeFilter === (searchParams.get('isActive') ?? '')
    && groupFilter === (searchParams.get('withoutGroup') === 'true' ? WITHOUT_GROUP_FILTER : searchParams.get('groupId') ?? '')
    && sort === (searchParams.get('sort') ?? 'legalName')
    && page === Math.max(1, Number(searchParams.get('page') ?? '1') || 1)

  useEffect(() => {
    const customerRoute = isList || isCreate || isDetail
    if (!customerRoute) return

    const requestId = ++groupCatalogRequestId.current
    const catalogKey = queryKey(cacheContext, 'commercial-groups:catalog', { pageSize: 100 })
    const cachedCatalog = serverStateCache.getState<CommercialGroup[]>(catalogKey)
    if (cachedCatalog.data) { setCommercialGroups(cachedCatalog.data); setCommercialGroupFilterOptions(cachedCatalog.data.slice(0, 25)); setCommercialGroupsLoading(cachedCatalog.refreshing) }
    else setCommercialGroupsLoading(true)
    setCommercialGroupsError(null)

    const loadGroupCatalog = async () => {
      try {
        const key = catalogKey
        const result = await serverStateCache.ensure(key, async signal => {
          const firstResponse = await fetch('/api/v1/commercial-groups?page=1&pageSize=100', { credentials: 'include', cache: 'no-store', signal })
          if (!firstResponse.ok) throw new ServerQueryError(firstResponse.status, await readProblem(firstResponse))
          const firstPage = await firstResponse.json() as { items: CommercialGroup[]; pageSize: number; total: number }
          const pageSize = Math.max(1, firstPage.pageSize || 100)
          const totalPages = Math.max(1, Math.ceil(firstPage.total / pageSize))
          const groups = [...firstPage.items]
          for (let nextPage = 2; nextPage <= totalPages; nextPage += 1) {
            const response = await fetch(`/api/v1/commercial-groups?page=${nextPage}&pageSize=${pageSize}`, { credentials: 'include', cache: 'no-store', signal })
            if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
            const page = await response.json() as { items: CommercialGroup[] }
            groups.push(...page.items)
          }
          return groups
        })

        if (groupCatalogRequestId.current !== requestId) return
        setCommercialGroups(result ?? [])
        setCommercialGroupFilterOptions((result ?? []).slice(0, 25))
        setCommercialGroupsLoading(false)
      } catch (reason) {
        if (groupCatalogRequestId.current !== requestId) return
        if (isAccessFailure(reason)) { setCommercialGroups([]); setCommercialGroupFilterOptions([]) }
        setCommercialGroupsLoading(false)
        setCommercialGroupsError(localizedFailureMessage(reason, t))
      }
    }

    void loadGroupCatalog()
    return () => { groupCatalogRequestId.current += 1 }
  }, [cacheContext, isList, isCreate, isDetail, groupCatalogReload])

  const csrf = useCallback(async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error(t('error.csrfTokenUnavailable'))
    return (await response.json() as { token: string }).token
  }, [])

  const customerListKey = () => queryKey(cacheContext, 'customers:list', { page, pageSize: 25, q: query.trim(), locality: locality.trim(), countryCode, isActive: activeFilter, groupId: groupFilter, sort, direction: 'asc' })

  const hydrateCustomerList = () => {
    const cached = serverStateCache.getState<{ items: CustomerListItem[]; total: number }>(customerListKey())
    if (!cached.data) return false
    setItems(cached.data.items)
    setTotal(cached.data.total)
    setLoading(false)
    setError(null)
    return true
  }

  const loadList = async () => {
    const requestId = ++customerListRequestId.current
    const key = queryKey(cacheContext, 'customers:list', { page, pageSize: 25, q: query.trim(), locality: locality.trim(), countryCode, isActive: activeFilter, groupId: groupFilter, sort, direction: 'asc' })
    const cached = serverStateCache.getState<{ items: CustomerListItem[]; total: number }>(key)
    if (cached.data) { setItems(cached.data.items); setTotal(cached.data.total); setLoading(false) }
    else setLoading(true)
    setError(null)
    try {
      const params = new URLSearchParams({ page: String(page), pageSize: '25', sort, direction: 'asc' })
      if (query.trim()) params.set('q', query.trim())
      if (locality.trim()) params.set('locality', locality.trim())
      if (countryCode) params.set('countryCode', countryCode)
      if (activeFilter) params.set('isActive', activeFilter)
      if (groupFilter === WITHOUT_GROUP_FILTER) params.set('withoutGroup', 'true')
      else if (groupFilter) params.set('groupId', groupFilter)
      const result = await serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/customers?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        const value = await response.json() as { items: CustomerListItem[]; total?: number; totalCount?: number }
        return { items: value.items, total: value.total ?? value.totalCount ?? 0 }
      })
      if (requestId !== customerListRequestId.current || !isList) return
      if (result) { setItems(result.items); setTotal(result.total) }
      setLoading(false)
    } catch (reason) {
      if (requestId !== customerListRequestId.current || !isList) return
      if (isAccessFailure(reason)) { setItems([]); setTotal(0) }
      setLoading(false); setError(localizedFailureMessage(reason, t))
    }
  }

  const loadCustomer = async (id: string) => {
    const requestId = ++customerLoadRequestId.current
    const key = queryKey(cacheContext, 'customer:detail', { id })
    const cached = serverStateCache.getState<{ customer: Customer; etag: string | null }>(key)
    if (cached.data) { setCurrentCustomer(cached.data.customer, cached.data.etag); setLoading(cached.refreshing) }
    else { setCurrentCustomer(null, null); setLoading(true) }
    setError(null)
    try {
      const result = await serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/customers/${id}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return { customer: await response.json() as Customer, etag: response.headers.get('ETag') }
      })
      if (!result || !isCurrentCustomerLoad(id, requestId)) return
      setCurrentCustomer(result.customer, result.etag)
      setEditingAddressId(null)
      setAddressEditDirtyState(false)
    } catch (reason) {
      if (isCurrentCustomerLoad(id, requestId)) {
        if (isAccessFailure(reason)) setCurrentCustomer(null, null)
        setError([403, 404].some(status => reason instanceof ServerQueryError && reason.status === status)
          ? t('assistant.recordUnavailable') : localizedFailureMessage(reason, t))
      }
    } finally {
      if (isCurrentCustomerLoad(id, requestId)) setLoading(false)
    }
  }

  const loadContacts = async (id: string, requestedPage = contactsPage, requestedQuery = contactsAppliedQuery) => {
    const requestId = ++contactsRequestId.current
    const filter = requestedQuery.trim()
    const key = queryKey(cacheContext, 'contacts:list', { customerId: id, page: requestedPage, pageSize: DETAIL_PAGE_SIZE, q: filter })
    const cached = serverStateCache.getState<{ items: Contact[]; total: number; page: number }>(key)
    if (cached.data) { setContacts(cached.data.items); setContactsTotal(cached.data.total); setContactsPage(cached.data.page); setContactsLoading(cached.refreshing) }
    else { setContacts([]); setContactsTotal(null); setContactsLoading(true) }
    setContactsError(null)
    try {
      const params = new URLSearchParams({ page: String(requestedPage), pageSize: String(DETAIL_PAGE_SIZE) })
      if (filter) params.set('q', filter)
      const result = await serverStateCache.ensure(key, async signal => {
        const response = await fetch(`/api/v1/customers/${id}/contacts?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        const value = await response.json() as { items: Contact[]; total: number }
        return { items: value.items, total: value.total, page: requestedPage }
      })
      if (!result) return
      if (contactsRequestId.current !== requestId || customerIdFromPath(locationPathRef.current) !== id) return
      if (!filter) setContactCount(count => ({ ...count, total: result.total }))
      const availablePageCount = Math.max(1, Math.ceil(result.total / DETAIL_PAGE_SIZE))
      if (requestedPage > availablePageCount) {
        void loadContacts(id, availablePageCount, requestedQuery)
        return
      }
      setContacts(result.items)
      setContactsTotal(result.total)
      setContactsPage(availablePageCount === 1 ? 1 : requestedPage)
    } catch (reason) {
      if (contactsRequestId.current === requestId && customerIdFromPath(locationPathRef.current) === id) {
        setContactsTotal(null)
        if (!filter || isAccessFailure(reason)) setContactCount(count => ({ total: null, revision: count.revision + 1 }))
        if (isAccessFailure(reason)) {
          setContacts([])
          setContactsPage(1)
        }
        setContactsError(localizedFailureMessage(reason, t))
      }
    } finally {
      if (contactsRequestId.current === requestId && customerIdFromPath(locationPathRef.current) === id) setContactsLoading(false)
    }
  }

  useEffect(() => {
    const customerRoute = isList || isCreate || isDetail
    if (!customerRoute) return
    void fetch('/api/v1/reference/countries', { credentials: 'include', cache: 'no-store' }).then(async response => {
      if (!response.ok) return
      const result = await response.json() as unknown
      if (Array.isArray(result)) setCountries(result as { code: string; name: string }[])
    }).catch(() => undefined)
  }, [isList, isCreate, isDetail])

  useEffect(() => {
    if (!isList) return
    if (!customerListStateMatchesRoute) return
    const hasCachedData = hydrateCustomerList()
    const timer = window.setTimeout(() => void loadList(), hasCachedData ? 0 : 300)
    return () => {
      window.clearTimeout(timer)
      customerListRequestId.current += 1
    }
  }, [cacheContext, customerListStateMatchesRoute, isList, query, locality, countryCode, activeFilter, groupFilter, sort, page, locationPath])

  useEffect(() => {
    if (!isDetail || !customerId) {
      customerLoadRequestId.current += 1
      setAddAddressOpen(false)
      setAddressEditDirtyState(false)
      if (!isDetail) setCurrentCustomer(null, null)
      return
    }
    setGeneralFormOpen(false)
    setAddAddressOpen(false)
    setAddressEditDirtyState(false)
    contactsRequestId.current += 1
    void loadCustomer(customerId)
    return () => { customerLoadRequestId.current += 1; serverStateCache.cancel(queryKey(cacheContext, 'customer:detail', { id: customerId })) }
  }, [cacheContext, customerId, isDetail])

  const needsContactCount = detailTab !== 'contacts' || contactsAppliedQuery !== ''
  useEffect(() => {
    if (!isDetail || !customerId || selected?.id !== customerId || !needsContactCount || contactCount !== null) return
    const controller = new AbortController()
    void fetch(`/api/v1/customers/${customerId}/contacts?page=1&pageSize=1`, {
      credentials: 'include', cache: 'no-store', signal: controller.signal,
    }).then(async response => {
      if (!response.ok) return
      const { total } = await response.json() as { total: number }
      if (!controller.signal.aborted && customerIdFromPath(locationPathRef.current) === customerId && Number.isInteger(total) && total >= 0) {
        setContactCount(count => count.revision === contactCountRevision && count.total === null ? { ...count, total } : count)
      }
    }).catch(() => undefined)
    return () => controller.abort()
  }, [cacheContext, customerId, isDetail, selected?.id, needsContactCount, contactCount, contactCountRevision])

  useEffect(() => {
    if (!isDetail || !customerId || detailTab !== 'contacts' || !selected || selected.id !== customerId) return
    void loadContacts(customerId, contactsPage, contactsAppliedQuery)
  }, [cacheContext, detailTab, customerId, isDetail, contactsPage, contactsAppliedQuery, selected?.id])

  useEffect(() => {
    if (!isDetail || !customerId || detailTab !== 'contacts' || !selected || selected.id !== customerId) return
    const timer = window.setTimeout(() => {
      setContactsPage(1)
      setContactsAppliedQuery(contactsQuery.trim())
    }, 300)
    return () => window.clearTimeout(timer)
  }, [contactsQuery, detailTab, customerId, isDetail, selected?.id])

  useLayoutEffect(() => {
    if (addAddressOpen) {
      wasAddAddressOpen.current = true
      return
    }
    if (wasAddAddressOpen.current) {
      wasAddAddressOpen.current = false
      addAddressButtonRef.current?.focus()
    }
  }, [addAddressOpen])

  const updateListQuery = (name: string, value: string, targetPage = 1) => {
    const currentParams = new URLSearchParams(window.location.search)
    const values: Record<string, string> = {
      q: currentParams.get('q') ?? query,
      locality: currentParams.get('locality') ?? locality,
      countryCode: currentParams.get('countryCode') ?? countryCode,
      isActive: currentParams.get('isActive') ?? activeFilter,
      commercialGroup: currentParams.get('withoutGroup') === 'true' ? WITHOUT_GROUP_FILTER : currentParams.get('groupId') ?? groupFilter,
      sort: currentParams.get('sort') ?? sort,
    }
    values[name] = value
    const params = new URLSearchParams()
    Object.entries(values).forEach(([key, current]) => {
      if (!current || key === 'commercialGroup') return
      params.set(key, current)
    })
    if (values.commercialGroup === WITHOUT_GROUP_FILTER) params.set('withoutGroup', 'true')
    else if (values.commercialGroup) params.set('groupId', values.commercialGroup)
    if (targetPage > 1) params.set('page', String(targetPage))
    navigate(withQuery('/customers', params))
  }

  const confirmPossibleDuplicate = async (legalName: string, tradeName: string | null, excludeCustomerId?: string, returnFocus?: HTMLElement | null) => {
    const params = new URLSearchParams({ legalName })
    if (tradeName) params.set('tradeName', tradeName)
    if (excludeCustomerId) params.set('excludeCustomerId', excludeCustomerId)
    try {
      const response = await fetch(`/api/v1/customers/duplicate-check?${params.toString()}`, { credentials: 'include', cache: 'no-store' })
      if (!response.ok) return true
      const candidates = await response.json() as { legalName: string }[]
      return candidates.length === 0 || requestConfirmation({ title: t('customer.duplicateWarningTitle', { customer: candidates[0].legalName }), description: t('customer.duplicateWarningDescription'), confirmLabel: t('common.continue'), returnFocus })
    } catch { return true }
  }

  const retryCommercialGroups = () => setGroupCatalogReload(value => value + 1)

  const searchCommercialGroupFilters = useCallback((query: string) => {
    const requestId = ++commercialGroupFilterRequestId.current
    commercialGroupFilterAbort.current?.abort()
    const controller = new AbortController()
    commercialGroupFilterAbort.current = controller
    const key = queryKey(cacheContext, 'commercial-groups:search', { q: query.trim(), pageSize: 25 })
    const cached = serverStateCache.getState<CommercialGroup[]>(key)
    if (cached.data) setCommercialGroupFilterOptions(cached.data)
    setCommercialGroupFilterLoading(!cached.data || cached.refreshing)
    setCommercialGroupFilterError(null)
    const params = new URLSearchParams({ page: '1', pageSize: '25' })
    if (query.trim()) params.set('query', query.trim())
    void serverStateCache.ensure(key, async signal => {
      const response = await fetch(`/api/v1/commercial-groups?${params.toString()}`, { credentials: 'include', cache: 'no-store', signal })
      if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
      const result = await response.json() as { items?: CommercialGroup[] }
      return result.items ?? []
    }, { staleTimeMs: 15_000, signal: controller.signal })
      .then(result => {
        if (commercialGroupFilterRequestId.current !== requestId) return
        if (result) setCommercialGroupFilterOptions(result)
        setCommercialGroupFilterLoading(false)
      })
      .catch(reason => {
        if (commercialGroupFilterRequestId.current !== requestId || (reason instanceof DOMException && reason.name === 'AbortError')) return
        if (isAccessFailure(reason)) setCommercialGroupFilterOptions([])
        setCommercialGroupFilterLoading(false)
        setCommercialGroupFilterError(localizedFailureMessage(reason, t))
      })
  }, [cacheContext, readProblem])

  useEffect(() => () => commercialGroupFilterAbort.current?.abort(), [])

  const groupSelectionError = (groupId: string | null, currentGroupId?: string | null) => {
    if (!groupId) return null
    const isCurrentAssignment = currentGroupId === groupId
    if (isCurrentAssignment && commercialGroupsError) return null
    if (commercialGroupsLoading || commercialGroupsError) return t('customer.groupsNotReady')
    if (!commercialGroups.some(group => group.id === groupId)) return t('customer.groupUnavailable')
    return null
  }

  const createCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (customerCreateInFlight.current) return
    customerCreateInFlight.current = true
    setCustomerSubmitting(true)
    const requestRoute = locationPath
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '')
      const tradeName = String(form.get('tradeName') ?? '').trim() || null
      if (!await confirmPossibleDuplicate(legalName, tradeName, undefined, formElement.querySelector<HTMLButtonElement>('button[type="submit"]'))) return
      const addressDraft = readAddressForm(form)
      if (!addressDraft.coordinatesAreValid) { setError(t('error.coordinatesPairInvalid')); return }
      const address = addressPayload(addressDraft)
      const hasAddressData = Boolean(address.label || address.addressLine1 || address.addressLine2 || address.addressLine3 || address.locality || address.province || address.postalCode || address.countryCode || address.coordinates)
      if (hasAddressData && (!address.label || !address.addressLine1)) { setError(t('error.initialAddressRequired')); return }
      const commercialGroupId = formText(form, 'commercialGroupId') || null
      const selectionError = groupSelectionError(commercialGroupId)
      if (selectionError) { setError(selectionError); return }
      const payload: Record<string, unknown> = { legalName, tradeName, taxIdentifier: form.get('taxIdentifier') || null, taxCountryCode: form.get('taxCountryCode') || 'ES', email: form.get('email') || null, phone: form.get('phone') || null, website: form.get('website') || null, notes: form.get('notes') || null, addresses: hasAddressData ? [{ label: address.label, addressLine1: address.addressLine1, addressLine2: address.addressLine2, addressLine3: address.addressLine3, locality: address.locality, province: address.province, postalCode: address.postalCode, countryCode: address.countryCode, isPrimary: address.isPrimary, coordinates: address.coordinates }] : [] }
      if (commercialGroupId) payload.commercialGroupId = commercialGroupId
      const response = await fetch('/api/v1/customers', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': await csrf(), 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify(payload) })
      if (!response.ok) { setError(await readProblem(response)); return }
      if (locationPathRef.current !== requestRoute) return
      const created = await response.json() as Customer
      const createdEtag = response.headers.get('ETag')
      serverStateCache.set(queryKey(cacheContext, 'customer:detail', { id: created.id }), { customer: created, etag: createdEtag })
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:list'))
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:catalog'))
      setCurrentCustomer(created, createdEtag); onCreationLockChange(false); forceNavigate(`/customers/${created.id}`)
    } catch (reason) { if (locationPathRef.current === requestRoute) setError(localizedFailureMessage(reason, t)) }
    finally { customerCreateInFlight.current = false; setCustomerSubmitting(false) }
  }

  const updateCustomer = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (customerUpdateInFlight.current) return
    const target = currentDetail()
    if (!target) return
    customerUpdateInFlight.current = true
    setCustomerSubmitting(true)
    const requestRoute = locationPath
    const form = new FormData(event.currentTarget); setError(null)
    try {
      const legalName = String(form.get('legalName') ?? '').trim(); const tradeName = String(form.get('tradeName') ?? '').trim() || null
      if ((legalName !== target.customer.legalName || tradeName !== target.customer.tradeName) && !await confirmPossibleDuplicate(legalName, tradeName, target.customer.id)) return
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const commercialGroupId = formText(form, 'commercialGroupId') || null
      const selectionError = groupSelectionError(commercialGroupId, target.customer.commercialGroupId)
      if (selectionError) { setError(selectionError); return }
      const payload: Record<string, unknown> = { legalName: form.get('legalName'), tradeName: form.get('tradeName') || null, taxIdentifier: form.get('taxIdentifier') || null, email: form.get('email') || null, phone: form.get('phone') || null, website: form.get('website') || null, notes: form.get('notes') || null }
      if (commercialGroupId !== null || (target.customer.commercialGroupId ?? null) !== null) payload.commercialGroupId = commercialGroupId
      const csrfToken = await csrf()
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrfToken, 'If-Match': target.etag }, body: JSON.stringify(payload) })
      if (!response.ok) {
        const problem = await readProblem(response)
        if (locationPathRef.current === requestRoute && currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) {
          setGeneralFormDirtyState(true)
          setError(problem)
        }
        return
      }
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const updated = await response.json() as Customer
      const updatedEtag = response.headers.get('ETag')
      serverStateCache.set(queryKey(cacheContext, 'customer:detail', { id: target.customer.id }), { customer: updated, etag: updatedEtag })
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:list'))
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:catalog'))
      setCurrentCustomer(updated, updatedEtag)
      setGeneralFormOpen(false)
    } catch (reason) {
      if (locationPathRef.current === requestRoute && currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) {
        setGeneralFormDirtyState(true)
        setError(localizedFailureMessage(reason, t))
      }
    }
    finally { customerUpdateInFlight.current = false; setCustomerSubmitting(false) }
  }

  const addAddress = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (addressSubmitting || addressCreateInFlight.current) return
    const target = currentDetail()
    if (!target) return
    addressCreateInFlight.current = true
    setAddressSubmitting(true)
    const formElement = event.currentTarget
    const form = new FormData(formElement); const addressDraft = readAddressForm(form); setError(null)
    if (!addressDraft.coordinatesAreValid) { setError(t('error.coordinatesPairInvalid')); addressCreateInFlight.current = false; setAddressSubmitting(false); return }
    const address = addressPayload(addressDraft)
    if (!address.label || !address.addressLine1) { setError(t('error.addressLabelRequired')); addressCreateInFlight.current = false; setAddressSubmitting(false); return }
    try {
      const csrfToken = await csrf()
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/addresses`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken, 'If-Match': target.etag, 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify(address) })
      if (!response.ok) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(await readProblem(response)); return }
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      serverStateCache.invalidate(queryKey(cacheContext, 'customer:detail', { id: target.customer.id }))
      await loadCustomer(target.customer.id)
      setEditingAddressId(null)
      setAddressEditDirtyState(false)
      formElement.reset()
      onCreationLockChange(false)
      setAddAddressOpen(false)
      window.setTimeout(() => addAddressButtonRef.current?.focus(), 0)
    } catch (reason) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(localizedFailureMessage(reason, t)) }
    finally { addressCreateInFlight.current = false; setAddressSubmitting(false) }
  }

  const cancelAddAddress = () => {
    if (addressSubmitting) return
    setError(null)
    onCreationLockChange(false)
    setAddAddressOpen(false)
    window.setTimeout(() => addAddressButtonRef.current?.focus(), 0)
  }

  const cancelAddressEdit = async (returnFocus?: HTMLElement | null) => {
    if (addressUpdatingId) return
    if (addressEditDirtyRef.current && !await requestConfirmation({ title: t('navigation.customerDiscardTitle'), description: t('navigation.customerDiscardDescription'), confirmLabel: t('common.discardChanges'), returnFocus })) return
    setError(null)
    setEditingAddressId(null)
    setAddressEditDirtyState(false)
  }

  const updateAddress = async (address: CustomerAddress, event: FormEvent<HTMLFormElement>) => {
    event.preventDefault(); if (addressUpdatingId || addressUpdateInFlight.current) return
    const target = currentDetail()
    if (!target || !target.customer.addresses.some(item => item.id === address.id)) return
    const form = new FormData(event.currentTarget); const addressDraft = readAddressForm(form); setError(null)
    if (!addressDraft.coordinatesAreValid) { setError(t('error.coordinatesPairInvalid')); return }
    const draft = addressPayload(addressDraft)
    if (!draft.label || !draft.addressLine1) { setError(t('error.addressLabelRequired')); return }
    addressUpdateInFlight.current = true
    setAddressUpdatingId(address.id)
    try {
      const csrfToken = await csrf()
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/addresses/${address.id}`, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrfToken, 'If-Match': target.etag }, body: JSON.stringify(draft) })
      if (!response.ok) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(await readProblem(response)); return }
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      serverStateCache.invalidate(queryKey(cacheContext, 'customer:detail', { id: target.customer.id }))
      await loadCustomer(target.customer.id)
    } catch (reason) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(localizedFailureMessage(reason, t)) }
    finally { addressUpdateInFlight.current = false; setAddressUpdatingId(null) }
  }

  const deleteAddress = async (address: CustomerAddress, returnFocus?: HTMLButtonElement) => {
    const target = currentDetail()
    if (!target || !target.customer.addresses.some(item => item.id === address.id)) return
    if (!await requestConfirmation({ title: t('delete.thisAddress'), description: t('delete.irreversibleDescription'), confirmLabel: t('delete.confirm'), confirmClassName: 'danger-action', returnFocus })) return
    if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
    setError(null)
    try {
      const csrfToken = await csrf()
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/addresses/${address.id}`, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrfToken, 'If-Match': target.etag } })
      if (!response.ok) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(await readProblem(response)); return }
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      serverStateCache.invalidate(queryKey(cacheContext, 'customer:detail', { id: target.customer.id }))
      await loadCustomer(target.customer.id)
    } catch (reason) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(localizedFailureMessage(reason, t)) }
  }

  const beginContactEdit = (contact: Contact) => {
    setContactsError(null)
    setEditingContact(contact)
    setContactFormMode('edit')
    resetContactForm(contact)
  }

  const cancelContactForm = async (returnFocus?: HTMLElement | null) => {
    if (contactSubmitting) return
    if (contactFormDirtyRef.current && !await requestConfirmation({ title: t('navigation.customerDiscardTitle'), description: t('navigation.customerDiscardDescription'), confirmLabel: t('common.discardChanges'), returnFocus })) return
    setContactFormMode(null)
    setEditingContact(null)
    resetContactForm()
    setContactsError(null)
  }

  const createContact = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (contactSubmitting) return
    const target = currentDetail()
    if (!target) return
    const requestRoute = locationPathRef.current
    const form = new FormData(event.currentTarget)
    setContactSubmitting(true)
    onGeneralEditingChange(true)
    setContactsError(null)
    try {
      const csrfToken = await csrf()
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/contacts`, {
        method: 'POST', credentials: 'include',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken, 'Idempotency-Key': crypto.randomUUID() },
        body: JSON.stringify({ name: formText(form, 'name'), role: optionalFormValue(form, 'role'), email: optionalFormValue(form, 'email'), phone: optionalFormValue(form, 'phone') })
      })
      if (!response.ok) { if (locationPathRef.current === requestRoute) setContactsError(await readProblem(response)); return }
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      setContactFormMode(null)
      setEditingContact(null)
      resetContactForm()
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:list', { customerId: target.customer.id }))
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:catalog', { customerId: target.customer.id }))
      setContactCount(count => ({ total: null, revision: count.revision + 1 }))
      await loadContacts(target.customer.id, 1, contactsAppliedQuery)
    } catch (reason) {
      if (locationPathRef.current === requestRoute) setContactsError(localizedFailureMessage(reason, t))
    } finally {
      setContactSubmitting(false)
      if (locationPathRef.current === requestRoute) onGeneralEditingChange(contactFormDirtyRef.current)
    }
  }

  const updateContact = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (contactSubmitting || !editingContact) return
    const target = currentDetail()
    if (!target) return
    const requestRoute = locationPathRef.current
    const form = new FormData(event.currentTarget)
    setContactSubmitting(true)
    onGeneralEditingChange(true)
    setContactsError(null)
    try {
      const detailResponse = await fetch(`/api/v1/customers/${target.customer.id}/contacts/${editingContact.id}`, { credentials: 'include', cache: 'no-store' })
      if (!detailResponse.ok) { if (locationPathRef.current === requestRoute) setContactsError(await readProblem(detailResponse)); return }
      const csrfToken = await csrf()
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/contacts/${editingContact.id}`, {
        method: 'PATCH', credentials: 'include',
        headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrfToken, 'If-Match': detailResponse.headers.get('ETag') ?? '' },
        body: JSON.stringify({ name: formText(form, 'name'), role: optionalFormValue(form, 'role'), email: optionalFormValue(form, 'email'), phone: optionalFormValue(form, 'phone') })
      })
      if (!response.ok) { if (locationPathRef.current === requestRoute) setContactsError(await readProblem(response)); return }
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      const updated = await response.json() as Contact
      setContacts(values => values.map(value => value.id === updated.id ? updated : value))
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:list', { customerId: target.customer.id }))
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:catalog', { customerId: target.customer.id }))
      setContactFormMode(null)
      setEditingContact(null)
      resetContactForm()
    } catch (reason) {
      if (locationPathRef.current === requestRoute) setContactsError(localizedFailureMessage(reason, t))
    } finally {
      setContactSubmitting(false)
      if (locationPathRef.current === requestRoute) onGeneralEditingChange(contactFormDirtyRef.current)
    }
  }

  const deleteContact = async (contact: Contact, returnFocus?: HTMLButtonElement) => {
    const target = currentDetail()
    if (!target || contactDeleteSubmitting) return
    if (!await requestConfirmation({ title: t('delete.thisContact'), description: t('delete.irreversibleDescription'), confirmLabel: t('delete.confirm'), confirmClassName: 'danger-action', returnFocus })) return
    if (currentDetail()?.customer.id !== target.customer.id) return
    setContactDeleteSubmitting(true)
    setContactsError(null)
    const requestRoute = locationPathRef.current
    try {
      const detailResponse = await fetch(`/api/v1/customers/${target.customer.id}/contacts/${contact.id}`, { credentials: 'include', cache: 'no-store' })
      if (!detailResponse.ok) { if (locationPathRef.current === requestRoute) setContactsError(await readProblem(detailResponse)); return }
      const csrfToken = await csrf()
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}/contacts/${contact.id}`, {
        method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrfToken, 'If-Match': detailResponse.headers.get('ETag') ?? '' }
      })
      if (!response.ok) { if (locationPathRef.current === requestRoute) setContactsError(await readProblem(response)); return }
      if (locationPathRef.current !== requestRoute || currentDetail()?.customer.id !== target.customer.id) return
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:list', { customerId: target.customer.id }))
      serverStateCache.invalidate(queryKey(cacheContext, 'contacts:catalog', { customerId: target.customer.id }))
      if (editingContact?.id === contact.id) void cancelContactForm()
      setContactCount(count => ({ total: null, revision: count.revision + 1 }))
      await loadContacts(target.customer.id, contactsPage, contactsAppliedQuery)
    } catch (reason) {
      if (locationPathRef.current === requestRoute) setContactsError(localizedFailureMessage(reason, t))
    } finally { setContactDeleteSubmitting(false) }
  }

  const deleteCustomer = async () => {
    const target = currentDetail()
    if (role !== 'ADMIN' || !target || deleteSubmitting) return
    setDeleteSubmitting(true); setError(null)
    try {
      const csrfToken = await csrf()
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      const response = await fetch(`/api/v1/customers/${target.customer.id}`, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': csrfToken, 'If-Match': target.etag } })
      if (!response.ok) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(await readProblem(response)); return }
      if (currentDetail()?.customer.id !== target.customer.id || currentDetail()?.etag !== target.etag) return
      serverStateCache.invalidate(queryKey(cacheContext, 'customer:detail', { id: target.customer.id }))
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:list'))
      serverStateCache.invalidate(queryKey(cacheContext, 'customers:catalog'))
      setDeleteDialogOpen(false); setCurrentCustomer(null, null); navigate('/customers')
    } catch (reason) { if (currentDetail()?.customer.id === target.customer.id && currentDetail()?.etag === target.etag) setError(localizedFailureMessage(reason, t)) }
    finally { setDeleteSubmitting(false) }
  }

  const pageCount = Math.max(1, Math.ceil(total / 25))
  const addressPageCount = Math.max(1, Math.ceil((selected?.addresses.length ?? 0) / DETAIL_PAGE_SIZE))
  const visibleAddresses = selected?.addresses.slice((addressesPage - 1) * DETAIL_PAGE_SIZE, addressesPage * DETAIL_PAGE_SIZE) ?? []
  const editingAddress = selected?.addresses.find(address => address.id === editingAddressId) ?? null
  const detailControlsBlocked = navigationBlocked || addressEditActive || commitmentEditing
  const navigationControlsBlocked = navigationBlocked || addressEditActive
  const selectedGroupFilterOption = groupFilter && groupFilter !== WITHOUT_GROUP_FILTER
    ? commercialGroups.find(group => group.id === groupFilter) ?? commercialGroupFilterOptions.find(group => group.id === groupFilter) ?? { id: groupFilter, name: phrase('Selected group'), description: null }
    : undefined

  useEffect(() => {
    setAddressesPage(current => Math.min(current, addressPageCount))
  }, [addressPageCount])

  if (isList) return <section className="page-section customer-page" aria-labelledby="customers-title">
    <div className="page-header"><div><p className="eyebrow"><Phrase source={"Workspace"} /></p><h2 id="customers-title"><Phrase source={"Customers"} /></h2><p className="page-description"><Phrase source={"Shared customer records for your workspace."} /></p></div><button type="button" onClick={() => navigate('/customers/new')}><Phrase source={"New customer"} /></button></div>
     <div className="customer-filters">
       <label><Phrase source={"Search customers"} /><input aria-label={phrase("Search customers")} value={query} maxLength={100} onChange={event => updateListQuery('q', event.target.value)} /></label>
       <label><Phrase source={"City"} /><input aria-label={phrase("Filter by city")} value={locality} maxLength={120} onChange={event => updateListQuery('locality', event.target.value)} /></label>
       <SearchableSelect label={phrase("Status")} ariaLabel={phrase('Filter by status')} value={activeFilter} options={[{ value: '', label: t('customer.allStatuses') }, { value: 'true', label: t('common.active') }, { value: 'false', label: t('common.inactive') }]} onChange={value => updateListQuery('isActive', value)} />
       <SearchableSelect label={phrase("Country")} ariaLabel={phrase('Filter by country')} value={countryCode} options={[{ value: '', label: phrase('All countries') }, ...countries.map(country => ({ value: country.code, label: `${formatCountryName(country.code, country.name)} (${country.code})` }))]} onChange={value => updateListQuery('countryCode', value)} />
       <SearchableSelect label={phrase("Commercial Group")} ariaLabel={t('customer.filterByGroup')} value={groupFilter} selectedOption={selectedGroupFilterOption ? { value: selectedGroupFilterOption.id, label: selectedGroupFilterOption.name } : undefined} options={[{ value: '', label: phrase('All groups') }, { value: WITHOUT_GROUP_FILTER, label: phrase('Without group') }, ...(groupFilter && groupFilter !== WITHOUT_GROUP_FILTER && !commercialGroupFilterOptions.some(group => group.id === groupFilter) && selectedGroupFilterOption ? [{ value: selectedGroupFilterOption.id, label: selectedGroupFilterOption.name }] : []), ...commercialGroupFilterOptions.map(group => ({ value: group.id, label: group.name }))]} loading={commercialGroupFilterLoading} error={commercialGroupFilterError} placeholder={phrase("Search groups")} emptyLabel={phrase("No matching groups.")} onQueryChange={searchCommercialGroupFilters} onChange={value => updateListQuery('commercialGroup', value)} />
       <SearchableSelect label={phrase("Sort")} ariaLabel={phrase('Sort customers')} value={sort} options={[{ value: 'legalName', label: phrase('Name') }, { value: 'updatedAt', label: phrase('Recently updated') }]} onChange={value => updateListQuery('sort', value)} />
     </div>
     {commercialGroupsError && <p role="alert" className="feedback error-feedback">{commercialGroupsError} <button type="button" className="link-button inline-action" onClick={retryCommercialGroups}><Phrase source={"Retry loading groups"} /></button></p>}
     {loading && <p role="status"><Phrase source={"Loading customers…"} /></p>}{error && <p role="alert" className="feedback error-feedback">{error}</p>}{!loading && items.length === 0 && <p role="status" className="empty-state"><Phrase source={"No customers found."} /></p>}
    {items.length > 0 && <><div className="customer-table-wrap"><table className="customer-table"><caption className="visually-hidden"><Phrase source={"Customer list"} /></caption><thead><tr><th scope="col"><Phrase source={"Customer"} /></th><th scope="col"><Phrase source={"Tax identifier"} /></th><th scope="col"><Phrase source={"Contact"} /></th><th scope="col"><Phrase source={"Status"} /></th></tr></thead><tbody>{items.map(item => <tr key={item.id}><td><button type="button" className="customer-link" onClick={() => navigate(`/customers/${item.id}`)}><strong>{item.legalName}</strong>{item.tradeName && <small>{item.tradeName}</small>}</button></td><td>{item.taxIdentifier ?? '—'}</td><td>{item.email ?? item.phone ?? '—'}</td><td><span className={`status-pill ${item.isActive ? 'status-active' : 'status-inactive'}`}>{t(item.isActive ? 'common.active' : 'common.inactive')}</span></td></tr>)}</tbody></table></div><div className="customer-cards" aria-label={t('customer.customerCards')}>{items.map(item => <a href={`/customers/${item.id}`} className="customer-card" key={item.id} onClick={event => { event.preventDefault(); navigate(`/customers/${item.id}`) }}><span><strong>{item.legalName}</strong><small>{item.tradeName ?? item.taxIdentifier ?? t('customer.noAdditionalIdentification')}</small></span><span className={`status-pill ${item.isActive ? 'status-active' : 'status-inactive'}`}>{t(item.isActive ? 'common.active' : 'common.inactive')}</span></a>)}</div></>}
     <div className="list-footer"><span>{t(total === 1 ? 'customer.customerCount.one' : 'customer.customerCount.many', { count: formatNumber(total) })}</span>{pageCount > 1 && <Pagination ariaLabel={phrase('Customer pagination')} page={page} pageCount={pageCount} onPageChange={nextPage => updateListQuery('page', String(nextPage), nextPage)} />}</div>
  </section>
  if (isCreate) return <section className="page-section customer-page" aria-labelledby="customer-create-context-title">
    <div className="page-header"><div><p className="eyebrow"><Phrase source={"Customers"} /></p><h2 id="customer-create-context-title"><Phrase source={"Customers"} /></h2><p className="page-description"><Phrase source={"Create a shared customer record without leaving this workspace context."} /></p></div></div>
    <EntityFormDialog open size="lg" title={phrase('New customer')} description={t('customer.createDescription')} isSubmitting={customerSubmitting} onRequestClose={() => { if (!customerSubmitting) { onCreationLockChange(false); forceNavigate('/customers') } }}>
      <form className="customer-form" onSubmit={createCustomer}>
         <fieldset><legend><Phrase source={"Identity"} /></legend><div className="form-grid"><label><Phrase source={"Legal name"} /><input name="legalName" required maxLength={100} data-dialog-autofocus /></label><label><Phrase source={"Trade name"} /><input name="tradeName" maxLength={100} /></label><label><Phrase source={"Tax identifier"} /><input name="taxIdentifier" maxLength={20} /></label><label><Phrase source={"Tax country"} /><select name="taxCountryCode" defaultValue="ES"><option value="ES"><Phrase source={"Spain (ES)"} /></option>{countries.filter(country => country.code !== 'ES').map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><CommercialGroupSelect groups={commercialGroups} loading={commercialGroupsLoading} error={commercialGroupsError} onRetry={retryCommercialGroups} /></div></fieldset>
        <fieldset><legend><Phrase source={"Contact"} /></legend><div className="form-grid"><label><Phrase source={"Email"} /><input name="email" type="email" /></label><label><Phrase source={"Phone"} /><input name="phone" /></label><label><Phrase source={"Website"} /><input name="website" type="url" /></label><label><Phrase source={"Notes"} /><textarea name="notes" maxLength={4000} /></label></div></fieldset>
        <fieldset><legend><Phrase source={"Initial address (optional)"} /></legend><AddressFields countries={countries} countryFieldName="addressCountryCode" value={{ isPrimary: true }} requiredFields={false} getCsrfToken={csrf} /></fieldset>
         {error && <p role="alert" className="feedback error-feedback">{error}</p>}<div className="record-actions"><button type="submit" disabled={customerSubmitting}>{t(customerSubmitting ? 'customer.creating' : 'customer.create')}</button><button type="button" className="secondary-button" onClick={() => { if (!customerSubmitting) { onCreationLockChange(false); forceNavigate('/customers') } }} disabled={customerSubmitting}><Phrase source={"Cancel"} /></button></div>
      </form>
    </EntityFormDialog>
    {confirmationDialog && <ConfirmationDialog {...confirmationDialog} onCancel={() => settleConfirmation(false)} onConfirm={() => settleConfirmation(true)} />}
  </section>
  if (isCreate) return <section className="page-section customer-page" aria-labelledby="customer-create-title"><div className="page-header"><div><p className="eyebrow"><Phrase source={"Customers"} /></p><h2 id="customer-create-title"><Phrase source={"New customer"} /></h2><p className="page-description"><Phrase source={"Create a shared customer record and, optionally, its first address."} /></p></div><button type="button" className="secondary-button" onClick={() => { onCreationLockChange(false); forceNavigate('/customers') }}><Phrase source={"Cancel"} /></button></div><form className="customer-form" onSubmit={createCustomer}><fieldset><legend><Phrase source={"Identity"} /></legend><div className="form-grid"><label><Phrase source={"Legal name"} /><input name="legalName" required maxLength={100} /></label><label><Phrase source={"Trade name"} /><input name="tradeName" maxLength={100} /></label><label><Phrase source={"Tax identifier"} /><input name="taxIdentifier" maxLength={20} /></label><label><Phrase source={"Tax country"} /><select name="taxCountryCode" defaultValue="ES"><option value="ES"><Phrase source={"Spain (ES)"} /></option>{countries.filter(country => country.code !== 'ES').map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label></div></fieldset><fieldset><legend><Phrase source={"Contact"} /></legend><div className="form-grid"><label><Phrase source={"Email"} /><input name="email" type="email" /></label><label><Phrase source={"Phone"} /><input name="phone" /></label><label><Phrase source={"Website"} /><input name="website" type="url" /></label><label><Phrase source={"Notes"} /><textarea name="notes" maxLength={4000} /></label></div></fieldset><fieldset><legend><Phrase source={"Initial address"} /></legend><div className="form-grid"><label><Phrase source={"Address line"} /><input name="addressLine1" maxLength={50} /></label><label><Phrase source={"Locality"} /><input name="locality" maxLength={50} /></label><label><Phrase source={"Country"} /><select name="addressCountryCode" defaultValue="ES">{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><label className="checkbox-label"><input name="isPrimary" type="checkbox" defaultChecked /> <Phrase source={"Primary address"} /></label></div></fieldset>{error && <p role="alert" className="feedback error-feedback">{error}</p>}<button type="submit"><Phrase source={"Create customer"} /></button></form></section>
  if (isDetail && selected && selected.id === customerId) return <section className="page-section customer-page" aria-labelledby="customer-detail-title">
     <div className="page-header customer-detail-header"><div><p className="eyebrow"><Phrase source={"Customers / Detail"} /></p><h2 id="customer-detail-title" ref={selectedCustomerHeading} tabIndex={customerFromAssistant ? -1 : undefined}><Phrase source={"Customer detail"} /></h2><div className={customerFromAssistant ? "customer-identity selected-record" : "customer-identity"}><strong>{selected.legalName}</strong>{customerFromAssistant && <small>{t('assistant.selectedRecord')}</small>}{selected.tradeName && <span>{selected.tradeName}</span>}<span className={`status-pill ${selected.isActive ? 'status-active' : 'status-inactive'}`}>{t(selected.isActive ? 'common.active' : 'common.inactive') }</span></div></div><div className="customer-detail-actions">{detailTab === 'general' && !generalFormOpen && <button type="button" onClick={event => openGeneralForm(event.currentTarget)} disabled={navigationBlocked} title={navigationBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationBlocked ? ADDRESS_EDITING_HELP_ID : undefined}><Phrase source={"Edit customer"} /></button>}{role === 'ADMIN' && <button type="button" className="danger-action" disabled={detailControlsBlocked} title={detailControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={detailControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} onClick={() => setDeleteDialogOpen(true)}><Phrase source={"Delete customer"} /></button>}<button type="button" className="secondary-button" disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} onClick={() => navigate('/customers')}><Phrase source={"Back to customers"} /></button></div></div>
     <div className="detail-tabs" role="tablist" aria-label={phrase("Customer sections")}><button type="button" role="tab" aria-selected={detailTab === 'general'} disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} className={detailTab === 'general' ? 'active' : ''} onClick={() => { if (navigationControlsBlocked) return; if (navigate(`/customers/${selected.id}?tab=general`)) setDetailTab('general') }}><Phrase source={"General"} /></button><button type="button" role="tab" aria-selected={detailTab === 'addresses'} disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} className={detailTab === 'addresses' ? 'active' : ''} onClick={() => { if (navigationControlsBlocked) return; if (navigate(`/customers/${selected.id}?tab=addresses`)) setDetailTab('addresses') }}><Phrase source={"Addresses"} /> <span className="tab-count">{formatNumber(selected.addresses.length)}</span></button><button type="button" role="tab" aria-selected={detailTab === 'contacts'} disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} className={detailTab === 'contacts' ? 'active' : ''} onClick={() => { if (navigationControlsBlocked) return; if (navigate(`/customers/${selected.id}?tab=contacts`)) { setDetailTab('contacts'); setContactFormMode(null); setEditingContact(null); resetContactForm() } }}><Phrase source={"Contacts"} /> {contactCount !== null && <span className="tab-count">{formatNumber(contactCount)}</span>}</button><button type="button" role="tab" aria-selected={detailTab === 'activities'} disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} className={detailTab === 'activities' ? 'active' : ''} onClick={() => { if (navigationControlsBlocked) return; if (navigate(`/customers/${selected.id}?tab=activities`)) setDetailTab('activities') }}><Phrase source={"Activities"} /></button><button type="button" role="tab" aria-selected={detailTab === 'commitments'} disabled={navigationControlsBlocked} title={navigationControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={navigationControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} className={detailTab === 'commitments' ? 'active' : ''} onClick={() => { if (navigationControlsBlocked) return; if (navigate(`/customers/${selected.id}?tab=commitments`)) setDetailTab('commitments') }}><Phrase source={"Commitments"} /></button></div>
     {error && (!generalFormOpen || detailTab !== 'general') && <p role="alert" className="feedback error-feedback">{error}</p>}
     {detailTab === 'general' ? generalFormOpen ? <EntityFormDialog open size="lg" title={phrase('Edit customer')} description={phrase('Update the shared customer record.')} isSubmitting={customerSubmitting} returnFocus={generalEditTriggerRef.current} onRequestClose={() => void closeGeneralForm(document.activeElement instanceof HTMLElement ? document.activeElement : null)}>
          <form key={selected.id} id="customer-detail-form" className="customer-form" onSubmit={updateCustomer} onChange={event => updateGeneralFormDirty(event.currentTarget)}><fieldset><legend><Phrase source={"General information"} /></legend><div className="form-grid"><label><Phrase source={"Legal name"} /><input name="legalName" required maxLength={100} defaultValue={selected.legalName} data-dialog-autofocus /></label><label><Phrase source={"Trade name"} /><input name="tradeName" maxLength={100} defaultValue={selected.tradeName ?? ''} /></label><label><Phrase source={"Tax ID (CIF/NIF)"} /><input name="taxIdentifier" maxLength={20} defaultValue={selected.taxIdentifier ?? ''} /></label><CommercialGroupSelect groups={commercialGroups} loading={commercialGroupsLoading} error={commercialGroupsError} currentGroupId={selected.commercialGroupId} defaultValue={selected.commercialGroupId ?? ''} onRetry={retryCommercialGroups} /><label><Phrase source={"Email"} /><input name="email" type="email" defaultValue={selected.email ?? ''} /></label><label><Phrase source={"Phone"} /><input name="phone" defaultValue={selected.phone ?? ''} /></label><label><Phrase source={"Website"} /><input name="website" type="url" defaultValue={selected.website ?? ''} /></label><label><Phrase source={"Notes"} /><textarea name="notes" defaultValue={selected.notes ?? ''} maxLength={4000} /></label></div></fieldset>{error && <p role="alert" className="feedback error-feedback">{error}</p>}<div className="record-actions"><button type="submit" disabled={customerSubmitting}><Phrase source={customerSubmitting ? "Saving customer…" : "Save customer"} /></button><button type="button" className="secondary-button" disabled={customerSubmitting} onClick={() => void closeGeneralForm(document.activeElement instanceof HTMLElement ? document.activeElement : null)}><Phrase source={"Cancel"} /></button></div></form>
        </EntityFormDialog> : <section className="customer-general-readonly" aria-label={phrase("Customer information")}><div className="form-grid"><div><span className="address-field-name"><Phrase source={"Legal name"} /></span><strong>{selected.legalName}</strong></div><div><span className="address-field-name"><Phrase source={"Trade name"} /></span><span>{selected.tradeName ?? '—'}</span></div><div><span className="address-field-name"><Phrase source={"Tax ID (CIF/NIF)"} /></span><span>{selected.taxIdentifier ?? '—'}</span></div><div><span className="address-field-name"><Phrase source={"Commercial group"} /></span><span>{commercialGroups.find(group => group.id === selected.commercialGroupId)?.name ?? (selected.commercialGroupId ? phrase('Assigned group') : '—')}</span></div><div><span className="address-field-name"><Phrase source={"Email"} /></span><span>{selected.email ?? '—'}</span></div><div><span className="address-field-name"><Phrase source={"Phone"} /></span><span>{selected.phone ?? '—'}</span></div><div><span className="address-field-name"><Phrase source={"Website"} /></span>{selected.website ? <a className="customer-website-link" href={selected.website} target="_blank" rel="noreferrer">{selected.website}</a> : <span>—</span>}</div><div><span className="address-field-name"><Phrase source={"Notes"} /></span><span>{selected.notes ?? '—'}</span></div></div><button type="button" onClick={event => openGeneralForm(event.currentTarget)}><Phrase source={"Edit customer"} /></button></section> : detailTab === 'addresses' ? <section className="address-section" aria-labelledby="addresses-title">
      <div className="section-heading"><div><h3 id="addresses-title"><Phrase source={"Addresses"} /></h3></div></div>
          <ul className="record-list">{visibleAddresses.map(address => <AddressReadOnlyCard key={address.id} address={address} countryName={formatCountryName(address.countryCode, countries.find(country => country.code === address.countryCode)?.name ?? address.countryCode)} disabled={detailControlsBlocked} onEdit={trigger => { if (detailControlsBlocked) return; addressEditTriggerRef.current = trigger; setError(null); setAddressEditDirtyState(false); setEditingAddressId(address.id) }} onDelete={trigger => void deleteAddress(address, trigger)} />)}</ul>
       <div className="list-footer"><span>{t(selected.addresses.length === 1 ? 'customer.addressCount.one' : 'customer.addressCount.many', { count: formatNumber(selected.addresses.length) })}</span>{addressPageCount > 1 && <Pagination ariaLabel={phrase('Address pagination')} page={addressesPage} pageCount={addressPageCount} disabled={detailControlsBlocked || addressSubmitting || Boolean(addressUpdatingId)} onPageChange={setAddressesPage} />}</div>
        {!addAddressOpen && <button ref={addAddressButtonRef} type="button" className="secondary-button address-create-toggle" disabled={detailControlsBlocked} title={detailControlsBlocked ? t('navigation.addressEdit') : undefined} aria-describedby={detailControlsBlocked ? ADDRESS_EDITING_HELP_ID : undefined} onClick={() => { if (detailControlsBlocked) return; setError(null); setAddAddressOpen(true) }}><Phrase source={"Add address"} /></button>}
        {editingAddress && <AddressEditCard address={editingAddress} countries={countries} isSubmitting={addressUpdatingId === editingAddress.id} returnFocus={addressEditTriggerRef.current} getCsrfToken={csrf} onSubmit={event => void updateAddress(editingAddress, event)} onCancel={trigger => void cancelAddressEdit(trigger)} onDirtyChange={updateAddressEditDirty} onDelete={() => void deleteAddress(editingAddress)} />}
        <EntityFormDialog open={addAddressOpen} size="md" title={phrase('Create address')} description={t('address.addForCustomer', { customer: selected.legalName })} isSubmitting={addressSubmitting} returnFocus={addAddressButtonRef.current} onRequestClose={cancelAddAddress}>
          <form className="customer-form address-create-form" onSubmit={addAddress}><fieldset><legend><Phrase source={"Address details"} /></legend><AddressFields countries={countries} autoFocusFirstField getCsrfToken={csrf} /></fieldset><div className="record-actions address-form-actions"><button type="submit" disabled={addressSubmitting}>{addressSubmitting ? phrase('Adding address…') : phrase('Add address') }</button><button type="button" className="secondary-button" onClick={cancelAddAddress} disabled={addressSubmitting}><Phrase source={"Cancel"} /></button></div></form>
        </EntityFormDialog>
    </section> : detailTab === 'contacts' ? <ContactsSection contacts={contacts} total={contactsTotal} page={contactsPage} query={contactsQuery} loading={contactsLoading} error={contactsError} formMode={contactFormMode} editingContact={editingContact} submitting={contactSubmitting} deleteSubmitting={contactDeleteSubmitting} onQueryChange={value => { contactsRequestId.current += 1; setContactsLoading(false); setContactsQuery(value) }} onPageChange={value => setContactsPage(value)} onStartCreate={() => { setContactsError(null); setEditingContact(null); setContactFormMode('create'); resetContactForm() }} onStartEdit={beginContactEdit} onCancel={cancelContactForm} onCreate={createContact} onUpdate={updateContact} onDelete={(contact, trigger) => void deleteContact(contact, trigger)} onDirtyChange={updateContactFormDirty} /> : detailTab === 'commitments' ? <CommitmentsWorkspace key={selected.id} currentUserId={currentUserId} role={role} readProblem={readProblem} onEditingChange={onCommitmentEditingChange} onOperationPendingChange={onCommitmentOperationPendingChange} navigate={navigate} customerContext={{ id: selected.id, label: selected.legalName }} /> : <ActivityTimelinePage key={selected.id} scope="customer" customerId={selected.id} customerName={selected.legalName} currentUserId={currentUserId} role={role} readProblem={readProblem} onEditingChange={onActivityEditingChange} onOperationPendingChange={onActivityOperationPendingChange} onCreationLockChange={onCreationLockChange} />}
    {deleteDialogOpen && <div className="customer-delete-overlay"><div className="customer-delete-dialog" role="dialog" aria-modal="true" aria-labelledby="customer-delete-title" aria-describedby="customer-delete-description"><h2 id="customer-delete-title"><Phrase source={"Delete customer?"} /></h2><p id="customer-delete-description"><Phrase source={"This will permanently delete "} /><strong>{selected.legalName}</strong> <Phrase source={"and its addresses. This action cannot be undone."} /></p>{error && <p role="alert" className="feedback error-feedback">{error}</p>}<div className="customer-delete-actions"><button type="button" className="secondary-button" onClick={() => setDeleteDialogOpen(false)} disabled={deleteSubmitting}><Phrase source={"Cancel"} /></button><button type="button" className="danger-action" onClick={() => void deleteCustomer()} disabled={deleteSubmitting}>{deleteSubmitting ? t('activity.deleting') : phrase('Delete')}</button></div></div></div>}
    {confirmationDialog && <ConfirmationDialog {...confirmationDialog} onCancel={() => settleConfirmation(false)} onConfirm={() => settleConfirmation(true)} />}
  </section>
  if (isDetail) {
    const detailLoading = loading || (selected !== null && error === null)
    return <section className="page-section customer-page"><p role={detailLoading ? 'status' : 'alert'}>{detailLoading ? t('customer.loading') : error ?? t('error.notFound')}</p><button type="button" className="secondary-button" onClick={() => navigate('/customers')}><Phrase source={"Back to customers"} /></button></section>
  }
  return <section className="page-section customer-page" aria-labelledby="customers-title"><div className="page-header"><div><p className="eyebrow"><Phrase source={"Workspace"} /></p><h2 id="customers-title"><Phrase source={"Customers"} /></h2><p className="page-description"><Phrase source={"Shared customer records for your workspace."} /></p></div><button type="button" onClick={() => navigate('/customers/new')}><Phrase source={"New customer"} /></button></div><div className="customer-filters"><label><Phrase source={"Search customers"} /><input aria-label={phrase("Search customers")} value={query} maxLength={100} onChange={event => updateListQuery('q', event.target.value)} /></label><label><Phrase source={"Locality"} /><input aria-label={phrase("Filter by locality")} value={locality} maxLength={50} onChange={event => updateListQuery('locality', event.target.value)} /></label><label><Phrase source={"Status"} /><select aria-label={phrase("Filter by status")} value={activeFilter} onChange={event => updateListQuery('isActive', event.target.value)}><option value=""><Phrase source={"All statuses"} /></option><option value="true"><Phrase source={"Active"} /></option><option value="false"><Phrase source={"Inactive"} /></option></select></label><label><Phrase source={"Country"} /><select aria-label={phrase("Filter by country")} value={countryCode} onChange={event => updateListQuery('countryCode', event.target.value)}><option value=""><Phrase source={"All countries"} /></option>{countries.map(country => <option key={country.code} value={country.code}>{formatCountryName(country.code, country.name)} ({country.code})</option>)}</select></label><label><Phrase source={"Sort"} /><select aria-label={phrase("Sort customers")} value={sort} onChange={event => updateListQuery('sort', event.target.value)}><option value="legalName"><Phrase source={"Name"} /></option><option value="updatedAt"><Phrase source={"Recently updated"} /></option></select></label></div>{loading && <p role="status"><Phrase source={"Loading customers…"} /></p>}{error && <p role="alert" className="feedback error-feedback">{error}</p>}{!loading && items.length === 0 && <p role="status" className="empty-state"><Phrase source={"No customers found."} /></p>}{items.length > 0 && <><div className="customer-table-wrap"><table className="customer-table"><caption className="visually-hidden"><Phrase source={"Customer list"} /></caption><thead><tr><th scope="col"><Phrase source={"Customer"} /></th><th scope="col"><Phrase source={"Tax identifier"} /></th><th scope="col"><Phrase source={"Contact"} /></th><th scope="col"><Phrase source={"Status"} /></th></tr></thead><tbody>{items.map(item => <tr key={item.id}><td><button type="button" className="customer-link" onClick={() => navigate(`/customers/${item.id}`)}><strong>{item.legalName}</strong>{item.tradeName && <small>{item.tradeName}</small>}</button></td><td>{item.taxIdentifier ?? '—'}</td><td>{item.email ?? item.phone ?? '—'}</td><td><span className={`status-pill ${item.isActive ? 'status-active' : 'status-inactive'}`}>{t(item.isActive ? 'common.active' : 'common.inactive')}</span></td></tr>)}</tbody></table></div><div className="customer-cards" aria-label={t('customer.customerCards')}>{items.map(item => <a href={`/customers/${item.id}`} className="customer-card" key={item.id} onClick={event => { event.preventDefault(); navigate(`/customers/${item.id}`) }}><span><strong>{item.legalName}</strong><small>{item.tradeName ?? item.taxIdentifier ?? t('customer.noAdditionalIdentification')}</small></span><span className={`status-pill ${item.isActive ? 'status-active' : 'status-inactive'}`}>{t(item.isActive ? 'common.active' : 'common.inactive')}</span></a>)}</div></>}<div className="list-footer"><span>{t(total === 1 ? 'customer.customerCount.one' : 'customer.customerCount.many', { count: formatNumber(total) })}</span><nav aria-label={phrase("Customer pagination")} className="customer-pagination"><button type="button" disabled={page <= 1} onClick={() => updateListQuery('page', String(Math.max(1, page - 1)), Math.max(1, page - 1))}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={pageCount} /></span><button type="button" disabled={page >= pageCount} onClick={() => updateListQuery('page', String(Math.min(pageCount, page + 1)), Math.min(pageCount, page + 1))}><Phrase source={"Next"} /></button></nav></div></section>
}

function CommercialGroupsPage({ currentUserId, role, readProblem, onEditingChange, onOperationPendingChange, navigate, onCreationLockChange }: { currentUserId: string; role: User['role']; readProblem: (response: Response) => Promise<string>; onEditingChange: (editing: boolean) => void; onOperationPendingChange: (pending: boolean) => void; navigate: (path: string) => boolean; onCreationLockChange: (locked: boolean) => void }) {
  const { t, phrase, formatNumber } = useLocalization()
  const [items, setItems] = useState<CommercialGroup[]>([])
  const [total, setTotal] = useState(0)
  const [page, setPage] = useState(1)
  const [query, setQuery] = useState('')
  const [loading, setLoading] = useState(false)
  const [listError, setListError] = useState<string | null>(null)
  const [formError, setFormError] = useState<string | null>(null)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [formMode, setFormMode] = useState<'create' | 'edit' | null>(null)
  const [editingGroup, setEditingGroup] = useState<CommercialGroup | null>(null)
  const [editingEtag, setEditingEtag] = useState<string | null>(null)
  const [formLoading, setFormLoading] = useState(false)
  const [mutation, setMutation] = useState<'create' | 'edit' | 'delete' | null>(null)
  const [formDirty, setFormDirty] = useState(false)
  const [deleteTarget, setDeleteTarget] = useState<CommercialGroup | null>(null)
  const [discardConfirmationOpen, setDiscardConfirmationOpen] = useState(false)
  const listRequestId = useRef(0)
  const detailRequestId = useRef(0)
  const createOperation = useRef<{ key: string; fingerprint: string } | null>(null)
  const formTriggerRef = useRef<HTMLElement | null>(null)
  const deleteTriggerRef = useRef<HTMLButtonElement | null>(null)
  const discardTriggerRef = useRef<HTMLButtonElement | null>(null)
  const formDirtyRef = useRef(false)
  const formBaselineRef = useRef('')
  const cacheContext = cacheContextKey(currentUserId, role)

  // The modal itself disables the underlying list while open, but only a new
  // form, a dirty edit, or an in-flight mutation blocks application navigation.
  const navigationBlocked = formMode !== null || mutation === 'create' || mutation === 'edit'

  useEffect(() => {
    onEditingChange(formMode === 'create' || (formMode === 'edit' && formDirty))
    onOperationPendingChange(Boolean(mutation) || formLoading)
    onCreationLockChange(formMode === 'create')
  }, [formMode, mutation, formLoading, formDirty, onEditingChange, onOperationPendingChange, onCreationLockChange])

  useEffect(() => () => { onEditingChange(false); onOperationPendingChange(false); onCreationLockChange(false) }, [onEditingChange, onOperationPendingChange, onCreationLockChange])

  useEffect(() => {
    formBaselineRef.current = JSON.stringify({ name: editingGroup?.name ?? '', description: editingGroup?.description ?? '' })
    formDirtyRef.current = false
    setFormDirty(false)
    setDiscardConfirmationOpen(false)
  }, [formMode, editingGroup?.id, editingGroup?.name, editingGroup?.description, editingEtag])

  const groupFormSnapshot = (form: HTMLFormElement) => JSON.stringify({
    name: (form.elements.namedItem('name') as HTMLInputElement | null)?.value ?? '',
    description: (form.elements.namedItem('description') as HTMLTextAreaElement | null)?.value ?? '',
  })

  const updateFormDirty = (form: HTMLFormElement) => {
    const dirty = groupFormSnapshot(form) !== formBaselineRef.current
    formDirtyRef.current = dirty
    setFormDirty(dirty)
  }

  const commercialGroupListKey = (targetPage: number, targetQuery: string) =>
    queryKey(cacheContext, 'commercial-groups:list', { page: targetPage, pageSize: 25, query: targetQuery.trim() })

  const commercialGroupDetailKey = (id: string) =>
    queryKey(cacheContext, 'commercial-groups:detail', { id })

  const loadGroups = async (targetPage = page, targetQuery = query) => {
    const requestId = ++listRequestId.current
    const key = commercialGroupListKey(targetPage, targetQuery)
    const cached = serverStateCache.getState<{ items: CommercialGroup[]; page: number; pageSize: number; total: number }>(key)
    if (cached.data) { setItems(cached.data.items); setPage(cached.data.page); setTotal(cached.data.total); setLoading(false) }
    else setLoading(true)
    setListError(null)
    try {
      const params = new URLSearchParams({ page: String(targetPage), pageSize: '25' })
      if (targetQuery.trim()) params.set('query', targetQuery.trim())
      const result = await serverStateCache.ensure(key, async signal => {
        const response = await fetch('/api/v1/commercial-groups?' + params.toString(), { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        const value = await response.json() as { items: CommercialGroup[]; page: number; pageSize: number; total: number }
        return { items: value.items, page: value.page, pageSize: value.pageSize, total: value.total }
      })
      if (!result) return
      if (requestId !== listRequestId.current) return
      const availablePageCount = Math.max(1, Math.ceil(result.total / Math.max(1, result.pageSize)))
      if (targetPage > availablePageCount) {
        void loadGroups(availablePageCount, targetQuery)
        return
      }
      setItems(result.items)
      setPage(result.page)
      setTotal(result.total)
    } catch (reason) {
      if (requestId === listRequestId.current) setListError(localizedFailureMessage(reason, t))
    } finally {
      if (requestId === listRequestId.current) setLoading(false)
    }
  }

  useEffect(() => {
    const key = commercialGroupListKey(1, query)
    const cached = serverStateCache.getState<{ items: CommercialGroup[]; page: number; pageSize: number; total: number }>(key)
    const hasCachedData = Boolean(cached.data)
    if (cached.data) {
      setItems(cached.data.items)
      setPage(cached.data.page)
      setTotal(cached.data.total)
      setLoading(false)
      setListError(null)
    }
    const timer = window.setTimeout(() => void loadGroups(1, query), hasCachedData ? 0 : 300)
    return () => {
      window.clearTimeout(timer)
      listRequestId.current += 1
    }
  }, [cacheContext, query])

  const getCsrf = async () => {
    const response = await fetch('/api/v1/auth/csrf', { credentials: 'include' })
    if (!response.ok) throw new Error(t('error.csrfTokenUnavailable'))
    return (await response.json() as { token: string }).token
  }

  const openCreate = (trigger?: HTMLElement | null) => {
    if (mutation) return
    formTriggerRef.current = trigger ?? null
    setFormError(null)
    setEditingGroup(null)
    setEditingEtag(null)
    createOperation.current = null
    setFormMode('create')
  }

  const openEdit = async (group: CommercialGroup, trigger?: HTMLElement | null) => {
    if (mutation) return
    formTriggerRef.current = trigger ?? null
    const requestId = ++detailRequestId.current
    const key = commercialGroupDetailKey(group.id)
    const cached = serverStateCache.getState<{ group: CommercialGroup; etag: string | null }>(key)
    setFormError(null)
    setFormMode('edit')
    if (cached.data) {
      setEditingGroup(cached.data.group)
      setEditingEtag(cached.data.etag)
    } else {
      setEditingGroup(null)
      setEditingEtag(null)
    }
    setFormLoading(cached.data ? cached.refreshing : true)
    try {
      const detailPromise = serverStateCache.ensure(key, async signal => {
        const response = await fetch('/api/v1/commercial-groups/' + group.id, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return { group: await response.json() as CommercialGroup, etag: response.headers.get('ETag') }
      })
      setFormLoading(cached.data ? serverStateCache.getState<{ group: CommercialGroup; etag: string | null }>(key).refreshing : true)
      const result = await detailPromise
      if (requestId !== detailRequestId.current) return
      if (result) {
        setEditingGroup(result.group)
        setEditingEtag(result.etag)
      }
    } catch (reason) {
      if (requestId === detailRequestId.current) {
        const message = localizedFailureMessage(reason, t)
        if (!cached.data || isAccessFailure(reason)) {
          setFormMode(null)
          setFormError(message)
          setListError(message)
        } else {
          setFormError(message)
        }
      }
    } finally {
      if (requestId === detailRequestId.current) setFormLoading(false)
    }
  }

  const finishCloseForm = () => {
    setFormMode(null)
    setEditingGroup(null)
    setEditingEtag(null)
    setFormError(null)
    createOperation.current = null
    formDirtyRef.current = false
    setFormDirty(false)
    onEditingChange(false)
    onOperationPendingChange(false)
    onCreationLockChange(false)
  }

  const closeForm = (returnFocus?: HTMLElement | null) => {
    if (mutation || formLoading) return
    if (formDirtyRef.current) {
      discardTriggerRef.current = returnFocus instanceof HTMLButtonElement ? returnFocus : null
      setDiscardConfirmationOpen(true)
      return
    }
    finishCloseForm()
  }

  const saveGroup = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (mutation || formLoading || (formMode === 'edit' && (!editingGroup || !editingEtag))) return
    const formElement = event.currentTarget
    const form = new FormData(formElement)
    const name = formText(form, 'name')
    const description = formText(form, 'description') || null
    if (!name) { setFormError(t('error.groupNameRequired')); return }

    const isCreate = formMode === 'create'
    const fingerprint = JSON.stringify({ name, description })
    if (isCreate && (!createOperation.current || createOperation.current.fingerprint !== fingerprint)) {
      createOperation.current = { key: crypto.randomUUID(), fingerprint }
    }

    setMutation(isCreate ? 'create' : 'edit')
    setFormError(null)
    try {
      const csrf = await getCsrf()
      const response = isCreate
        ? await fetch('/api/v1/commercial-groups', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf, 'Idempotency-Key': createOperation.current?.key ?? crypto.randomUUID() }, body: JSON.stringify({ name, description }) })
        : await fetch('/api/v1/commercial-groups/' + editingGroup?.id, { method: 'PATCH', credentials: 'include', headers: { 'Content-Type': 'application/merge-patch+json', 'X-CSRF-TOKEN': csrf, 'If-Match': editingEtag as string }, body: JSON.stringify({ name, description }) })
      if (!response.ok) { setFormError(await readProblem(response)); return }
      const nextPage = isCreate ? 1 : page
      formDirtyRef.current = false
      setFormDirty(false)
      onEditingChange(false)
      setFormMode(null)
      onCreationLockChange(false)
      setEditingGroup(null)
      setEditingEtag(null)
      createOperation.current = null
      if (isCreate) setPage(1)
      if (!isCreate && editingGroup?.id) serverStateCache.invalidate(commercialGroupDetailKey(editingGroup.id))
      serverStateCache.invalidate(queryKey(cacheContext, 'commercial-groups:list'))
      serverStateCache.invalidate(queryKey(cacheContext, 'commercial-groups:catalog'))
      await loadGroups(nextPage, query)
    } catch (reason) {
      setFormError(localizedFailureMessage(reason, t))
    } finally { setMutation(null) }
  }

  const confirmDelete = async () => {
    if (!deleteTarget || mutation) return
    setMutation('delete')
    setDeleteError(null)
    try {
      const detailKey = commercialGroupDetailKey(deleteTarget.id)
      const detail = await serverStateCache.ensure(detailKey, async signal => {
        const response = await fetch('/api/v1/commercial-groups/' + deleteTarget.id, { credentials: 'include', cache: 'no-store', signal })
        if (!response.ok) throw new ServerQueryError(response.status, await readProblem(response))
        return { group: await response.json() as CommercialGroup, etag: response.headers.get('ETag') }
      })
      const etag = detail?.etag
      if (!etag) { setDeleteError(t('error.preconditionRequired')); return }
      const response = await fetch('/api/v1/commercial-groups/' + deleteTarget.id, { method: 'DELETE', credentials: 'include', headers: { 'X-CSRF-TOKEN': await getCsrf(), 'If-Match': etag } })
      if (!response.ok) { setDeleteError(await readProblem(response)); return }
      setDeleteTarget(null)
      serverStateCache.invalidate(commercialGroupDetailKey(deleteTarget.id))
      serverStateCache.invalidate(queryKey(cacheContext, 'commercial-groups:list'))
      serverStateCache.invalidate(queryKey(cacheContext, 'commercial-groups:catalog'))
      await loadGroups(page, query)
    } catch (reason) {
      setDeleteError(localizedFailureMessage(reason, t))
    } finally { setMutation(null) }
  }

  const pageCount = Math.max(1, Math.ceil(total / 25))
  return <section className="page-section commercial-groups-page" aria-labelledby="commercial-groups-title">
    <div className="page-header"><div><p className="eyebrow"><Phrase source={"Workspace"} /></p><h2 id="commercial-groups-title"><Phrase source={"Commercial Groups"} /></h2><p className="page-description"><Phrase source={"Shared customer classifications for this workspace."} /></p></div><button type="button" onClick={event => openCreate(event.currentTarget)} disabled={Boolean(mutation) || formMode !== null}><Phrase source={"New commercial group"} /></button></div>
    {listError && <p role="alert" className="feedback error-feedback">{listError}</p>}
    <div className="customer-filters commercial-group-search"><label><Phrase source={"Search commercial groups"} /><input aria-label={phrase('Search commercial groups')} value={query} maxLength={100} disabled={navigationBlocked} title={navigationBlocked ? t('navigation.groupEdit') : undefined} aria-describedby={navigationBlocked ? ADDRESS_EDITING_HELP_ID : undefined} onChange={event => { setPage(1); setQuery(event.target.value) }} /></label></div>
     <Fragment key={`${formMode}-${editingGroup?.id ?? 'new'}-${editingEtag ?? 'pending'}`}><EntityFormDialog open={formMode !== null} size="md" title={phrase(formMode === 'create' ? 'New commercial group' : 'Edit commercial group')} description={phrase('Names are unique across the shared workspace.')} isSubmitting={Boolean(mutation) || formLoading} returnFocus={formTriggerRef.current} onRequestClose={() => closeForm(formTriggerRef.current)}>
       {formMode && <form className="admin-form commercial-group-form" aria-busy={formLoading || mutation === 'create' || mutation === 'edit'} onSubmit={saveGroup} onChange={event => updateFormDirty(event.currentTarget)}>{formLoading && !editingGroup ? <p role="status"><Phrase source={"Loading commercial group…"} /></p> : <>{formLoading && editingGroup && <p role="status"><Phrase source={"Refreshing commercial group…"} /></p>}<fieldset disabled={formLoading || Boolean(mutation)}><label><Phrase source={"Name"} /><input name="name" required minLength={1} maxLength={100} defaultValue={editingGroup?.name ?? ''} data-dialog-autofocus /></label><label><Phrase source={"Description"} /><textarea name="description" maxLength={500} defaultValue={editingGroup?.description ?? ''} /></label></fieldset>{formError && <p role="alert" className="feedback error-feedback">{formError}</p>}<div className="record-actions"><button type="submit" disabled={Boolean(mutation) || formLoading}>{mutation === 'create' ? t('admin.groupCreating') : mutation === 'edit' ? phrase('Saving…') : t('admin.groupSave')}</button><button type="button" className="secondary-button" onClick={event => closeForm(event.currentTarget)} disabled={Boolean(mutation) || formLoading}><Phrase source={"Cancel"} /></button></div></>}</form>}
     </EntityFormDialog></Fragment>
    {loading && <p role="status"><Phrase source={"Loading commercial groups…"} /></p>}
    {!loading && items.length === 0 && <p role="status" className="empty-state"><Phrase source={"No commercial groups found."} /></p>}
    {!loading && items.length > 0 && <ul className="admin-list commercial-group-list">{items.map(group => <li className="admin-list-item" key={group.id}><div className="admin-list-content"><strong>{group.name}</strong>{group.description && <p className="group-description">{group.description}</p>}</div><div className="group-actions"><button type="button" className="admin-list-action" onClick={() => navigate(`/activities?commercialGroupId=${encodeURIComponent(group.id)}`)} disabled={Boolean(mutation) || formMode !== null}><Phrase source={"Activities"} /></button><button type="button" className="admin-list-action" onClick={event => void openEdit(group, event.currentTarget)} disabled={Boolean(mutation) || formMode !== null}><Phrase source={"Edit"} /></button><button type="button" className="admin-list-action danger-action" onClick={event => { deleteTriggerRef.current = event.currentTarget; setDeleteError(null); setDeleteTarget(group) }} disabled={Boolean(mutation) || formMode !== null}><Phrase source={"Delete"} /></button></div></li>)}</ul>}
    {!loading && <div className="list-footer"><span>{t(total === 1 ? 'admin.groupCount.one' : 'admin.groupCount.many', { count: formatNumber(total) })}</span>{pageCount > 1 && <Pagination ariaLabel={phrase('Commercial groups pagination')} page={page} pageCount={pageCount} disabled={navigationBlocked} onPageChange={nextPage => { setPage(nextPage); void loadGroups(nextPage, query) }} />}</div>}
    {deleteTarget && <ConfirmationDialog title={phrase('Delete commercial group?')} description={t('admin.deleteGroupConfirmation', { name: deleteTarget.name })} confirmLabel={phrase('Delete group')} busyLabel={t('activity.deleting')} confirmClassName="danger-action" returnFocus={deleteTriggerRef.current} error={deleteError} isSubmitting={mutation === 'delete'} onCancel={() => { if (!mutation) { setDeleteTarget(null); setDeleteError(null) } }} onConfirm={() => void confirmDelete()} />}
    {discardConfirmationOpen && <ConfirmationDialog title={t('navigation.groupDiscardTitle')} description={t('navigation.groupDiscardDescription')} confirmLabel={t('common.discardChanges')} returnFocus={discardTriggerRef.current} onCancel={() => setDiscardConfirmationOpen(false)} onConfirm={() => { setDiscardConfirmationOpen(false); finishCloseForm() }} />}
  </section>
}

function EmailSendingOverlay({ message }: { message: string }) {
  const { t } = useLocalization()
  return <div className="email-send-overlay" role="status" aria-live="polite" aria-busy="true" aria-label={message}>
    <div className="email-send-dialog">
      <span className="email-spinner" aria-hidden="true" />
      <p className="email-send-message">{message}</p>
      <p className="email-send-hint">{t('admin.keepWindowOpen')}</p>
    </div>
  </div>
}

function StatusCard({ message, statusCode, onRetry }: { message: string; statusCode: number | null; onRetry?: () => void }) {
  const { t } = useLocalization()
  return <main className="shell"><section className="card" aria-labelledby="title"><LanguageSelector /><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="title"><Phrase source={"Dictatia"} /></h1><div className="status" role="status" aria-live="polite"><span className="status-dot" aria-hidden="true" />{message}</div>{statusCode !== null && <p className="status-code">HTTP {statusCode}</p>}{onRetry && <button type="button" onClick={onRetry}>{t('status.checkAgain')}</button>}</section></main>
}

const passwordPolicyHintId = 'password-policy-hint'

function PasswordPolicyHint() {
  const { t } = useLocalization()
  return <p id={passwordPolicyHintId}>{t('auth.passwordPolicy')}</p>
}

function AuthForm({ title, submitLabel, onSubmit, fields, initialEmail, passwordMinLength, error, message, loginRetryAfterSeconds, footer }: { title: string; submitLabel: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; fields: string[]; initialEmail?: string; passwordMinLength?: number; error: string | null; message?: string | null; loginRetryAfterSeconds?: number; footer?: ReactNode }) {
  const { t } = useLocalization()
  const submitOnEnter = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') return
    event.preventDefault()
    event.currentTarget.form?.requestSubmit()
  }

  const loginRateLimited = loginRetryAfterSeconds !== undefined && loginRetryAfterSeconds > 0
  const labels: Record<string, string> = { displayName: t('auth.displayName'), email: t('auth.email'), password: t('auth.password') }
  return <main className="shell"><section className="card" aria-labelledby="title"><LanguageSelector /><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="title">{title}</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit} aria-describedby={loginRateLimited ? 'login-rate-limit-error login-rate-limit-countdown' : undefined}>{fields.map(field => <label key={field}>{labels[field] ?? t('common.required')}<input name={field} type={field === 'email' ? 'email' : field === 'password' ? 'password' : 'text'} required maxLength={field === 'displayName' ? 120 : field === 'email' ? 320 : 128} minLength={field === 'password' ? passwordMinLength : undefined} defaultValue={field === 'email' ? initialEmail : undefined} aria-describedby={field === 'password' && passwordMinLength ? passwordPolicyHintId : undefined} autoComplete={field === 'displayName' ? 'name' : field === 'email' ? 'email' : passwordMinLength ? 'new-password' : 'current-password'} onKeyDown={field === 'password' ? submitOnEnter : undefined} /></label>)}{passwordMinLength && <PasswordPolicyHint />}<button type="submit" disabled={loginRateLimited}>{submitLabel}</button></form>{error && <p id={loginRateLimited ? 'login-rate-limit-error' : undefined} role="alert">{error}</p>}{loginRateLimited && <p id="login-rate-limit-countdown">{t('auth.retryCountdownBefore')} <span aria-live="off">{formatCountdown(loginRetryAfterSeconds)}</span>{t('auth.retryCountdownAfter')}</p>}{footer && <div className="auth-footer">{footer}</div>}</section></main>
}

function InvitationForm({ email, onSubmit, error, message, onBack }: { email: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; message: string | null; onBack: () => void }) {
  const { t } = useLocalization()
  return <main className="shell"><section className="card" aria-labelledby="title"><LanguageSelector /><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="title">{t('auth.completeRegistration')}</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit}><label>{t('auth.email')}<input name="email" type="email" required maxLength={320} defaultValue={email} autoComplete="email" /></label><label>{t('auth.verificationCode')}<input name="code" required minLength={6} maxLength={6} pattern="[0-9]{6}" inputMode="numeric" autoComplete="one-time-code" /></label><label>{t('auth.displayName')}<input name="displayName" required maxLength={120} autoComplete="name" /></label><label>{t('auth.password')}<input name="password" type="password" required minLength={12} maxLength={128} autoComplete="new-password" aria-describedby={passwordPolicyHintId} /></label><label>{t('auth.retypePassword')}<input name="retypePassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" aria-describedby={passwordPolicyHintId} /></label><PasswordPolicyHint /><button type="submit">{t('admin.createMemberAccount')}</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>{t('auth.requestAnotherCode')}</button></section></main>
}

function PasswordRecoveryForm({ email, onSubmit, error, message, onBack }: { email: string; onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; message: string | null; onBack: () => void }) {
  const { t } = useLocalization()
  return <main className="shell"><section className="card" aria-labelledby="title"><LanguageSelector /><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="title">{t('auth.resetPassword')}</h1>{message && <p role="status">{message}</p>}<form className="auth-form" onSubmit={onSubmit}><label>{t('auth.email')}<input name="email" type="email" required maxLength={320} defaultValue={email} autoComplete="email" /></label><label>{t('auth.recoveryCode')}<input name="code" required minLength={6} maxLength={6} pattern="[0-9]{6}" inputMode="numeric" autoComplete="one-time-code" /></label><label>{t('auth.newPassword')}<input name="newPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" aria-describedby={passwordPolicyHintId} /></label><PasswordPolicyHint /><button type="submit">{t('auth.resetPasswordAction')}</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>{t('auth.requestAnotherCode')}</button></section></main>
}

function ChangePasswordForm({ onSubmit, error, onBack }: { onSubmit: (event: FormEvent<HTMLFormElement>) => void; error: string | null; onBack: () => void }) {
  const { t } = useLocalization()
  return <main className="shell"><section className="card" aria-labelledby="title"><LanguageSelector /><p className="eyebrow">{t('nav.sharedWorkspace')}</p><h1 id="title">{t('auth.changePasswordDescription')}</h1><form className="auth-form" onSubmit={onSubmit}><label>{t('auth.currentPassword')}<input name="currentPassword" type="password" required minLength={1} maxLength={128} autoComplete="current-password" /></label><label>{t('auth.newPassword')}<input name="newPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" aria-describedby={passwordPolicyHintId} /></label><label>{t('auth.retypeNewPassword')}<input name="confirmNewPassword" type="password" required minLength={12} maxLength={128} autoComplete="new-password" aria-describedby={passwordPolicyHintId} /></label><PasswordPolicyHint /><button type="submit">{t('auth.changePassword')}</button></form>{error && <p role="alert">{error}</p>}<button className="link-button" type="button" onClick={onBack}>{t('common.back')}</button></section></main>
}

type AdminPanelProps = {
  section: AdminSection
  invitations: Invitation[]
  users: AdminUser[]
  integrations: Integration[]
  integrationsLoaded: boolean
  integrationPage: number
  integrationTotalCount: number
  credentialsByIntegration: Record<string, IntegrationCredential[]>
  credentialPages: Record<string, number>
  credentialTotals: Record<string, number>
  onCreate: (event: FormEvent<HTMLFormElement>) => void
  onRevokeInvitation: (invitation: Invitation) => void
  onResendInvitation: (invitation: Invitation) => void
  onToggleUser: (user: AdminUser) => void
  onCreateIntegration: (event: FormEvent<HTMLFormElement>) => void
  onCreateCredential: (integration: Integration, event: FormEvent<HTMLFormElement>) => void
  onRevokeCredential: (integration: Integration, credential: IntegrationCredential) => void
  onDeactivateIntegration: (integration: Integration) => void
  onLoadIntegrations: (page: number) => void
  onLoadCredentials: (integration: Integration, page: number) => void
  onSeedDemoData: () => void
  demoDataSeedPending: boolean
  demoDataError: string | null
}

function AdminPanel({ section, ...props }: AdminPanelProps) {
  const { t } = useLocalization()
  const titles: Record<AdminSection, string> = { users: t('nav.users'), invitations: t('nav.invitations'), integrations: t('nav.integrations'), 'demo-data': t('nav.demoData') }
  return <section className="page-section admin-page" aria-labelledby="admin-page-title"><div className="page-header"><div><p className="eyebrow">{t('nav.administration')}</p><h2 id="admin-page-title">{titles[section]}</h2><p className="page-description">{t('admin.administrativeActionsRestricted')}</p></div></div>{section === 'invitations' && <InvitationAdminPanel invitations={props.invitations} now={Date.now()} onCreate={props.onCreate} onRevoke={props.onRevokeInvitation} onResend={props.onResendInvitation} />}{section === 'users' && <UserAdminPanel users={props.users} onToggle={props.onToggleUser} />}{section === 'integrations' && <IntegrationAdminPanel integrations={props.integrations} integrationsLoaded={props.integrationsLoaded} integrationPage={props.integrationPage} integrationTotalCount={props.integrationTotalCount} credentialsByIntegration={props.credentialsByIntegration} credentialPages={props.credentialPages} credentialTotals={props.credentialTotals} onCreate={props.onCreateIntegration} onCreateCredential={props.onCreateCredential} onRevokeCredential={props.onRevokeCredential} onDeactivate={props.onDeactivateIntegration} onLoadIntegrations={props.onLoadIntegrations} onLoadCredentials={props.onLoadCredentials} />}{section === 'demo-data' && <DemoDataAdminPanel error={props.demoDataError} isSubmitting={props.demoDataSeedPending} onSeed={props.onSeedDemoData} />}</section>
}

function DemoDataAdminPanel({ error, isSubmitting, onSeed }: { error: string | null; isSubmitting: boolean; onSeed: () => void }) {
  const { t } = useLocalization()
  return <div className="admin-content"><p>{t('admin.demoDataDescription')}</p><ul><li>{t('admin.demoDataGroupCount')}</li><li>{t('admin.demoDataCustomerCount')}</li><li>{t('admin.demoDataContactCount')}</li><li>{t('admin.demoDataActivityCount')}</li><li>{t('admin.demoDataCommitmentCount')}</li></ul><p className="page-description">{t('admin.demoDataOneTimeWarning')}</p>{error && <p role="alert" className="feedback error-feedback">{error}</p>}<button type="button" disabled={isSubmitting} onClick={onSeed}>{isSubmitting ? t('admin.demoDataLoading') : t('admin.demoDataLoad')}</button></div>
}

function DemoDataWelcomeDialog({ error, isSubmitting, onLoad, onSkip }: { error: string | null; isSubmitting: boolean; onLoad: () => void; onSkip: () => void }) {
  const { t } = useLocalization()
  return <ConfirmationDialog title={t('admin.demoDataWelcomeTitle')} description={<><p>{t('admin.demoDataDescription')}</p><ul><li>{t('admin.demoDataGroupCount')}</li><li>{t('admin.demoDataCustomerCount')}</li><li>{t('admin.demoDataContactCount')}</li><li>{t('admin.demoDataActivityCount')}</li><li>{t('admin.demoDataCommitmentCount')}</li></ul><p>{t('admin.demoDataOneTimeWarning')}</p></>} confirmLabel={t('admin.demoDataLoad')} busyLabel={t('admin.demoDataLoading')} cancelLabel={t('admin.demoDataSkip')} error={error} isSubmitting={isSubmitting} onCancel={onSkip} onConfirm={onLoad} />
}

function InvitationAdminPanel({ invitations, now, onCreate, onRevoke, onResend }: { invitations: Invitation[]; now: number; onCreate: (event: FormEvent<HTMLFormElement>) => void; onRevoke: (invitation: Invitation) => void; onResend: (invitation: Invitation) => void }) {
  const { locale, t, phrase } = useLocalization()
  const invitationStatus = (status: string) => status === 'EXPIRED' ? t('admin.invitationStatus.expired') : status === 'REVOKED' ? t('admin.invitationStatus.revoked') : status === 'CONSUMED' ? t('admin.invitationStatus.consumed') : t('admin.invitationStatus.pending')
  const deliveryStatus = (status: string | null | undefined) => status === 'SENT' ? t('admin.emailStatus.sent') : status === 'FAILED' ? t('admin.emailStatus.failed') : status === 'PENDING' ? t('admin.emailStatus.pending') : t('admin.notAttempted')
  const recipientLanguage = (language: Locale) => language === 'es-ES' ? t('language.spanish') : t('language.english')
  return <div className="admin-content">
    <form className="admin-form" onSubmit={onCreate}>
      <label>{phrase('Invite email')}<input name="email" type="email" required maxLength={320} autoComplete="email" /></label>
      <label>{t('admin.invitationLanguage')}<select name="preferredLanguage" defaultValue={locale}><option value="en">{t('language.english')}</option><option value="es-ES">{t('language.spanish')}</option></select></label>
      <button type="submit">{t('admin.createInvitation')}</button>
    </form>
    <ul className="admin-list">
      {invitations.length === 0 && <li className="empty-state">{t('admin.noInvitations')}</li>}
      {invitations.map(invitation => <li className="admin-list-item" key={invitation.id}>
        <span className="admin-list-content">{invitation.email} — {invitationStatus(invitation.status)} — {t('admin.invitationEmailStatus', { status: deliveryStatus(invitation.lastInvitationEmailDeliveryStatus) })} — {t('admin.recipientLanguage', { language: recipientLanguage(invitation.preferredLanguage) })}{isStalePending(invitation, now) && <><br /><small role="note">{t('admin.unknownDuplicate')}</small></>}</span>
        {canResend(invitation, now) && <button className="admin-list-action" type="button" onClick={() => onResend(invitation)}>{t('admin.resendInvitation')}</button>}
        {invitation.status === 'PENDING' && <button className="admin-list-action" type="button" onClick={() => onRevoke(invitation)}>{t('admin.revokeInvitation')}</button>}
      </li>)}
    </ul>
  </div>
}

function UserAdminPanel({ users, onToggle }: { users: AdminUser[]; onToggle: (user: AdminUser) => void }) {
  const { t } = useLocalization()
  return <div className="admin-content"><ul className="admin-list">{users.length === 0 && <li className="empty-state">{t('admin.noUsers')}</li>}{users.map(member => <li className="admin-list-item" key={member.id}><span className="admin-list-content"><strong>{member.displayName}</strong><br /><small>{member.email} · {t(member.role === 'ADMIN' ? 'identity.role.admin' : 'identity.role.member')} · {t(member.isActive ? 'common.active' : 'common.inactive')}</small></span><button className="admin-list-action" type="button" onClick={() => onToggle(member)}>{t(member.isActive ? 'admin.deactivateUser' : 'admin.reactivateUser')}</button></li>)}</ul></div>
}

function IntegrationAdminPanel({ integrations, integrationsLoaded, integrationPage, integrationTotalCount, credentialsByIntegration, credentialPages, credentialTotals, onCreate, onCreateCredential, onRevokeCredential, onDeactivate, onLoadIntegrations, onLoadCredentials }: { integrations: Integration[]; integrationsLoaded: boolean; integrationPage: number; integrationTotalCount: number; credentialsByIntegration: Record<string, IntegrationCredential[]>; credentialPages: Record<string, number>; credentialTotals: Record<string, number>; onCreate: (event: FormEvent<HTMLFormElement>) => void; onCreateCredential: (integration: Integration, event: FormEvent<HTMLFormElement>) => void; onRevokeCredential: (integration: Integration, credential: IntegrationCredential) => void; onDeactivate: (integration: Integration) => void; onLoadIntegrations: (page: number) => void; onLoadCredentials: (integration: Integration, page: number) => void }) {
  const { t, phrase, locale, formatDate } = useLocalization()
  const [expandedIntegrationId, setExpandedIntegrationId] = useState<string | null>(null)
  const integrationPageCount = Math.max(1, Math.ceil(integrationTotalCount / 10))
  return <div className="admin-content"><form className="admin-form integration-form" onSubmit={onCreate}><div className="form-grid"><label>{phrase('Integration identifier')}<input name="identifier" required minLength={1} maxLength={100} pattern="[a-z0-9][a-z0-9._-]*" placeholder={phrase('erp-production')} /></label><label>{phrase('Integration name')}<input name="name" required minLength={1} maxLength={120} placeholder={phrase('ERP production')} /></label><label>{phrase('First credential name')}<input name="credentialName" required minLength={1} maxLength={120} placeholder={phrase('ERP API key')} /></label><label>{phrase('Expires in days')}<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label></div><label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span><Phrase source={"integration.self.read"} /></span></label><button type="submit">{phrase('Create integration')}</button></form>{!integrationsLoaded ? <button type="button" className="admin-list-action" onClick={() => onLoadIntegrations(1)}>{phrase('Load integrations')}</button> : integrations.length === 0 ? <p className="empty-state">{phrase('No integrations registered.')}</p> : <ul className="admin-list integration-list">{integrations.map(integration => { const credentials = credentialsByIntegration[integration.id] ?? []; const credentialPage = credentialPages[integration.id] ?? 1; const credentialPageCount = Math.max(1, Math.ceil((credentialTotals[integration.id] ?? credentials.length) / 25)); const expanded = expandedIntegrationId === integration.id; return <li className="admin-list-item integration-item" key={integration.id}><div className="admin-list-content"><strong>{integration.name}</strong><br /><small>{integration.identifier} · {integration.status === 'ACTIVE' ? t('common.active') : phrase('Deactivated')}</small><br /><small>{phrase('Created')} {formatDate(integration.createdAtUtc)}</small>{integration.deactivatedAtUtc && <><br /><small>{phrase('Deactivated')} {formatDate(integration.deactivatedAtUtc)}</small></>}</div><div className="integration-actions"><button className="admin-list-action" type="button" onClick={() => setExpandedIntegrationId(expanded ? null : integration.id)}>{expanded ? phrase('Hide credentials') : phrase('View credentials')}</button>{integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onDeactivate(integration)}>{phrase('Deactivate integration')}</button>}</div>{expanded && <div className="integration-details"><h3>{t('admin.credentials')}</h3><form className="admin-form credential-form" onSubmit={event => onCreateCredential(integration, event)}><div className="form-grid"><label>{phrase('Credential name')}<input name="credentialName" required minLength={1} maxLength={120} /></label><label>{phrase('Expires in days')}<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label></div><label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span><Phrase source={"integration.self.read"} /></span></label><button type="submit" disabled={integration.status !== 'ACTIVE'}>{phrase('Create credential')}</button></form>{credentials.length === 0 ? <p className="empty-state">{t('admin.noCredentials')}</p> : <ul className="admin-list">{credentials.map(credential => <li className="admin-list-item" key={credential.id}><span className="admin-list-content"><strong>{credential.name}</strong><br /><small>{credential.keyId} · {credential.status === 'ACTIVE' ? t('common.active') : credential.status === 'EXPIRED' ? phrase('Expired') : phrase('Revoked')} · {phrase('expires')} {formatDate(credential.expiresAtUtc)}</small><br /><small>{credential.permissions.join(', ')}</small></span>{credential.status === 'ACTIVE' && integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onRevokeCredential(integration, credential)}>{phrase('Revoke credential')}</button>}</li>)}</ul>}{credentialPageCount > 1 && <Pagination page={credentialPage} pageCount={credentialPageCount} onPageChange={page => onLoadCredentials(integration, page)} />}</div>}</li> })}</ul>}{integrationPageCount > 1 && <Pagination page={integrationPage} pageCount={integrationPageCount} onPageChange={onLoadIntegrations} />}</div>
}

function LegacyAdminPanel({ invitations, users, integrations, integrationsLoaded, integrationPage, integrationTotalCount, credentialsByIntegration, credentialPages, credentialTotals, onCreate, onRevokeInvitation, onResendInvitation, onToggleUser, onCreateIntegration, onCreateCredential, onRevokeCredential, onDeactivateIntegration, onLoadIntegrations, onLoadCredentials }: {
  invitations: Invitation[]
  users: AdminUser[]
  integrations: Integration[]
  integrationsLoaded: boolean
  integrationPage: number
  integrationTotalCount: number
  credentialsByIntegration: Record<string, IntegrationCredential[]>
  credentialPages: Record<string, number>
  credentialTotals: Record<string, number>
  onCreate: (event: FormEvent<HTMLFormElement>) => void
  onRevokeInvitation: (invitation: Invitation) => void
  onResendInvitation: (invitation: Invitation) => void
  onToggleUser: (user: AdminUser) => void
  onCreateIntegration: (event: FormEvent<HTMLFormElement>) => void
  onCreateCredential: (integration: Integration, event: FormEvent<HTMLFormElement>) => void
  onRevokeCredential: (integration: Integration, credential: IntegrationCredential) => void
  onDeactivateIntegration: (integration: Integration) => void
  onLoadIntegrations: (page: number) => void
  onLoadCredentials: (integration: Integration, page: number) => void
}) {
  const { t, phrase } = useLocalization()
  const [now, setNow] = useState(Date.now())
  const [expandedIntegrationId, setExpandedIntegrationId] = useState<string | null>(null)
  useEffect(() => { const timer = window.setInterval(() => setNow(Date.now()), 1_000); return () => window.clearInterval(timer) }, [])
  const integrationPageCount = Math.max(1, Math.ceil(integrationTotalCount / 10))
  return <div className="admin-panel"><h2><Phrase source={"Administration"} /></h2><form className="auth-form" onSubmit={onCreate}><label><Phrase source={"Invite email"} /><input name="email" type="email" required maxLength={320} autoComplete="email" /></label><button type="submit"><Phrase source={"Create invitation"} /></button></form><h3><Phrase source={"Invitations"} /></h3><ul className="admin-list">{invitations.map(invitation => <li className="admin-list-item" key={invitation.id}><span className="admin-list-content">{invitation.email} - {invitation.status} - invitation email: {invitation.lastInvitationEmailDeliveryStatus ?? 'NOT_ATTEMPTED'}{isStalePending(invitation, now) && <><br /><small role="note"><Phrase source={"The result is unknown; resending may produce a duplicate email."} /></small></>}</span>{canResend(invitation, now) && <button className="admin-list-action" type="button" onClick={() => onResendInvitation(invitation)}><Phrase source={"Resend invitation email"} /></button>}{invitation.status === 'PENDING' && <button className="admin-list-action" type="button" onClick={() => onRevokeInvitation(invitation)}><Phrase source={"Revoke"} /></button>}</li>)}</ul>

    <h3><Phrase source={"Integrations"} /></h3>
    <form className="auth-form integration-form" onSubmit={onCreateIntegration}>
      <label>{phrase('Integration identifier')}<input name="identifier" required minLength={1} maxLength={100} pattern="[a-z0-9][a-z0-9._-]*" placeholder={phrase('erp-production')} /></label>
      <label>{phrase('Integration name')}<input name="name" required minLength={1} maxLength={120} placeholder={phrase('ERP production')} /></label>
      <label>{phrase('First credential name')}<input name="credentialName" required minLength={1} maxLength={120} placeholder={phrase('ERP API key')} /></label>
      <label>{phrase('Expires in days')}<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label>
      <label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span><Phrase source={"integration.self.read"} /></span></label>
      <button type="submit">{phrase('Create integration')}</button>
    </form>
    {!integrationsLoaded ? <button type="button" className="admin-list-action load-integrations" onClick={() => onLoadIntegrations(1)}>{phrase('Load integrations')}</button> : integrations.length === 0 ? <p className="admin-empty">{phrase('No integrations registered.')}</p> : <ul className="admin-list integration-list">{integrations.map(integration => {
      const credentials = credentialsByIntegration[integration.id] ?? []
      const credentialPage = credentialPages[integration.id] ?? 1
      const credentialPageCount = Math.max(1, Math.ceil((credentialTotals[integration.id] ?? credentials.length) / 25))
      const expanded = expandedIntegrationId === integration.id
      return <li className="admin-list-item integration-item" key={integration.id}>
        <div className="admin-list-content"><strong>{integration.name}</strong><br /><small>{integration.identifier} · {integration.status === 'ACTIVE' ? t('common.active') : phrase('Deactivated')}</small><br /><small>{phrase('Created')} {formatDate(integration.createdAtUtc)}</small>{integration.deactivatedAtUtc && <><br /><small>{phrase('Deactivated')} {formatDate(integration.deactivatedAtUtc)}</small></>}</div>
        <div className="integration-actions">
          <button className="admin-list-action" type="button" onClick={() => setExpandedIntegrationId(expanded ? null : integration.id)}>{expanded ? phrase('Hide credentials') : phrase('View credentials')}</button>
          {integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onDeactivateIntegration(integration)}>{phrase('Deactivate integration')}</button>}
        </div>
        {expanded && <div className="integration-details"><h4><Phrase source={"Credentials"} /></h4><form className="auth-form credential-form" onSubmit={event => onCreateCredential(integration, event)}><label>{phrase('Credential name')}<input name="credentialName" required minLength={1} maxLength={120} /></label><label>{phrase('Expires in days')}<input name="expiresInDays" type="number" required min={1} max={1825} defaultValue={365} /></label><label className="checkbox-label"><input name="permission" type="checkbox" checked readOnly /> <span><Phrase source={"integration.self.read"} /></span></label><button type="submit" disabled={integration.status !== 'ACTIVE'}>{phrase('Create credential')}</button></form>{credentials.length === 0 ? <p className="admin-empty">{t('admin.noCredentials')}</p> : <ul className="admin-list">{credentials.map(credential => <li className="admin-list-item" key={credential.id}><span className="admin-list-content"><strong>{credential.name}</strong><br /><small>{credential.keyId} · {credential.status === 'ACTIVE' ? t('common.active') : credential.status === 'EXPIRED' ? phrase('Expired') : phrase('Revoked')} · {phrase('expires')} {formatDate(credential.expiresAtUtc)}</small><br /><small>{credential.permissions.join(', ')}</small></span>{credential.status === 'ACTIVE' && integration.status === 'ACTIVE' && <button className="admin-list-action danger-action" type="button" onClick={() => onRevokeCredential(integration, credential)}>{phrase('Revoke credential')}</button>}</li>)}</ul>}{credentialPageCount > 1 && <Pagination page={credentialPage} pageCount={credentialPageCount} onPageChange={page => onLoadCredentials(integration, page)} />}</div>}
      </li>
    })}</ul>}
    {integrationPageCount > 1 && <Pagination page={integrationPage} pageCount={integrationPageCount} onPageChange={onLoadIntegrations} />}

    <h3><Phrase source={"Users"} /></h3><ul className="admin-list">{users.map(member => <li className="admin-list-item" key={member.id}><span className="admin-list-content">{member.email} - {member.role}</span><button className="admin-list-action" type="button" onClick={() => onToggleUser(member)}>{member.isActive ? 'Deactivate' : 'Reactivate'}</button></li>)}</ul></div>
}

function Pagination({ page, pageCount, onPageChange, ariaLabel, disabled = false }: { page: number; pageCount: number; onPageChange: (page: number) => void; ariaLabel?: string; disabled?: boolean }) {
  const { phrase } = useLocalization()
  if (pageCount <= 1) return null
  return <nav className="pagination" aria-label={ariaLabel ?? phrase('Pagination')}><button type="button" disabled={disabled || page <= 1} onClick={() => onPageChange(page - 1)}><Phrase source={"Previous"} /></button><span><PageCount page={page} total={pageCount} /></span><button type="button" disabled={disabled || page >= pageCount} onClick={() => onPageChange(page + 1)}><Phrase source={"Next"} /></button></nav>
}

function IntegrationSecretModal({ result, onClose }: { result: IntegrationSecretResponse; onClose: () => void }) {
  const { phrase } = useLocalization()
  const [copied, setCopied] = useState(false)
  if (!result.secret) return null
  const copySecret = async () => {
    try {
      await navigator.clipboard.writeText(result.secret as string)
      setCopied(true)
    } catch { setCopied(false) }
  }
  return <div className="secret-overlay" role="dialog" aria-modal="true" aria-labelledby="secret-title"><div className="secret-dialog"><h2 id="secret-title"><Phrase source={"Credential secret — copy it now"} /></h2><p><Phrase source={"This secret is shown only once. It cannot be recovered after closing this window."} /></p><output className="secret-value" aria-label={phrase('Generated API key')}>{result.secret}</output><div className="secret-actions"><button type="button" onClick={() => void copySecret()}><Phrase source={"Copy secret"} /></button><button type="button" onClick={onClose}><Phrase source={"Close"} /></button></div>{copied && <p role="status"><Phrase source={"Secret copied to the clipboard."} /></p>}</div></div>
}

function formatDate(value: string) {
  const date = new Date(value)
  return Number.isNaN(date.valueOf()) ? value : date.toLocaleString()
}

function isStalePending(invitation: Invitation, now: number) {
  return invitation.lastInvitationEmailDeliveryStatus === 'PENDING' && invitation.lastInvitationEmailAttemptAtUtc != null && now - Date.parse(invitation.lastInvitationEmailAttemptAtUtc) >= 60_000
}

function canResend(invitation: Invitation, now: number) {
  return invitation.status === 'PENDING' && (invitation.lastInvitationEmailDeliveryStatus === 'FAILED' || isStalePending(invitation, now))
}

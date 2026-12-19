import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import PropTypes from 'prop-types'
import Icon from './Icon'
import NotificationPanel from './NotificationPanel'
import Assistant, { DOCK_MAX, DOCK_MIN } from './Assistant'
import { COMMANDS, registerCommand } from '../utils/appCommands'
import { AssistantDockContext } from '../contexts/AssistantDockContext'
import authService from '../services/authService'
import signalRService from '../services/signalRService'
import { useBranding } from '../contexts/BrandingContext'
import notificationService from '../services/notificationService'
import workflowService from '../services/workflowService'
import { countLabel, onApprovalsChanged } from '../pages/Approvals/approvalCount'
import { useTheme } from '../contexts/ThemeContext'
import { userCan } from '../utils/permissions'
import { visibleSettingsGroups } from '../pages/Settings/settingsSections'
import ProjectSwitcher from './ProjectSwitcher'
import ShortcutsHost from './Shortcuts/ShortcutsHost'
import { stopTour } from '../utils/tour'
import { NAV_ITEMS } from './navItems'
import accountService from '../services/accountService'
import { changeLanguage, currentLanguage } from '../i18n'
import { languageInfo, matchLanguage, takeLanguageChosenBeforeSignIn } from '../i18n/languages'
import { useProjects } from '../contexts/ProjectContext'
import { resetProjects } from '../services/projectState'
import { loadPreferences } from '../services/preferenceStore'
import { formatShortcut, isMacPlatform } from '../utils/shortcuts'
import './Layout.css'

const MAC = isMacPlatform()
const PALETTE_KEYS = formatShortcut(['mod', 'K'], MAC)
const PALETTE_KEYS_EVERYWHERE = formatShortcut(['mod', 'Shift', 'K'], MAC)

/** Groups the user closed; every group starts open. */
const CLOSED_GROUPS_KEY = 'fulow.nav.closedGroups'

function readClosedGroups() {
  try {
    return new Set(JSON.parse(localStorage.getItem(CLOSED_GROUPS_KEY) ?? '[]'))
  } catch {
    return new Set()
  }
}

const ASSISTANT_OPEN_KEY = 'fulow.assistant.open'
const ASSISTANT_WIDTH_KEY = 'fulow.assistant.width'
const clampDock = (width) => Math.min(DOCK_MAX, Math.max(DOCK_MIN, width))

function Layout({ children }) {
const location = useLocation()
const navigate = useNavigate()
const { toggleTheme, isDark } = useTheme()
const { t, i18n } = useTranslation('layout')
  const [closedGroups, setClosedGroups] = useState(readClosedGroups)

  const toggleGroup = (key) => {
    setClosedGroups(previous => {
      const next = new Set(previous)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      try { localStorage.setItem(CLOSED_GROUPS_KEY, JSON.stringify([...next])) } catch { /* private mode */ }
      return next
    })
  }
const [showUserMenu, setShowUserMenu] = useState(false)
const userMenuRef = useRef(null)

// The account menu closes on a click outside it or on Escape.
useEffect(() => {
  if (!showUserMenu) return undefined
  const onDown = (e) => { if (userMenuRef.current && !userMenuRef.current.contains(e.target)) setShowUserMenu(false) }
  const onKey = (e) => { if (e.key === 'Escape') setShowUserMenu(false) }
  document.addEventListener('mousedown', onDown)
  document.addEventListener('keydown', onKey)
  return () => { document.removeEventListener('mousedown', onDown); document.removeEventListener('keydown', onKey) }
}, [showUserMenu])
const [isSidebarCollapsed, setIsSidebarCollapsed] = useState(false)
const [isMobileMenuOpen, setIsMobileMenuOpen] = useState(false)
const [isNotificationOpen, setIsNotificationOpen] = useState(false)
const [isPaletteOpen, setIsPaletteOpen] = useState(false)
const [unseenCount, setUnseenCount] = useState(0)
const user = authService.getCurrentUser()
const { title: brandingTitle } = useBranding()
const { current: currentProject } = useProjects()
const projectSlug = currentProject?.slug ?? 'default'
// eslint-disable-next-line react-hooks/exhaustive-deps -- the permissions change with the project
const showSettings = useMemo(() => visibleSettingsGroups(userCan).length > 0, [projectSlug])
// eslint-disable-next-line react-hooks/exhaustive-deps -- the permissions change with the project
const canUseAssistant = useMemo(() => userCan('AiAssistantManagement.Use'), [projectSlug])

  // The assistant docks next to the sidebar and pushes the page aside. Whether it is open and how wide it is stay
  // between visits. Its own page (/assistant) has no dock.
  const [assistantOpen, setAssistantOpen] = useState(() => { try { return localStorage.getItem(ASSISTANT_OPEN_KEY) === '1' } catch { return false } })
  const [assistantWidth, setAssistantWidth] = useState(() => { try { return clampDock(Number(localStorage.getItem(ASSISTANT_WIDTH_KEY)) || 420) } catch { return 420 } })
  const [dockConversation, setDockConversation] = useState(null)
  const onAssistantPage = location.pathname === '/assistant' || location.pathname.startsWith('/assistant/')
  const dockOpen = canUseAssistant && assistantOpen && !onAssistantPage

  const setDock = useCallback((open) => {
    setAssistantOpen(open)
    try { localStorage.setItem(ASSISTANT_OPEN_KEY, open ? '1' : '0') } catch { /* private mode */ }
  }, [])

  const resizeDock = useCallback((width) => {
    setAssistantWidth(width)
    try { localStorage.setItem(ASSISTANT_WIDTH_KEY, String(width)) } catch { /* private mode */ }
  }, [])

  // The editor attached to the dock (useAssistantEditor): the assistant reads it and proposes drafts to it.
  const [editorTarget, setEditorTarget] = useState(null)
  const editorRef = useRef(null)
  useEffect(() => { editorRef.current = editorTarget }, [editorTarget])

  const attachEditor = useCallback((target) => {
    if (editorRef.current && editorRef.current.id !== target.id) editorRef.current.onDiscard?.()
    editorRef.current = target
    setEditorTarget(target)
    setDock(true)
  }, [setDock])

  const detachEditor = useCallback((id) => {
    if (editorRef.current?.id !== id) return

    editorRef.current.onDiscard?.()
    editorRef.current = null
    setEditorTarget(null)
  }, [])

  const closeDock = useCallback(() => {
    if (editorRef.current) detachEditor(editorRef.current.id)
    setDock(false)
  }, [detachEditor, setDock])

  // Where the dock ends, for a dialog that opens beside it (an editor attached to the assistant).
  useEffect(() => {
    const offset = dockOpen && window.innerWidth > 768 ? `${(isSidebarCollapsed ? 70 : 250) + assistantWidth}px` : '0px'
    document.documentElement.style.setProperty('--assistant-offset', offset)
  }, [dockOpen, isSidebarCollapsed, assistantWidth])

  const toggleDock = useCallback(() => {
    if (onAssistantPage) return
    if (assistantOpen) closeDock()
    else setDock(true)
  }, [assistantOpen, onAssistantPage, setDock, closeDock])

  // Ctrl+J (Cmd+J on a Mac) opens and closes it; the command palette opens it.
  useEffect(() => {
    if (!canUseAssistant) return undefined

    const onKey = (e) => {
      if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'j') {
        e.preventDefault()
        toggleDock()
      }
    }

    document.addEventListener('keydown', onKey)
    const unregister = registerCommand(COMMANDS.openAssistant, () => { if (!onAssistantPage) setDock(true) })

    return () => { document.removeEventListener('keydown', onKey); unregister() }
  }, [canUseAssistant, toggleDock, onAssistantPage, setDock])

  // The assistant's page handing its conversation to the dock, when the assistant opened another page.
  const continueInDock = useCallback((conversationId) => {
    setDockConversation(conversationId ? { id: conversationId } : null)
    setDock(true)
  }, [setDock])

  // A page's AI button: the dock opens and asks about what the page shows, in a conversation of its own.
  const [dockAsk, setDockAsk] = useState(null)
  const ask = useCallback((question) => {
    setDockAsk({ ...question, id: crypto.randomUUID?.() ?? String(Math.random()) })
    setDock(true)
  }, [setDock])
  const clearAsk = useCallback(() => setDockAsk(null), [])

  const assistantDock = useMemo(() => ({
    available: canUseAssistant,
    continueInDock,
    attachEditor,
    detachEditor,
    ask,
    editorId: editorTarget?.id ?? null,
  }), [canUseAssistant, continueInDock, attachEditor, detachEditor, ask, editorTarget])

  // The signed-in user's preferences (theme, workflow view): asked once when the panel opens after sign-in.
  useEffect(() => {
    loadPreferences()
  }, [])

  // Signing out ends a guided tour.
  useEffect(() => stopTour, [])

  useEffect(() => {
    setIsMobileMenuOpen(false)
  }, [location.pathname])

  useEffect(() => {
    const handleEscape = (e) => {
      if (e.key === 'Escape' && isMobileMenuOpen) {
        setIsMobileMenuOpen(false)
      }
    }

    document.addEventListener('keydown', handleEscape)
    return () => document.removeEventListener('keydown', handleEscape)
  }, [isMobileMenuOpen])

  useEffect(() => {
    if (isMobileMenuOpen) {
      document.body.style.overflow = 'hidden'
    } else {
      document.body.style.overflow = ''
    }

    return () => {
      document.body.style.overflow = ''
    }
  }, [isMobileMenuOpen])

  const fetchUnseenCount = useCallback(async () => {
    try {
      const response = await notificationService.getNotifications({ pageIndex: 0, itemCount: 100 })
      if (response?.isSuccess) {
        const items = response.data ?? []
        setUnseenCount(items.filter(n => !n.seenDate).length)
      }
    } catch (error) {
      // Ignore fetch errors for notification badge
      console.debug('Failed to fetch notification count:', error)
    }
  }, [])

  useEffect(() => {
    fetchUnseenCount()
    const interval = setInterval(fetchUnseenCount, 60000)
    return () => clearInterval(interval)
  }, [fetchUnseenCount])

  // The language saved in the profile follows the user to another browser: it wins over this browser's choice,
  // unless the user picked one on the login page just now, which is then saved to the profile.
  useEffect(() => {
    if (takeLanguageChosenBeforeSignIn()) {
      accountService.updateLanguage(languageInfo(currentLanguage()).api).catch(() => {})
      return
    }

    let active = true
    accountService.getDetail(user?.id)
      .then(response => {
        const saved = matchLanguage((response?.data ?? response)?.preferredLanguage)
        if (active && saved && saved !== currentLanguage()) changeLanguage(saved)
      })
      .catch(() => { /* the browser's choice stays */ })
    return () => { active = false }
  // eslint-disable-next-line react-hooks/exhaustive-deps -- once per sign-in
  }, [])

  // Approvals that wait for this user. A user who may not list them sees no count.
  const [approvalCount, setApprovalCount] = useState(0)

  const fetchApprovalCount = useCallback(async () => {
    try {
      const response = await workflowService.getApprovals()
      setApprovalCount(response?.isSuccess ? (response.data ?? []).length : 0)
    } catch {
      setApprovalCount(0)
    }
  }, [])

  useEffect(() => {
    fetchApprovalCount()
    const interval = setInterval(fetchApprovalCount, 60000)
    const off = onApprovalsChanged(fetchApprovalCount)
    return () => { clearInterval(interval); off() }
  }, [fetchApprovalCount])

  const handleNotificationClose = useCallback(() => {
    setIsNotificationOpen(false)
    fetchUnseenCount()
  }, [fetchUnseenCount])

  const isActive = (path) => {
    return location.pathname === path || location.pathname.startsWith(path + '/')
  }

  const isExactActive = (path) => {
    return location.pathname === path
  }

  const handleLogout = async () => {
    await signalRService.disconnect().catch(() => {})
    resetProjects()
    // Signing out at the identity provider leaves the page; it returns to the login page itself.
    if (!(await authService.logout())) navigate('/login')
  }

  const toggleSidebar = () => {
    setIsSidebarCollapsed(!isSidebarCollapsed)
  }

  const toggleMobileMenu = () => {
    setIsMobileMenuOpen(!isMobileMenuOpen)
  }

  return (
    <div className="layout">
      <button
        className="mobile-menu-toggle"
        onClick={toggleMobileMenu}
        aria-label={t('toggleMenu')}
      >
        <Icon name={isMobileMenuOpen ? 'close' : 'menu'} size={24} />
      </button>

      <div
        className={`sidebar-backdrop ${isMobileMenuOpen ? 'visible' : ''}`}
        onClick={() => setIsMobileMenuOpen(false)}
        aria-hidden="true"
      />

      <nav className={`sidebar ${isSidebarCollapsed ? 'collapsed' : ''} ${isMobileMenuOpen ? 'mobile-open' : ''}`}>
        <div className="sidebar-header">
          <div className="sidebar-header-top">
            <Link to="/dashboard" className="logo-link">
              <svg className="logo logo-mark" viewBox="0 0 144 96" role="img" aria-label={t('logoAlt')}>
                <path d="M47.79 68.80A18.69 18.69 0 0 1 68.80 47.79L48.21 27.20A18.69 18.69 0 0 1 27.20 48.21Z" fill="currentColor" />
                <rect x="0" y="48" width="48" height="48" rx="4.8" fill="currentColor" />
                <circle cx="72" cy="24" r="24" fill="currentColor" />
                <circle cx="120" cy="72" r="24" fill="#6BA3BE" />
              </svg>
              {!isSidebarCollapsed && (
                <div className="logo-text">
                  <h1>{brandingTitle}</h1>
                </div>
              )}
            </Link>
            {!isSidebarCollapsed && (
              <button
                className="sidebar-toggle"
                onClick={toggleSidebar}
                title={t('collapseSidebar')}
                aria-label={t('collapseSidebar')}
              >
                <Icon name="chevron_left" size={24} />
              </button>
            )}
          </div>
          {isSidebarCollapsed && (
            <button
              className="sidebar-toggle"
              onClick={toggleSidebar}
              title={t('expandSidebar')}
              aria-label={t('expandSidebar')}
            >
              <Icon name="chevron_right" size={24} />
            </button>
          )}
          {/* The command palette: records, pages and actions in one search box (Ctrl+K, or Ctrl+Shift+K in the workflow builder; ⌘ on a Mac). */}
          <button
            type="button"
            className={`sidebar-search-btn${isSidebarCollapsed ? ' is-collapsed' : ''}`}
            onClick={() => setIsPaletteOpen(true)}
            data-tour="nav.search"
            title={t('shortcuts:palette.buttonTitle', { keys: PALETTE_KEYS, everywhere: PALETTE_KEYS_EVERYWHERE })}
            aria-label={t('shortcuts:palette.open')}
            aria-haspopup="dialog"
            aria-keyshortcuts={MAC ? 'Meta+K Meta+Shift+K' : 'Control+K Control+Shift+K'}
          >
            <Icon name="search" size={18} />
            {!isSidebarCollapsed && (
              <>
                <span className="sidebar-search-text">{t('shortcuts:palette.button')}</span>
                <kbd className="sidebar-search-kbd">{PALETTE_KEYS}</kbd>
              </>
            )}
          </button>
        </div>
        <ProjectSwitcher collapsed={isSidebarCollapsed} />
        <ul className="nav-menu">
          {NAV_ITEMS.map(item => {
            if (item.children) {
              const childActive = item.children.some(child => isActive(child.to))

              // A collapsed sidebar has no room for a group header: show the pages themselves.
              if (isSidebarCollapsed) {
                return item.children.map(child => (
                  <li key={child.to} className={isActive(child.to) ? 'active' : ''}>
                    <Link to={child.to} title={t(child.labelKey)} data-tour={child.tour}>
                      <Icon name={child.icon} size={20} />
                    </Link>
                  </li>
                ))
              }

              const open = !closedGroups.has(item.key) || childActive

              return (
                <li key={item.key} className={'nav-group' + (childActive ? ' has-active' : '')}>
                  <button
                    type="button"
                    className="nav-group-header"
                    onClick={() => toggleGroup(item.key)}
                    aria-expanded={open}
                    data-tour={item.tour}
                  >
                    <Icon name={item.icon} size={20} />
                    <span className="nav-group-label">{t(item.labelKey)}</span>
                    <Icon name="expand_more" size={18} className={'nav-group-chevron' + (open ? ' is-open' : '')} />
                  </button>
                  {open && (
                    <ul className="nav-submenu">
                      {item.children.map(child => (
                        <li key={child.to} className={isActive(child.to) ? 'active' : ''}>
                          <Link to={child.to} title={t(child.labelKey)} data-tour={child.tour}>
                            <Icon name={child.icon} size={18} />
                            <span>{t(child.labelKey)}</span>
                          </Link>
                        </li>
                      ))}
                    </ul>
                  )}
                </li>
              )
            }

            return (
            <li key={item.to} className={(item.exact ? isExactActive(item.to) : isActive(item.to)) ? 'active' : ''}>
              {item.to === '/approvals' ? (
                <Link to="/approvals" title={approvalCount ? t('approvalsWaiting', { count: approvalCount }) : t('nav.approvals')} data-tour={item.tour}>
                  <Icon name={item.icon} size={20} />
                  {!isSidebarCollapsed && <span>{t(item.labelKey)}</span>}
                  {countLabel(approvalCount) && (
                    <span className={`nav-count${isSidebarCollapsed ? ' nav-count--dot' : ''}`} aria-label={t('waiting', { count: approvalCount })}>
                      {isSidebarCollapsed ? '' : countLabel(approvalCount)}
                    </span>
                  )}
                </Link>
              ) : (
                <Link to={item.to} title={t(item.titleKey ?? item.labelKey)} data-tour={item.tour}>
                  <Icon name={item.icon} size={20} />
                  {!isSidebarCollapsed && <span>{t(item.labelKey)}</span>}
                </Link>
              )}
            </li>
            )
          })}

          {/* Every setting is in one place; shown when the user may open at least one section. */}
          {showSettings && (
            <>
              <li className="nav-divider" role="separator" aria-hidden="true" />
              <li className={isActive('/settings') ? 'active' : ''}>
                <Link to="/settings" title={t('nav.settings')} data-tour="nav.settings">
                  <Icon name="settings" size={20} />
                  {!isSidebarCollapsed && <span>{t('nav.settings')}</span>}
                </Link>
              </li>
            </>
          )}
        </ul>


        {/* User Menu at Bottom */}
        <div className="sidebar-footer">

          {/* External Links & Theme Toggle */}
          <div className="sidebar-actions">


            {/* Notifications */}
            <button
              className="sidebar-action-btn notification-trigger-btn"
              onClick={() => setIsNotificationOpen(true)}
              title={t('notifications')}
              aria-label={t('notifications')}
              data-tour="nav.notifications"
            >
              <Icon name="notifications" size={20} />
              {unseenCount > 0 && (
                <span className="notification-badge">{unseenCount > 99 ? '99+' : unseenCount}</span>
              )}
            </button>

            {/* The assistant: opens next to the sidebar and pushes the page aside */}
            {canUseAssistant && (
              <button
                className={`sidebar-action-btn assistant-trigger-btn${dockOpen ? ' is-active' : ''}`}
                onClick={() => (onAssistantPage ? undefined : toggleDock())}
                disabled={onAssistantPage}
                title={`${t('assistant')} (${formatShortcut(['mod', 'J'], MAC)})`}
                aria-label={t('assistant')}
                data-tour="nav.assistant"
                aria-pressed={dockOpen}
              >
                <Icon name="smart_toy" size={20} />
              </button>
            )}
          </div>

          <div className="user-menu-container" ref={userMenuRef}>
            <button
              className="user-menu-trigger"
              onClick={() => setShowUserMenu(!showUserMenu)}
              title={user?.username || t('user')}
              aria-label={t('accountMenu', { name: user?.username || t('user') })}
              aria-expanded={showUserMenu}
              data-tour="nav.account"
            >
                <Icon name="person" size={20} />
              {!isSidebarCollapsed && (
                <>
                  <div className="user-info">
                    <span className="user-name">{user?.username || t('user')}</span>
                  </div>
                  <Icon name={showUserMenu ? 'expand_less' : 'expand_more'} size={20} />
                </>
              )}
            </button>

            {showUserMenu && (
              <div className={`user-menu-dropdown${isSidebarCollapsed ? ' user-menu-dropdown--collapsed' : ''}`}>
                <button onClick={() => { setShowUserMenu(false); navigate('/profile') }} className="profile-button" data-tour="account.profile">
                  <Icon name="account_circle" size={20} />
                  <span>{t('profile')}</span>
                </button>
                <button onClick={(e) => { setShowUserMenu(false); toggleTheme(e) }} className="profile-button theme-toggle-btn" data-tour="account.theme">
                  <Icon name={isDark ? 'light_mode' : 'dark_mode'} size={20} />
                  <span>{isDark ? t('lightMode') : t('darkMode')}</span>
                </button>
                <button onClick={handleLogout} className="logout-button" data-tour="account.sign-out">
                  <Icon name="logout" size={20} />
                  <span>{t('signOut')}</span>
                </button>
              </div>
            )}
          </div>
        </div>
      </nav>
      <main
        className={`main-content ${isSidebarCollapsed ? 'sidebar-collapsed' : ''}${dockOpen ? ' assistant-open' : ''}`}
        style={dockOpen ? { '--assistant-width': `${assistantWidth}px` } : undefined}
      >
        {/* Keyed by the project and the language: switching remounts the page, which loads the new project's data
            and rebuilds every text, including those formatted outside React. */}
        <div className="project-scope" key={`${projectSlug}:${i18n.language}`}>
          <AssistantDockContext.Provider value={assistantDock}>
            {children}
          </AssistantDockContext.Provider>
        </div>
      </main>
      <NotificationPanel isOpen={isNotificationOpen} onClose={handleNotificationClose} />
      {dockOpen && (
        <div className="as-dock-host" data-klavoz-ui="assistant" style={{ '--assistant-width': `${assistantWidth}px`, '--as-dock-left': isSidebarCollapsed ? '70px' : '250px' }}>
          <Assistant
            key={projectSlug}
            variant="dock"
            conversationId={dockConversation?.id ?? null}
            rememberKey={`fulow.assistant.conversation.${projectSlug}`}
            onClose={closeDock}
            ask={dockAsk}
            onAsked={clearAsk}
            editor={editorTarget}
            onDetachEditor={() => editorTarget && detachEditor(editorTarget.id)}
            width={assistantWidth}
            onResize={resizeDock}
          />
        </div>
      )}
      <ShortcutsHost paletteOpen={isPaletteOpen} onPaletteOpenChange={setIsPaletteOpen} showSettings={showSettings} />
    </div>
  )
}

Layout.propTypes = {
  children: PropTypes.node.isRequired
}

export default Layout


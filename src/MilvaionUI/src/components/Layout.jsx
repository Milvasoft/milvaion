import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useState, useEffect, useCallback, useMemo } from 'react'
import PropTypes from 'prop-types'
import Icon from './Icon'
import NotificationPanel from './NotificationPanel'
import Assistant from './Assistant'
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
import { useProjects } from '../contexts/ProjectContext'
import { resetProjects } from '../services/projectState'
import './Layout.css'

/*
 * The operational pages. Everything that configures Milvaion - branding, notifications, AI,
 * integrations and access - is in the settings hub behind the Settings entry below them.
 */
const NAV_ITEMS = [
  { to: '/dashboard', icon: 'dashboard', label: 'Dashboard' },
  { to: '/jobs', icon: 'work', label: 'Jobs' },
  { to: '/workflows', icon: 'account_tree', label: 'Workflows' },
  { to: '/approvals', icon: 'how_to_reg', label: 'Approvals' },
  { to: '/executions', icon: 'assignment', label: 'Executions' },
  { to: '/upcoming', icon: 'schedule_send', label: 'Upcoming Executions' },
  { to: '/failed-executions', icon: 'error', label: 'Failed Executions' },
  { to: '/logs', icon: 'terminal', label: 'Logs' },
  { to: '/tags', icon: 'label', label: 'Tags' },
  { to: '/calendars', icon: 'event_busy', label: 'Calendars', title: 'Exclusion Calendars' },
  { to: '/workers', icon: 'engineering', label: 'Workers' },
  { to: '/admin', icon: 'monitor_heart', label: 'Monitoring', exact: true },
  { to: '/reports', icon: 'analytics', label: 'Reports' },
  { to: '/ai-usage', icon: 'monitoring', label: 'AI Usage' },
  { to: '/ai-evals', icon: 'fact_check', label: 'AI Evaluations' },
]

function Layout({ children }) {
const location = useLocation()
const navigate = useNavigate()
const { toggleTheme, isDark } = useTheme()
const [showUserMenu, setShowUserMenu] = useState(false)
const [isSidebarCollapsed, setIsSidebarCollapsed] = useState(false)
const [isMobileMenuOpen, setIsMobileMenuOpen] = useState(false)
const [isNotificationOpen, setIsNotificationOpen] = useState(false)
const [unseenCount, setUnseenCount] = useState(0)
const user = authService.getCurrentUser()
const { title: brandingTitle } = useBranding()
const { current: currentProject } = useProjects()
const projectSlug = currentProject?.slug ?? 'default'
// eslint-disable-next-line react-hooks/exhaustive-deps -- the permissions change with the project
const showSettings = useMemo(() => visibleSettingsGroups(userCan).length > 0, [projectSlug])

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
        aria-label="Toggle menu"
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
              <img src={`${import.meta.env.BASE_URL}logo.png`} alt="Milvaion Logo" className="logo" />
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
                title="Collapse sidebar"
                aria-label="Collapse sidebar"
              >
                <Icon name="chevron_left" size={24} />
              </button>
            )}
          </div>
          {isSidebarCollapsed && (
            <button
              className="sidebar-toggle"
              onClick={toggleSidebar}
              title="Expand sidebar"
              aria-label="Expand sidebar"
            >
              <Icon name="chevron_right" size={24} />
            </button>
          )}
        </div>
        <ProjectSwitcher collapsed={isSidebarCollapsed} />
        <ul className="nav-menu">
          {NAV_ITEMS.map(item => (
            <li key={item.to} className={(item.exact ? isExactActive(item.to) : isActive(item.to)) ? 'active' : ''}>
              {item.to === '/approvals' ? (
                <Link to="/approvals" title={approvalCount ? `Approvals (${approvalCount} waiting)` : 'Approvals'}>
                  <Icon name={item.icon} size={20} />
                  {!isSidebarCollapsed && <span>{item.label}</span>}
                  {countLabel(approvalCount) && (
                    <span className={`nav-count${isSidebarCollapsed ? ' nav-count--dot' : ''}`} aria-label={`${approvalCount} waiting`}>
                      {isSidebarCollapsed ? '' : countLabel(approvalCount)}
                    </span>
                  )}
                </Link>
              ) : (
                <Link to={item.to} title={item.title ?? item.label}>
                  <Icon name={item.icon} size={20} />
                  {!isSidebarCollapsed && <span>{item.label}</span>}
                </Link>
              )}
            </li>
          ))}

          {/* Every setting is in one place; shown when the user may open at least one section. */}
          {showSettings && (
            <>
              <li className="nav-divider" role="separator" aria-hidden="true" />
              <li className={isActive('/settings') ? 'active' : ''}>
                <Link to="/settings" title="Settings">
                  <Icon name="settings" size={20} />
                  {!isSidebarCollapsed && <span>Settings</span>}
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
              title="Notifications"
              aria-label="Notifications"
            >
              <Icon name="notifications" size={20} />
              {unseenCount > 0 && (
                <span className="notification-badge">{unseenCount > 99 ? '99+' : unseenCount}</span>
              )}
            </button>

            {/* Theme Toggle with Circular Reveal Animation */}
            <button
              className="sidebar-action-btn theme-toggle-btn"
              onClick={(e) => toggleTheme(e)}
              title={isDark ? 'Switch to Light Mode' : 'Switch to Dark Mode'}
              aria-label={isDark ? 'Switch to Light Mode' : 'Switch to Dark Mode'}
            >
              <Icon name={isDark ? 'light_mode' : 'dark_mode'} size={20} />
            </button>


            {/* Documentation Link */}
            {!isSidebarCollapsed && (
              <a
                href="https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/milvaion-doc-guide"
                target="_blank"
                rel="noopener noreferrer"
                className="sidebar-action-btn"
                title="Documentation"
              >
                <Icon name="description" size={20} />
              </a>
            )}

            {/* GitHub Link */}
            {!isSidebarCollapsed && (
              <a
                href="https://github.com/Milvasoft"
                target="_blank"
                rel="noopener noreferrer"
                className="sidebar-action-btn"
                title="GitHub"
              >
                <svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor">
                  <path d="M12 0c-6.626 0-12 5.373-12 12 0 5.302 3.438 9.8 8.207 11.387.599.111.793-.261.793-.577v-2.234c-3.338.726-4.033-1.416-4.033-1.416-.546-1.387-1.333-1.756-1.333-1.756-1.089-.745.083-.729.083-.729 1.205.084 1.839 1.237 1.839 1.237 1.07 1.834 2.807 1.304 3.492.997.107-.775.418-1.305.762-1.604-2.665-.305-5.467-1.334-5.467-5.931 0-1.311.469-2.381 1.236-3.221-.124-.303-.535-1.524.117-3.176 0 0 1.008-.322 3.301 1.23.957-.266 1.983-.399 3.003-.404 1.02.005 2.047.138 3.006.404 2.291-1.552 3.297-1.23 3.297-1.23.653 1.653.242 2.874.118 3.176.77.84 1.235 1.911 1.235 3.221 0 4.609-2.807 5.624-5.479 5.921.43.372.823 1.102.823 2.222v3.293c0 .319.192.694.801.576 4.765-1.589 8.199-6.086 8.199-11.386 0-6.627-5.373-12-12-12z"/>
                </svg>
              </a>
            )}
          </div>

          <div className="user-menu-container">
            <button
              className="user-menu-trigger"
              onClick={() => setShowUserMenu(!showUserMenu)}
              title={user?.username || 'User'}
              aria-label={`Account menu for ${user?.username || 'User'}`}
            >
                <Icon name="person" size={20} />
              {!isSidebarCollapsed && (
                <>
                  <div className="user-info">
                    <span className="user-name">{user?.username || 'User'}</span>
                  </div>
                  <Icon name={showUserMenu ? 'expand_less' : 'expand_more'} size={20} />
                </>
              )}
            </button>

            {!isSidebarCollapsed && showUserMenu && (
              <div className="user-menu-dropdown">
                <button onClick={() => { setShowUserMenu(false); navigate('/profile') }} className="profile-button">
                  <Icon name="account_circle" size={20} />
                  <span>Profile</span>
                </button>
                <button onClick={handleLogout} className="logout-button">
                  <Icon name="logout" size={20} />
                  <span>Sign Out</span>
                </button>
              </div>
            )}
          </div>
        </div>
      </nav>
      <main className={`main-content ${isSidebarCollapsed ? 'sidebar-collapsed' : ''}`}>
        {/* Keyed by the project: switching remounts the page, which loads the new project's data. */}
        <div className="project-scope" key={projectSlug}>
          {children}
        </div>
      </main>
      <NotificationPanel isOpen={isNotificationOpen} onClose={handleNotificationClose} />
      <Assistant key={projectSlug} />
    </div>
  )
}

Layout.propTypes = {
  children: PropTypes.node.isRequired
}

export default Layout


import { lazy, Suspense, useMemo, useState } from 'react'
import { NavLink, Navigate, useNavigate, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import { SkeletonCard } from '../../components/Skeleton'
import { userCan } from '../../utils/permissions'
import { SettingsHubContext } from './settingsHubContext'
import { findSettingsSection, settingsPath, visibleSettingsGroups } from './settingsSections'
import './SettingsHub.css'

/*
 * The pages behind each section. They are the same pages that used to sit in the sidebar;
 * inside the hub they leave their title to it and put their buttons in its header.
 */
const SECTION_PAGES = {
  branding: lazy(() => import('./BrandingSettings')),
  configuration: lazy(() => import('../Configuration/Configuration')),
  'notification-channels': lazy(() => import('../NotificationChannels/NotificationChannelList')),
  'alert-rules': lazy(() => import('./AlertRuleSettings')),
  'ai-connections': lazy(() => import('../AiConnections/AiConnectionList')),
  'ai-memory': lazy(() => import('../AiMemory/AiMemoryList')),
  'ai-agent': lazy(() => import('../AiAgent/AiAgentPage')),
  'knowledge-bases': lazy(() => import('../KnowledgeBases/KnowledgeBaseList')),
  'ai-budgets': lazy(() => import('../AiUsage/AiBudgetList')),
  connectors: lazy(() => import('../Connectors/ConnectorList')),
  jira: lazy(() => import('./JiraSettings')),
  secrets: lazy(() => import('../Secrets/SecretList')),
  'single-sign-on': lazy(() => import('../IdentityProviders/IdentityProviderList')),
  users: lazy(() => import('../UserManagement/UserList')),
  roles: lazy(() => import('../UserManagement/RoleList')),
  'api-keys': lazy(() => import('../UserManagement/ApiKeyList')),
  'activity-logs': lazy(() => import('../UserManagement/ActivityLogList')),
  'audit-forwarding': lazy(() => import('../AuditForwarders/AuditForwarderList')),
  projects: lazy(() => import('../Projects/ProjectList')),
  import: lazy(() => import('../Import/ImportPage')),
  'kv-store': lazy(() => import('../KeyValue/KvList')),
  limits: lazy(() => import('../Limits/LimitList')),
  'git-sync': lazy(() => import('../GitSync/GitSyncPage')),
}

/**
 * One place for the settings: a list of sections on the left, the chosen one on the right.
 * On a phone the list becomes a picker above the section.
 */
function SettingsHub() {
  const { section: sectionId } = useParams()
  const navigate = useNavigate()
  // Re-renders on a language change; the section labels below translate when they are read.
  const { t } = useTranslation('settings')
  const groups = useMemo(() => visibleSettingsGroups(userCan), [])
  const allowed = useMemo(() => groups.flatMap(group => group.sections), [groups])

  const [actionsEl, setActionsEl] = useState(null)
  const [count, setCount] = useState(null)
  const hub = useMemo(() => ({ actionsEl, setCount }), [actionsEl])

  if (allowed.length === 0) return <Navigate to="/dashboard" replace />

  const requested = sectionId ? findSettingsSection(sectionId) : null

  // No section, an unknown one or one this user may not open: the first one they may.
  if (!requested || !allowed.some(section => section.id === requested.id)) {
    return <Navigate to={settingsPath(allowed[0].id)} replace />
  }

  // An alias (e.g. the old /settings/notifications): show the section under its own name.
  if (requested.id !== sectionId) return <Navigate to={settingsPath(requested.id)} replace />

  const SectionPage = SECTION_PAGES[requested.id]

  return (
    <div className="page settings-hub">
      <div className="page-header settings-hub-header">
        <div className="page-title">
          <Icon name="settings" size={24} />
          <h1>{t('hub.title')}</h1>
        </div>
      </div>

      <div className="settings-hub-layout">
        <nav className="settings-hub-nav" aria-label={t('hub.sectionsNav')}>
          {groups.map(group => (
            <div key={group.id} className="settings-hub-group">
              <div className="settings-hub-group-label">{group.label}</div>
              <ul>
                {group.sections.map(section => (
                  <li key={section.id}>
                    <NavLink to={settingsPath(section.id)} className={({ isActive }) => 'settings-hub-link' + (isActive ? ' is-active' : '')} data-tour={section.tour}>
                      <Icon name={section.icon} size={20} />
                      <span>{section.label}</span>
                    </NavLink>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </nav>

        <div className="settings-hub-picker">
          <Select className="form-input" value={requested.id} onChange={(e) => navigate(settingsPath(e.target.value))} aria-label={t('hub.sectionPicker')}>
            {allowed.map(section => <option key={section.id} value={section.id}>{section.label}</option>)}
          </Select>
        </div>

        <section className="settings-hub-panel" aria-labelledby="settings-hub-section-title">
          <header className="settings-hub-panel-head">
            <div className="settings-hub-panel-title">
              <h2 id="settings-hub-section-title">
                {requested.label}
                {count != null && <span className="settings-hub-count">{count}</span>}
              </h2>
              <p>{requested.description}</p>
            </div>
            <div className="settings-hub-actions" ref={setActionsEl} />
          </header>

          <SettingsHubContext.Provider value={hub}>
            <Suspense fallback={<SkeletonCard lines={6} />}>
              {/* Keyed so a section's state never carries over to the next one. */}
              <SectionPage key={requested.id} />
            </Suspense>
          </SettingsHubContext.Provider>
        </section>
      </div>
    </div>
  )
}

export default SettingsHub

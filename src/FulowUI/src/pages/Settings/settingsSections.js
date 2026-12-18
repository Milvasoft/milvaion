import { t } from '../../i18n'

/**
 * The sections of the settings hub, in the order of its left navigation.
 *
 * Each section names the permission the API asks for to list what the section shows (or a list,
 * any of which opens it), so the
 * hub offers only the sections the signed-in user can open. The API still checks every
 * request; this only keeps sections out of sight that would answer with "forbidden".
 *
 * Kept free of components so the routing and visibility rules can be tested without React.
 *
 * `label` and `description` are getters that translate when they are read, so they follow the
 * chosen language; `labelKey` and `descriptionKey` name the texts in the settings namespace.
 */
const KEY_OF = {
  'notification-channels': 'notificationChannels',
  'alert-rules': 'alertRules',
  'ai-connections': 'aiConnections',
  'ai-budgets': 'aiBudgets',
  'ai-memory': 'aiMemory',
  'ai-agent': 'aiAgent',
  'knowledge-bases': 'knowledgeBases',
  'single-sign-on': 'singleSignOn',
  'api-keys': 'apiKeys',
  'activity-logs': 'activityLogs',
  'audit-forwarding': 'auditForwarding',
  'kv-store': 'kvStore',
  'git-sync': 'gitSync',
}

function group(definition) {
  const labelKey = `settings:groups.${definition.id}`

  return {
    ...definition,
    labelKey,
    get label() { return t(labelKey) },
    sections: definition.sections.map(section),
  }
}

function section(definition) {
  const key = KEY_OF[definition.id] ?? definition.id
  const labelKey = `settings:sections.${key}.label`
  const descriptionKey = `settings:sections.${key}.description`

  return {
    ...definition,
    labelKey,
    descriptionKey,
    get label() { return t(labelKey) },
    get description() { return t(descriptionKey) },
  }
}

export const SETTINGS_GROUPS = [
  group({
    id: 'general',
    sections: [
      {
        id: 'branding',
        tour: 'settings.branding',
        icon: 'badge',
        permission: 'SystemAdministration.Detail',
      },
      {
        id: 'configuration',
        tour: 'settings.configuration',
        icon: 'tune',
        permission: 'SystemAdministration.List',
      },
      {
        id: 'limits',
        tour: 'settings.limits',
        icon: 'speed',
        permission: 'ExecutionLimitManagement.List',
      },
    ],
  }),
  group({
    id: 'notifications',
    sections: [
      {
        id: 'notification-channels',
        tour: 'settings.notification-channels',
        icon: 'campaign',
        permission: 'NotificationChannelManagement.List',
      },
      {
        id: 'alert-rules',
        tour: 'settings.alert-rules',
        icon: 'notifications_active',
        permission: 'SystemAdministration.Detail',
      },
    ],
  }),
  group({
    id: 'ai',
    sections: [
      {
        id: 'ai-connections',
        tour: 'settings.ai-connections',
        icon: 'smart_toy',
        permission: 'AiConnectionManagement.List',
      },
      {
        id: 'knowledge-bases',
        tour: 'settings.knowledge-bases',
        icon: 'menu_book',
        permission: 'KnowledgeBaseManagement.List',
      },
      {
        id: 'ai-budgets',
        tour: 'settings.ai-budgets',
        icon: 'savings',
        permission: 'AiBudgetManagement.List',
      },
      {
        id: 'ai-memory',
        tour: 'settings.ai-memory',
        icon: 'psychology',
        permission: 'AiAssistantManagement.Use',
      },
      {
        id: 'ai-agent',
        tour: 'settings.ai-agent',
        icon: 'robot_2',
        permission: 'AiAssistantManagement.Use',
      },
    ],
  }),
  group({
    id: 'integrations',
    sections: [
      {
        id: 'connectors',
        tour: 'settings.connectors',
        icon: 'extension',
        permission: 'ConnectorManagement.List',
      },
      {
        id: 'jira',
        tour: 'settings.jira',
        icon: 'bug_report',
        permission: 'FailedOccurrenceManagement.List',
      },
      {
        id: 'secrets',
        tour: 'settings.secrets',
        icon: 'key',
        permission: 'SecretManagement.List',
      },
      {
        id: 'kv-store',
        tour: 'settings.kv-store',
        icon: 'database',
        permission: 'KvStoreManagement.List',
      },
    ],
  }),
  group({
    id: 'tools',
    sections: [
      {
        id: 'import',
        tour: 'settings.import',
        icon: 'upload_file',
        permission: ['ImportManagement.Plan', 'ImportManagement.List'],
      },
      {
        id: 'git-sync',
        tour: 'settings.git-sync',
        icon: 'account_tree',
        permission: 'GitSyncManagement.List',
      },
    ],
  }),
  group({
    id: 'access',
    sections: [
      {
        id: 'projects',
        tour: 'settings.projects',
        icon: 'folder_shared',
        permission: ['ProjectManagement.List', 'ProjectMemberManagement.List'],
      },
      {
        id: 'single-sign-on',
        tour: 'settings.single-sign-on',
        icon: 'passkey',
        permission: 'IdentityProviderManagement.List',
      },
      {
        id: 'users',
        tour: 'settings.users',
        icon: 'group',
        permission: 'UserManagement.List',
      },
      {
        id: 'roles',
        tour: 'settings.roles',
        icon: 'shield',
        permission: 'RoleManagement.List',
      },
      {
        id: 'api-keys',
        tour: 'settings.api-keys',
        icon: 'vpn_key',
        permission: 'ApiKeyManagement.List',
      },
      {
        id: 'activity-logs',
        tour: 'settings.activity-logs',
        icon: 'history',
        permission: 'ActivityLogManagement.List',
      },
      {
        id: 'audit-forwarding',
        tour: 'settings.audit-forwarding',
        icon: 'shield_lock',
        permission: 'AuditForwarderManagement.List',
      },
    ],
  }),
]

export const SETTINGS_SECTIONS = SETTINGS_GROUPS.flatMap(group => group.sections)

/** A copy of a group with other sections; the label getter is kept (a spread would freeze it). */
function withSections(g, sections) {
  return Object.defineProperties({}, { ...Object.getOwnPropertyDescriptors(g), sections: { value: sections, enumerable: true } })
}

/**
 * The groups with only the sections `can(permission)` allows; groups left empty are dropped.
 * @param {(permission: string) => boolean} can
 */
export function visibleSettingsGroups(can) {
  return SETTINGS_GROUPS
    .map(g => withSections(g, g.sections.filter(s => [].concat(s.permission).some(can))))
    .filter(g => g.sections.length > 0)
}

/** Other names a section answers to under /settings, e.g. the old "Settings > Notifications". */
export const SETTINGS_SECTION_ALIASES = {
  notifications: 'alert-rules',
  'identity-providers': 'single-sign-on',
  sso: 'single-sign-on',
  siem: 'audit-forwarding',
}

export function findSettingsSection(id) {
  const resolved = SETTINGS_SECTION_ALIASES[id] ?? id

  return SETTINGS_SECTIONS.find(section => section.id === resolved) ?? null
}

/** The hub's own address of a section. */
export function settingsPath(id) {
  return `/settings/${id}`
}

/**
 * Addresses these pages had before the hub, and the section each one is now. Bookmarks,
 * links in older alerts and the documentation still point at them.
 */
export const LEGACY_SETTINGS_ROUTES = {
  '/configuration': 'configuration',
  '/notification-channels': 'notification-channels',
  '/admin/notification-channels': 'notification-channels',
  '/ai-connections': 'ai-connections',
  '/connectors': 'connectors',
  '/secrets': 'secrets',
  '/identity-providers': 'single-sign-on',
  '/users': 'users',
  '/roles': 'roles',
  '/api-keys': 'api-keys',
  '/activity-logs': 'activity-logs',
  '/projects': 'projects',
}

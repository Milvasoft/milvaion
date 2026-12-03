/**
 * The sections of the settings hub, in the order of its left navigation.
 *
 * Each section names the permission the API asks for to list what the section shows (or a list,
 * any of which opens it), so the
 * hub offers only the sections the signed-in user can open. The API still checks every
 * request; this only keeps sections out of sight that would answer with "forbidden".
 *
 * Kept free of components so the routing and visibility rules can be tested without React.
 */
export const SETTINGS_GROUPS = [
  {
    id: 'general',
    label: 'General',
    sections: [
      {
        id: 'branding',
        label: 'Branding',
        icon: 'badge',
        description: 'The name shown in the browser tab, the sidebar and the login page.',
        permission: 'SystemAdministration.Detail',
      },
      {
        id: 'configuration',
        label: 'Configuration',
        icon: 'tune',
        description: 'What this server runs with, read from its configuration files. Read only.',
        permission: 'SystemAdministration.List',
      },
    ],
  },
  {
    id: 'notifications',
    label: 'Notifications',
    sections: [
      {
        id: 'notification-channels',
        label: 'Notification channels',
        icon: 'campaign',
        description: 'Where alerts can go: e-mail, Slack, Teams, webhooks and others. Alert rules choose among them.',
        permission: 'NotificationChannelManagement.List',
      },
      {
        id: 'alert-rules',
        label: 'Alert rules',
        icon: 'notifications_active',
        description: 'Which alerts are on, and which channels each one is sent to.',
        permission: 'SystemAdministration.Detail',
      },
    ],
  },
  {
    id: 'ai',
    label: 'AI',
    sections: [
      {
        id: 'ai-connections',
        label: 'AI connections',
        icon: 'smart_toy',
        description: 'The AI providers that AI jobs and the assistant call, each with its key in a secret.',
        permission: 'AiConnectionManagement.List',
      },
      {
        id: 'ai-budgets',
        label: 'AI budgets',
        icon: 'savings',
        description: 'Spending limits for AI calls, for the whole project or one workflow.',
        permission: 'AiBudgetManagement.List',
      },
    ],
  },
  {
    id: 'integrations',
    label: 'Integrations',
    sections: [
      {
        id: 'connectors',
        label: 'Connectors',
        icon: 'extension',
        description: 'Ready-made HTTP actions of other services, and the connections jobs use to call them.',
        permission: 'ConnectorManagement.List',
      },
      {
        id: 'secrets',
        label: 'Secrets',
        icon: 'key',
        description: 'Encrypted values that jobs, connections and channels refer to by name.',
        permission: 'SecretManagement.List',
      },
    ],
  },
  {
    id: 'tools',
    label: 'Tools',
    sections: [
      {
        id: 'import',
        label: 'Import',
        icon: 'upload_file',
        description: 'Bring jobs and workflows over from n8n, Kestra, crontab, Kubernetes CronJobs, Hangfire, Quartz.NET and Temporal schedules.',
        permission: ['ImportManagement.Plan', 'ImportManagement.List'],
      },
    ],
  },
  {
    id: 'access',
    label: 'Access',
    sections: [
      {
        id: 'projects',
        label: 'Projects',
        icon: 'folder_shared',
        description: 'Teams that share this installation, each with its own jobs, workflows and keys. Members, archiving and moving work between them.',
        permission: ['ProjectManagement.List', 'ProjectMemberManagement.List'],
      },
      {
        id: 'single-sign-on',
        label: 'Single sign-on',
        icon: 'passkey',
        description: 'OIDC and LDAP providers people can sign in with, and the roles they bring.',
        permission: 'IdentityProviderManagement.List',
      },
      {
        id: 'users',
        label: 'Users',
        icon: 'group',
        description: 'The people who can sign in, and their roles.',
        permission: 'UserManagement.List',
      },
      {
        id: 'roles',
        label: 'Roles',
        icon: 'shield',
        description: 'Sets of permissions given to users.',
        permission: 'RoleManagement.List',
      },
      {
        id: 'api-keys',
        label: 'API keys',
        icon: 'vpn_key',
        description: 'Keys for CI pipelines, scripts and MCP clients that call Milvaion without signing in.',
        permission: 'ApiKeyManagement.List',
      },
      {
        id: 'activity-logs',
        label: 'Activity log',
        icon: 'history',
        description: 'Who changed what, and when.',
        permission: 'ActivityLogManagement.List',
      },
    ],
  },
]

export const SETTINGS_SECTIONS = SETTINGS_GROUPS.flatMap(group => group.sections)

/**
 * The groups with only the sections `can(permission)` allows; groups left empty are dropped.
 * @param {(permission: string) => boolean} can
 */
export function visibleSettingsGroups(can) {
  return SETTINGS_GROUPS
    .map(group => ({ ...group, sections: group.sections.filter(section => [].concat(section.permission).some(can)) }))
    .filter(group => group.sections.length > 0)
}

/** Other names a section answers to under /settings, e.g. the old "Settings > Notifications". */
export const SETTINGS_SECTION_ALIASES = {
  notifications: 'alert-rules',
  'identity-providers': 'single-sign-on',
  sso: 'single-sign-on',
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

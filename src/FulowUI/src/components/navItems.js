/*
 * The operational pages of the sidebar. Everything that configures Fulow - branding, notifications, AI,
 * integrations and access - is in the settings hub behind the Settings entry below them.
 * The command palette lists the same pages; labels are keys in the layout namespace. `tour` is the entry's
 * name for guided tours (data-tour; see klavoz.map.json).
 */
export const NAV_ITEMS = [
  { to: '/dashboard', tour: 'nav.dashboard', icon: 'dashboard', labelKey: 'nav.dashboard' },
  { to: '/jobs', tour: 'nav.jobs', icon: 'work', labelKey: 'nav.jobs' },
  { to: '/workflows', tour: 'nav.workflows', icon: 'account_tree', labelKey: 'nav.workflows' },
  { to: '/apps', tour: 'nav.apps', icon: 'dashboard_customize', labelKey: 'nav.apps' },
  { to: '/approvals', tour: 'nav.approvals', icon: 'how_to_reg', labelKey: 'nav.approvals' },
  { to: '/executions', tour: 'nav.executions', icon: 'assignment', labelKey: 'nav.executions' },
  { to: '/upcoming', tour: 'nav.upcoming', icon: 'schedule_send', labelKey: 'nav.upcoming' },
  { to: '/failed-executions', tour: 'nav.failed-executions', icon: 'error', labelKey: 'nav.failed' },
  { to: '/logs', tour: 'nav.logs', icon: 'terminal', labelKey: 'nav.logs' },
  { to: '/tags', tour: 'nav.tags', icon: 'label', labelKey: 'nav.tags' },
  { to: '/calendars', tour: 'nav.calendars', icon: 'event_busy', labelKey: 'nav.calendars', titleKey: 'nav.calendarsTitle' },
  { to: '/workers', tour: 'nav.workers', icon: 'engineering', labelKey: 'nav.workers' },
  { to: '/admin', tour: 'nav.admin', icon: 'monitor_heart', labelKey: 'nav.monitoring', exact: true },
  { to: '/reports', tour: 'nav.reports', icon: 'analytics', labelKey: 'nav.reports' },
  {
    key: 'ai',
    tour: 'nav.ai',
    icon: 'smart_toy',
    labelKey: 'nav.ai',
    children: [
      { to: '/ai-usage', tour: 'nav.ai-usage', icon: 'monitoring', labelKey: 'nav.aiUsage' },
      { to: '/ai-evals', tour: 'nav.ai-evals', icon: 'fact_check', labelKey: 'nav.aiEvals' },
    ],
  },
]

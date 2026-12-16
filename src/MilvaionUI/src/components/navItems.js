/*
 * The operational pages of the sidebar. Everything that configures Milvaion - branding, notifications, AI,
 * integrations and access - is in the settings hub behind the Settings entry below them.
 * The command palette lists the same pages; labels are keys in the layout namespace.
 */
export const NAV_ITEMS = [
  { to: '/dashboard', icon: 'dashboard', labelKey: 'nav.dashboard' },
  { to: '/jobs', icon: 'work', labelKey: 'nav.jobs' },
  { to: '/workflows', icon: 'account_tree', labelKey: 'nav.workflows' },
  { to: '/apps', icon: 'dashboard_customize', labelKey: 'nav.apps' },
  { to: '/approvals', icon: 'how_to_reg', labelKey: 'nav.approvals' },
  { to: '/executions', icon: 'assignment', labelKey: 'nav.executions' },
  { to: '/upcoming', icon: 'schedule_send', labelKey: 'nav.upcoming' },
  { to: '/failed-executions', icon: 'error', labelKey: 'nav.failed' },
  { to: '/logs', icon: 'terminal', labelKey: 'nav.logs' },
  { to: '/tags', icon: 'label', labelKey: 'nav.tags' },
  { to: '/calendars', icon: 'event_busy', labelKey: 'nav.calendars', titleKey: 'nav.calendarsTitle' },
  { to: '/workers', icon: 'engineering', labelKey: 'nav.workers' },
  { to: '/admin', icon: 'monitor_heart', labelKey: 'nav.monitoring', exact: true },
  { to: '/reports', icon: 'analytics', labelKey: 'nav.reports' },
  {
    key: 'ai',
    icon: 'smart_toy',
    labelKey: 'nav.ai',
    children: [
      { to: '/ai-usage', icon: 'monitoring', labelKey: 'nav.aiUsage' },
      { to: '/ai-evals', icon: 'fact_check', labelKey: 'nav.aiEvals' },
    ],
  },
]

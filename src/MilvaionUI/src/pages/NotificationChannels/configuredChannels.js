// The channels of the configuration file (MilvaionConfig:Alerting:Channels), shown read-only next to the panel ones.
// The API sends names only; webhook addresses and passwords never reach the panel.

// Product names stay as they are; the others are translated where they are shown.
const LABELS = {
  Email: { labelKey: 'configured.types.email' },
  Slack: { label: 'Slack' },
  Teams: { label: 'Microsoft Teams' },
  GoogleChat: { label: 'Google Chat' },
  Crewhall: { label: 'Crewhall' },
  InternalNotification: { labelKey: 'configured.types.dashboard' },
}

/** How many alert names a row lists before it shows a count instead. */
export const VISIBLE_ALERTS = 3

/**
 * The rows of the configuration table, with what each row should warn about.
 * - unused: enabled, but no enabled alert routes to it, so it never sends.
 * - idleHere: enabled, but limited to production and this is not production.
 */
export function configuredChannelRows(list) {
  const isProduction = list?.isProduction === true

  return (list?.configuredChannels ?? []).map(channel => {
    const usedBy = channel.usedByAlerts ?? []

    return {
      ...channel,
      usedBy,
      unused: channel.enabled && !channel.alwaysOn && usedBy.length === 0,
      idleHere: channel.enabled && channel.sendOnlyInProduction && !isProduction,
    }
  })
}

/** The type label of a configuration channel: a product name, or a key to translate. */
export function configuredTypeLabel(name, t) {
  const entry = LABELS[name]

  if (!entry) return name

  return entry.labelKey ? t(entry.labelKey) : entry.label
}

/** The alert names a row lists in full; a longer list shows as a count, with the names in its tooltip. */
export function visibleAlerts(usedBy, max = VISIBLE_ALERTS) {
  return usedBy.length <= max ? { names: usedBy, count: null } : { names: [], count: usedBy.length }
}

/**
 * The empty-table text of the panel channels. Alerts still go out through the configuration channels, so with
 * any of them enabled the page says so instead of reading as if nothing is set up.
 */
export function emptyMessage(rows) {
  const enabled = rows.filter(r => r.enabled).length

  return enabled > 0 ? { key: 'emptyWithConfigured', count: enabled } : { key: 'empty' }
}

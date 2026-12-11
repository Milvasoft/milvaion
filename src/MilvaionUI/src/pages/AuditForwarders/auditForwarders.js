// Enum values of the audit forwarders, as the API numbers them. The API may answer with the
// number or the name, so every lookup accepts both.

export const FORWARDER_TYPES = [
  { value: 0, key: 'Syslog', label: 'Syslog' },
  { value: 1, key: 'Http', label: 'HTTP' },
  { value: 2, key: 'Otlp', label: 'OpenTelemetry (OTLP)' },
]

export const SYSLOG_PROTOCOLS = [
  { value: 2, key: 'Tls', label: 'TLS', port: 6514 },
  { value: 1, key: 'Tcp', label: 'TCP', port: 514 },
  { value: 0, key: 'Udp', label: 'UDP', port: 514 },
]

export const SYSLOG_FORMATS = [
  { value: 0, key: 'Cef', label: 'CEF (ArcSight, Sentinel)' },
  { value: 1, key: 'Leef', label: 'LEEF 2.0 (QRadar)' },
  { value: 2, key: 'Json', label: 'JSON' },
]

export const HTTP_FORMATS = [
  { value: 0, key: 'JsonArray', labelKey: 'httpFormats.jsonArray' },
  { value: 1, key: 'JsonLines', labelKey: 'httpFormats.jsonLines' },
  { value: 2, key: 'SplunkHec', label: 'Splunk HEC' },
]

export const OUTCOMES = [
  { value: 0, key: 'Success' },
  { value: 1, key: 'Denied' },
  { value: 2, key: 'Failed' },
]

export const ACTOR_TYPES = ['User', 'ApiKey', 'Mcp', 'Assistant', 'System', 'Anonymous']

/** The entry of `list` for an API value (number or name), or the first entry. */
export function pick(list, value) {
  return list.find(item => item.value === value || item.key === value) ?? list[0]
}

/** The enum name of an API value (number or name) in `list`, or null. */
export function keyOf(list, value) {
  if (value == null) return null
  return (list.find(item => item.value === value || item.key === value) ?? null)?.key ?? null
}

/** The name of an actor type (number or name), or null. */
export function actorKey(value) {
  if (value == null) return null
  return typeof value === 'number' ? ACTOR_TYPES[value] ?? null : value
}

/** Where the events go, for the list. */
export function destinationOf(forwarder) {
  const settings = forwarder.settings
  if (!settings) return ''
  if (pick(FORWARDER_TYPES, forwarder.type).key === 'Syslog') {
    const protocol = pick(SYSLOG_PROTOCOLS, settings.protocol)
    return `${protocol.label.toLowerCase()}://${settings.host}:${settings.port || protocol.port}`
  }
  return settings.url || ''
}

/** Empty form settings. */
export const emptySettings = () => ({
  host: '', port: '', protocol: 2, format: 0, facility: 13, appName: 'milvaion',
  url: '', httpFormat: 0, authHeaderName: '', authHeaderValue: '', splunkIndex: '', splunkSourceType: '',
  outcomes: [],
})

/** Form settings from a saved forwarder. */
export function formSettings(forwarder) {
  const settings = emptySettings()
  const stored = forwarder?.settings
  if (!stored) return settings

  return {
    ...settings,
    host: stored.host ?? '',
    port: stored.port ?? '',
    protocol: pick(SYSLOG_PROTOCOLS, stored.protocol).value,
    format: pick(SYSLOG_FORMATS, stored.format).value,
    facility: stored.facility ?? 13,
    appName: stored.appName ?? 'milvaion',
    url: stored.url ?? '',
    httpFormat: pick(HTTP_FORMATS, stored.httpFormat).value,
    authHeaderName: stored.authHeaderName ?? '',
    splunkIndex: stored.splunkIndex ?? '',
    splunkSourceType: stored.splunkSourceType ?? '',
    outcomes: (stored.outcomes ?? []).map(o => pick(OUTCOMES, o).value),
    excludedActivities: stored.excludedActivities ?? [],
  }
}

/** The settings the API takes. */
export function payloadSettings(settings) {
  return {
    ...settings,
    port: settings.port === '' || settings.port == null ? null : Number(settings.port),
    facility: Number(settings.facility),
    authHeaderValue: settings.authHeaderValue || null,
  }
}

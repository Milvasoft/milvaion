import { parseApiInstant } from '../../utils/dateUtils'
import { formatPercent } from '../../i18n/format'

/**
 * How healthy a worker and its instances are, worked out from the list response alone.
 *
 * The API drops an instance that has sent no heartbeat for three heartbeat intervals (60 seconds when the
 * worker reports no interval), see WorkerAutoDiscoveryService. An instance counts as silent here from two
 * missed intervals on, so it shows up before it disappears.
 *
 * Heartbeat ages are judged at the moment the list was fetched (asOf), not against the ticking clock of the
 * page: between two refreshes the data does not change, so measuring it against "now" would turn every
 * instance silent a few seconds after each fetch. When the data itself grows old (the page could not refresh),
 * the page says so instead of flagging the workers, see isDataStale.
 */

const DEFAULT_TIMEOUT_SECONDS = 60

/** How often the worker pages refresh while visible. */
export const REFRESH_SECONDS = 10

/** Missed refreshes after which the page calls its data stale. */
export const STALE_AFTER_REFRESHES = 3

/** Reads a metadata field that may arrive camelCase or PascalCase. */
export function metaField(metadata, camel) {
  if (!metadata || typeof metadata !== 'object') return undefined
  const pascal = camel.charAt(0).toUpperCase() + camel.slice(1)
  return metadata[camel] ?? metadata[pascal] ?? (camel === 'osVersion' ? metadata.OSVersion : undefined)
}

/** Metadata may come as an object or as a JSON string. */
export function parseMetadata(metadata) {
  if (metadata && typeof metadata === 'object') return metadata
  if (typeof metadata === 'string') {
    try {
      return JSON.parse(metadata)
    } catch {
      return null
    }
  }
  return null
}

/** 'active' | 'inactive' | 'zombie' | 'unknown' from a status sent as name or number. */
export function statusKey(status) {
  if (status === 'Active' || status === 0) return 'active'
  if (status === 'Inactive' || status === 1) return 'inactive'
  if (status === 'Zombie' || status === 2) return 'zombie'
  return 'unknown'
}

/** Heartbeat interval in seconds, or null when the worker does not report one. */
export function heartbeatIntervalSeconds(metadata) {
  const interval = Number(metaField(metadata, 'heartbeatInterval'))
  return interval > 0 ? interval : null
}

/** Seconds without a heartbeat after which the API removes an instance. */
export function heartbeatTimeoutSeconds(metadata) {
  const interval = heartbeatIntervalSeconds(metadata)
  return interval ? interval * 3 : DEFAULT_TIMEOUT_SECONDS
}

/** Seconds without a heartbeat from which an instance counts as silent. */
export function silentAfterSeconds(metadata) {
  return Math.round(heartbeatTimeoutSeconds(metadata) * 2 / 3)
}

/** Seconds since the given instant, or null when there is none. */
export function secondsSince(value, now = new Date()) {
  const date = parseApiInstant(value)
  if (!date || date.getFullYear() < 2000) return null
  return Math.max(0, Math.round((now.getTime() - date.getTime()) / 1000))
}

/**
 * The time the server answered, from the response's Date header, so heartbeat ages do not depend on the
 * browser's clock. Falls back to the browser's clock when the header is missing or unreadable.
 */
export function responseTime(response, fallback = new Date()) {
  const header = response?.headers?.date ?? response?.headers?.Date
  const date = header ? new Date(header) : null
  return date && !Number.isNaN(date.getTime()) ? date : fallback
}

/** True when the data on the page is older than STALE_AFTER_REFRESHES refresh periods. */
export function isDataStale(fetchedAt, now = new Date(), refreshSeconds = REFRESH_SECONDS) {
  if (!fetchedAt) return false
  return now.getTime() - new Date(fetchedAt).getTime() > refreshSeconds * STALE_AFTER_REFRESHES * 1000
}

/**
 * State of one instance as of the moment the data was fetched:
 * 'busy' (online and running jobs), 'ok' (online, idle), 'silent' (no recent heartbeat), 'off' (inactive or zombie).
 */
export function instanceState(instance, metadata, asOf = new Date()) {
  const status = statusKey(instance?.status)
  if (status === 'inactive' || status === 'zombie') return 'off'

  const age = secondsSince(instance?.lastHeartbeat, asOf)
  if (age !== null && age > silentAfterSeconds(metadata)) return 'silent'

  return (instance?.currentJobs ?? 0) > 0 ? 'busy' : 'ok'
}

/** The worker's slot limit, or null when the response does not carry it. */
export function maxParallelJobs(worker) {
  const max = Number(worker?.maxParallelJobs)
  return Number.isFinite(max) && max > 0 ? max : null
}

/**
 * Everything the list and the detail page show about a worker's health.
 * tone: 'healthy' | 'problem' | 'offline'.
 *
 * asOf: when the data was fetched (server time when known); states are judged then.
 * elapsedSeconds: time since that fetch, only added to heartbeatAge for display.
 */
export function workerHealth(worker, asOf = new Date(), elapsedSeconds = 0) {
  const metadata = parseMetadata(worker?.metadata)
  const instances = (worker?.instances ?? []).map(instance => {
    const age = secondsSince(instance.lastHeartbeat, asOf)
    return {
      ...instance,
      state: instanceState(instance, metadata, asOf),
      heartbeatAge: age === null ? null : age + Math.max(0, Math.round(elapsedSeconds)),
    }
  })

  const online = instances.filter(i => i.state === 'ok' || i.state === 'busy').length
  const silent = instances.filter(i => i.state === 'silent')
  const offline = instances.filter(i => i.state === 'off')

  const max = maxParallelJobs(worker)
  const used = worker?.currentJobs ?? 0
  const saturated = max !== null && used >= max

  const workerDown = statusKey(worker?.status) !== 'active'
  let tone = 'healthy'
  if (workerDown || online === 0) tone = 'offline'
  else if (silent.length > 0 || offline.length > 0 || saturated) tone = 'problem'

  return {
    metadata,
    instances,
    total: instances.length,
    online,
    silent,
    offline,
    capacity: max !== null ? { used, max, ratio: Math.min(1, used / max) } : null,
    saturated,
    tone,
    timeoutSeconds: heartbeatTimeoutSeconds(metadata),
    intervalSeconds: heartbeatIntervalSeconds(metadata),
  }
}

/** Routing patterns as a flat list: the API sends { jobName: pattern }, old workers a plain array. */
export function routingPatternList(routingPatterns) {
  if (Array.isArray(routingPatterns)) return routingPatterns.filter(Boolean)
  if (routingPatterns && typeof routingPatterns === 'object') return [...new Set(Object.values(routingPatterns).filter(Boolean))]
  return []
}

/** Formats a byte count into a human-readable memory string (KB/MB/GB). */
export function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return '—'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let value = bytes
  let unitIndex = 0
  while (value >= 1024 && unitIndex < units.length - 1) {
    value /= 1024
    unitIndex++
  }
  return `${value.toFixed(value >= 100 || unitIndex === 0 ? 0 : 1)} ${units[unitIndex]}`
}

/** CPU usage as the API reports it (0-100). */
export function formatCpu(percent) {
  if (percent === null || percent === undefined) return '—'
  return formatPercent(Number(percent) / 100)
}

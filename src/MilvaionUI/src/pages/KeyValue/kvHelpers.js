/**
 * Pure helpers of the key/value store page, kept apart from React so they can be tested.
 * The name rules match the API's (KvRules).
 */

export const DEFAULT_NAMESPACE = 'default'

const KEY_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._:/@-]{0,199}$/
const NAMESPACE_PATTERN = /^[a-z0-9][a-z0-9._-]{0,99}$/

/** Value types as the API numbers them (KvValueType). */
export const VALUE_TYPES = ['null', 'string', 'number', 'boolean', 'object', 'array']

export const TTL_UNITS = { never: 0, minutes: 60, hours: 3600, days: 86400 }

export const isValidKey = (key) => KEY_PATTERN.test(String(key ?? '').trim())

export const isValidNamespace = (ns) => {
  const text = String(ns ?? '').trim().toLowerCase()

  return text === '' || NAMESPACE_PATTERN.test(text)
}

export const normalizeNamespace = (ns) => String(ns ?? '').trim().toLowerCase() || DEFAULT_NAMESPACE

/** The name of a value type, from its number or name. */
export function valueTypeName(type) {
  if (typeof type === 'number') return VALUE_TYPES[type] ?? 'null'

  return String(type ?? 'null').toLowerCase()
}

/**
 * Reads the value typed in the editor. It must be JSON: 42, "text", true, {"a": 1}, [1, 2].
 * @returns {{ ok: true, value: any } | { ok: false, error: string }}
 */
export function parseValueText(text) {
  const trimmed = String(text ?? '').trim()

  if (trimmed === '') return { ok: false, error: 'empty' }

  try {
    return { ok: true, value: JSON.parse(trimmed) }
  } catch {
    return { ok: false, error: 'invalidJson' }
  }
}

/** The value as the editor shows it: pretty JSON. */
export function valueText(value) {
  if (value === undefined) return ''

  return JSON.stringify(value, null, 2)
}

/** Seconds of a time to live given as an amount and a unit; null for none. */
export function ttlSeconds(amount, unit) {
  const factor = TTL_UNITS[unit] ?? 0
  const number = Number(amount)

  if (!factor || !Number.isFinite(number) || number <= 0) return null

  return Math.round(number * factor)
}

/**
 * Where an entry stands against its expiry.
 * @returns {'never' | 'expired' | 'soon' | 'later'}
 */
export function expiryState(expiresAt, now = Date.now()) {
  if (!expiresAt) return 'never'

  const at = new Date(expiresAt).getTime()

  if (Number.isNaN(at)) return 'never'
  if (at <= now) return 'expired'

  return at - now <= 3600 * 1000 ? 'soon' : 'later'
}

/** The request body of a save. Editing an entry sends its version, so a write made meanwhile is not overwritten. */
export function buildSetPayload({ namespace, key, valueText: text, ttlAmount, ttlUnit, version }) {
  const parsed = parseValueText(text)

  if (!parsed.ok) return { error: parsed.error }
  if (!isValidKey(key)) return { error: 'key' }
  if (!isValidNamespace(namespace)) return { error: 'namespace' }

  return {
    payload: {
      namespace: normalizeNamespace(namespace),
      key: String(key).trim(),
      value: parsed.value,
      ttlSeconds: ttlSeconds(ttlAmount, ttlUnit),
      expectedVersion: version ?? 0,
    }
  }
}

/** Whether an API answer is the version conflict of a save. */
export const isVersionConflict = (response) => response?.isSuccess === false
  && (response.messages ?? []).some(m => String(m?.message ?? '').startsWith('VersionConflict:'))

/** The message of an answer without the machine-readable prefix. */
export const messageOf = (response) => String(response?.messages?.[0]?.message ?? '').replace(/^(VersionConflict|NotFound):\s*/, '')

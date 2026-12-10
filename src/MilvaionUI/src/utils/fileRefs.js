/**
 * Milvaion file refs and file hints in job data schemas.
 *
 * Files that jobs, workflow steps and users upload are referenced as `milvaion://<project>/<scope>/<id>/<name>`.
 * A worker marks a job data property that holds such a ref with `[FileInput(Accept = ".csv")]` and the SDK writes
 * `"x-milvaion-file": { "accept": ".csv", "maxSizeMb": 50 }` into the property's JSON schema; the job form then shows a
 * file picker for that field.
 */

export const FILE_REF_PREFIX = 'milvaion://'
export const FILE_HINT_KEYWORD = 'x-milvaion-file'

const SEGMENT = /^[a-z0-9][a-z0-9-]*$/
const GUID = /^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i
const REF_IN_TEXT = /milvaion:\/\/[A-Za-z0-9][A-Za-z0-9-]*\/[A-Za-z0-9-]+\/[0-9A-Fa-f-]{36}\/[^\s"'<>\\,;)\]}]+/gi

/** Whether a value looks like a file ref. */
export const isFileRef = (value) => typeof value === 'string' && value.toLowerCase().startsWith(FILE_REF_PREFIX)

/**
 * Parses a ref into `{ project, scope, id, name }`, or null when it is not a complete, valid ref.
 */
export function parseFileRef(value) {
  if (!isFileRef(value) || value.length > 1024) return null

  const parts = value.slice(FILE_REF_PREFIX.length).split('/')

  if (parts.length !== 4) return null

  const [project, scope, id, encodedName] = parts

  if (!SEGMENT.test(project.toLowerCase()) || !SEGMENT.test(scope.toLowerCase()) || !GUID.test(id) || !encodedName) return null

  let name

  try {
    name = decodeURIComponent(encodedName)
  } catch {
    return null
  }

  if (!name.trim()) return null

  return { project: project.toLowerCase(), scope: scope.toLowerCase(), id: id.toLowerCase(), name }
}

/** Every distinct valid ref in a text, in order. */
export function findFileRefs(text) {
  if (typeof text !== 'string' || !text.toLowerCase().includes(FILE_REF_PREFIX)) return []

  const seen = new Set()
  const refs = []

  for (const match of text.matchAll(REF_IN_TEXT)) {
    const parsed = parseFileRef(match[0])

    if (parsed && !seen.has(parsed.id)) {
      seen.add(parsed.id)
      refs.push({ ref: match[0], ...parsed })
    }
  }

  return refs
}

/**
 * Normalises a file hint to `{ accept, maxSizeMb }`. Accepts the object form and `true`. Returns null without a hint.
 */
export function normalizeFileHint(hint) {
  if (hint === undefined || hint === null || hint === false) return null

  const raw = hint === true ? {} : hint

  if (typeof raw !== 'object' || Array.isArray(raw)) return null

  const maxSizeMb = Number(raw.maxSizeMb)

  return {
    accept: typeof raw.accept === 'string' ? raw.accept.trim() : '',
    maxSizeMb: Number.isFinite(maxSizeMb) && maxSizeMb > 0 ? maxSizeMb : 0,
  }
}

/**
 * Whether a file matches an `accept` list (".csv,text/csv,image/*"). An empty list accepts anything.
 */
export function acceptsFile(accept, file) {
  const rules = String(accept ?? '').split(',').map(r => r.trim().toLowerCase()).filter(Boolean)

  if (rules.length === 0) return true

  const name = String(file?.name ?? '').toLowerCase()
  const type = String(file?.type ?? '').toLowerCase()

  return rules.some(rule => {
    if (rule.startsWith('.')) return name.endsWith(rule)
    if (rule.endsWith('/*')) return type.startsWith(rule.slice(0, -1))
    return type === rule
  })
}

/** Size in bytes as a short text: 0 B, 812 B, 1.2 KB, 3.4 MB, 1.1 GB. */
export function formatBytes(bytes) {
  const value = Number(bytes)

  if (!Number.isFinite(value) || value < 0) return '—'
  if (value < 1024) return `${value} B`

  const units = ['KB', 'MB', 'GB', 'TB']
  let size = value / 1024
  let unit = 0

  while (size >= 1024 && unit < units.length - 1) {
    size /= 1024
    unit++
  }

  return `${size >= 100 ? Math.round(size) : size.toFixed(1)} ${units[unit]}`
}

/**
 * Turns a URL the API returned into one the browser can open. Storage URLs are absolute; the API's own signed URLs are
 * relative to its address (`api/v1/files/blob?token=...`) and go under the API base the panel talks to.
 */
export function resolveFileUrl(url, apiBaseUrl) {
  if (!url) return ''
  if (/^https?:\/\//i.test(url)) return url

  const relative = url.replace(/^\/+/, '')
  const base = String(apiBaseUrl ?? '').replace(/\/+$/, '')

  // The API base already ends in /api/v1: drop that part of the relative URL.
  if (/\/api\/v\d+$/i.test(base) && /^api\/v\d+\//i.test(relative))
    return `${base}/${relative.replace(/^api\/v\d+\//i, '')}`

  return `${base}/${relative}`
}

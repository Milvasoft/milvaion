/**
 * Reading and writing job data for the visual job data forms.
 *
 * The job data JSON text stays the source of truth: a form reads the object out of it and writes a new text back. Keys keep
 * the casing the job data already uses (hand-written JSON may say "Url" where the schema says "url"), keys the form does
 * not know are kept, and a value cleared in the form is removed instead of being written as an empty string, so the JSON
 * only holds what the user actually set.
 */

export const FORM_HINT_KEYWORD = 'x-milvaion-form'

/** Parses a schema given as text or object. Returns null when it is not a JSON object. */
export function parseSchema(schema) {
  if (!schema) return null
  if (typeof schema === 'object') return schema

  try {
    const parsed = JSON.parse(schema)
    return parsed && typeof parsed === 'object' ? parsed : null
  } catch {
    return null
  }
}

/** Parses job data text into a plain object. Empty text is an empty object; anything that is not a JSON object is null. */
export function parseData(text) {
  if (text === undefined || text === null || String(text).trim() === '') return {}

  try {
    const parsed = JSON.parse(text)
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : null
  } catch {
    return null
  }
}

/** Job data as text, the way the rest of the form writes it. */
export const stringifyData = (data) => JSON.stringify(data ?? {}, null, 2)

const isPlainObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v)

/** The key an object uses for a name, matched without regard to case; the name itself when there is none. */
export function keyIn(obj, name) {
  if (!isPlainObject(obj)) return name
  if (Object.prototype.hasOwnProperty.call(obj, name)) return name

  const lower = String(name).toLowerCase()

  return Object.keys(obj).find(k => k.toLowerCase() === lower) ?? name
}

const toPath = (path) => (Array.isArray(path) ? path : String(path).split('.').filter(Boolean))

/** Reads a value by path ("authentication.type" or ["authentication", "type"]), ignoring key case. */
export function getAt(data, path) {
  let current = data

  for (const part of toPath(path)) {
    if (!isPlainObject(current)) return undefined
    current = current[keyIn(current, part)]
  }

  return current
}

/** A value the form treats as "not set": it is removed from the job data instead of being written. */
export const isEmptyValue = (v) =>
  v === undefined || v === null || v === '' ||
  (Array.isArray(v) && v.length === 0) ||
  (isPlainObject(v) && Object.keys(v).length === 0)

/**
 * Returns a copy of data with value written at path. An empty value removes the key, and an object left empty by that is
 * removed too, so turning a section off leaves no `{}` behind.
 */
export function setAt(data, path, value) {
  const parts = toPath(path)
  if (parts.length === 0) return isPlainObject(value) ? value : {}

  const write = (obj, index) => {
    const source = isPlainObject(obj) ? obj : {}
    const key = keyIn(source, parts[index])
    const next = { ...source }

    const child = index === parts.length - 1 ? value : write(source[key], index + 1)

    if (isEmptyValue(child)) delete next[key]
    else next[key] = child

    return next
  }

  return write(data, 0)
}

/** The schema of a property by path, following `properties`. */
export function schemaAt(schema, path) {
  let current = schema

  for (const part of toPath(path)) {
    const props = current?.properties
    if (!props) return undefined
    current = props[keyIn(props, part)]
  }

  return current
}

/** Required property names of an object schema: the `required` list plus properties flagged `required: true`. */
export function requiredOf(schema) {
  const list = Array.isArray(schema?.required) ? [...schema.required] : []

  for (const [name, prop] of Object.entries(schema?.properties ?? {}))
    if (prop?.required === true && !list.includes(name)) list.push(name)

  return list
}

/** Turns a property name into a label: "maxRetries" → "Max retries", "url" → "URL". */
export function labelOf(name) {
  const known = { url: 'URL', id: 'ID', json: 'JSON', sql: 'SQL', html: 'HTML', ssl: 'SSL', api: 'API', cc: 'CC', bcc: 'BCC' }
  const words = String(name).replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[_-]+/g, ' ').trim().split(/\s+/)

  return words.map((w, i) => {
    const k = known[w.toLowerCase()]
    if (k) return k
    return i === 0 ? w.charAt(0).toUpperCase() + w.slice(1) : w.toLowerCase()
  }).join(' ')
}

/** For values of any type: numbers, true/false, null and JSON stay typed, everything else is text. */
export function parseLoose(text) {
  const t = String(text).trim()
  if (t === '') return ''
  if (t === 'true') return true
  if (t === 'false') return false
  if (t === 'null') return null
  if (/^-?\d+(\.\d+)?$/.test(t) && String(Number(t)) === t) return Number(t)
  if ((t.startsWith('{') && t.endsWith('}')) || (t.startsWith('[') && t.endsWith(']'))) {
    try { return JSON.parse(t) } catch { /* text */ }
  }
  return text
}

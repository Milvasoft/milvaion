/**
 * Helpers for the public pages of a workflow: a form (/f/{token}) whose answers start a run, and a chat (/c/{token})
 * whose messages do. No sign-in: the token in the address is what opens the page.
 */

import { t } from '../../i18n'
import { orderedProperties } from '../../utils/schemaOrder'

/** Where the public page endpoints are, under the API's own address (ending in /api/v1). */
export function pagesEndpoint(apiBase, path = '') {
  return `${(apiBase ?? '').replace(/\/+$/, '')}/public/pages${path}`
}

/** Whether the page is shown inside another site's widget: no outer padding, no header. */
export const isEmbed = (search) => new URLSearchParams(search ?? '').get('embed') === '1'

const typeOf = (def) => (Array.isArray(def.type) ? def.type.find(x => x !== 'null') : def.type) ?? 'string'

/** The input of a browser field for a string format. */
const INPUT_TYPES = { email: 'email', uri: 'url', url: 'url', date: 'date', 'date-time': 'datetime-local', time: 'time' }

/** Longer texts than this get a text area. */
const LONG_TEXT = 200

/**
 * The fields of a form, from the input schema of the workflow: one per top-level property, in its order.
 * `control` is text, textarea, number, checkbox, select or json (an object or a list, typed as JSON).
 */
export function fieldsFromSchema(schema) {
  const properties = schema?.properties

  if (!properties || typeof properties !== 'object') return []

  const required = new Set(Array.isArray(schema.required) ? schema.required : [])

  return orderedProperties(schema)
    .filter(([, def]) => def && typeof def === 'object')
    .map(([name, def]) => {
      const type = typeOf(def)
      const options = Array.isArray(def.enum) && def.enum.length ? def.enum : null

      let control = 'text'

      if (options) control = 'select'
      else if (type === 'boolean') control = 'checkbox'
      else if (type === 'number' || type === 'integer') control = 'number'
      else if (type === 'object' || type === 'array') control = 'json'
      else if (def['x-multiline'] || def.format === 'textarea' || def.format === 'multiline' || (def.maxLength ?? 0) > LONG_TEXT) control = 'textarea'

      return {
        name,
        label: def.title || name,
        description: def.description || '',
        control,
        type,
        inputType: control === 'text' ? INPUT_TYPES[def.format] ?? 'text' : undefined,
        required: required.has(name),
        options,
        default: def.default,
        minimum: def.minimum,
        maximum: def.maximum,
        minLength: def.minLength,
        maxLength: def.maxLength,
        pattern: def.pattern,
        placeholder: Array.isArray(def.examples) && def.examples.length && typeof def.examples[0] !== 'object' ? String(def.examples[0]) : '',
      }
    })
}

/** The values of the fields as the form keeps them (texts, and booleans for check boxes), from their defaults. */
export function initialValues(fields) {
  const values = {}

  for (const field of fields) {
    const value = field.default

    if (field.control === 'checkbox') values[field.name] = value === true
    else if (field.control === 'file') values[field.name] = null
    else if (value === undefined || value === null) values[field.name] = ''
    else if (field.control === 'json') values[field.name] = JSON.stringify(value, null, 2)
    else if (field.control === 'select') values[field.name] = String(field.options.findIndex(o => o === value))
    else values[field.name] = String(value)
  }

  return values
}

const fail = (field, key, values) => ({ error: t(`publicPages:errors.${key}`, { field: field.label, ...values }), field: field.name })

function matches(pattern, text) {
  try {
    return new RegExp(pattern, 'u').test(text)
  } catch {
    // A pattern this browser cannot read is the server's to check.
    return true
  }
}

/**
 * The answers as the API takes them, or `{ error, field }` for the first field that is not right.
 * Empty optional fields are left out, so the workflow sees its own defaults.
 */
export function answersFromValues(fields, values, isVisible = () => true) {
  const answers = {}

  for (const field of fields) {
    const raw = values[field.name]

    // A field its condition hides is not sent, and not required.
    if (!isVisible(field)) continue

    if (field.control === 'file') {
      if (!raw?.ref) {
        if (field.required) return fail(field, 'required')
        continue
      }

      answers[field.name] = raw.ref
      continue
    }

    if (field.control === 'checkbox') {
      answers[field.name] = raw === true
      continue
    }

    const text = typeof raw === 'string' ? raw : raw === undefined || raw === null ? '' : String(raw)

    if (field.control === 'select') {
      const option = field.options[Number(text)]

      if (text === '' || option === undefined) {
        if (field.required) return fail(field, 'required')
        continue
      }

      answers[field.name] = option
      continue
    }

    if (!text.trim()) {
      if (field.required) return fail(field, 'required')
      continue
    }

    if (field.control === 'number') {
      const number = Number(text.trim())

      if (!Number.isFinite(number)) return fail(field, 'number')
      if (field.type === 'integer' && !Number.isInteger(number)) return fail(field, 'integer')
      if (typeof field.minimum === 'number' && number < field.minimum) return fail(field, 'minimum', { min: field.minimum })
      if (typeof field.maximum === 'number' && number > field.maximum) return fail(field, 'maximum', { max: field.maximum })

      answers[field.name] = number
      continue
    }

    if (field.control === 'json') {
      let value

      try {
        value = JSON.parse(text)
      } catch {
        return fail(field, 'json')
      }

      const isList = Array.isArray(value)

      if (field.type === 'array' ? !isList : !value || typeof value !== 'object' || isList) return fail(field, field.type === 'array' ? 'list' : 'object')

      answers[field.name] = value
      continue
    }

    let value = text

    // A local date and time from the browser's picker; the API reads ISO 8601.
    if (field.inputType === 'datetime-local') {
      const date = new Date(text)

      if (Number.isNaN(date.getTime())) return fail(field, 'date')

      value = date.toISOString()
    }

    if (typeof field.minLength === 'number' && value.length < field.minLength) return fail(field, 'minLength', { min: field.minLength })
    if (typeof field.maxLength === 'number' && value.length > field.maxLength) return fail(field, 'maxLength', { max: field.maxLength })
    if (field.pattern && !matches(field.pattern, value)) return fail(field, 'pattern')

    answers[field.name] = value
  }

  return { value: answers }
}

/** Where a chat keeps the visitor's conversation id, per page. */
export const chatStorageKey = (token) => `fulow.chat.${token}`

const SESSION_PATTERN = /^[A-Za-z0-9_-]{1,100}$/

function newSessionId() {
  if (typeof crypto !== 'undefined' && crypto.randomUUID) return crypto.randomUUID()

  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`
}

/**
 * The visitor's conversation id for a chat: kept in the browser, so an agent remembers the conversation across
 * reloads. Without storage (a private window that refuses it) the id lasts as long as the page.
 */
export function chatSession(token, storage, create = newSessionId) {
  const key = chatStorageKey(token)

  try {
    const stored = storage?.getItem(key)

    if (stored && SESSION_PATTERN.test(stored)) return stored
  } catch {
    // Storage refused: a new id below.
  }

  const id = create()

  try {
    storage?.setItem(key, id)
  } catch {
    // The id is used for this page only.
  }

  return id
}

/** The message of a failed call to a public page endpoint, for the visitor. */
export function pageErrorMessage(status, data) {
  if (status === 429) return t('publicPages:errors.tooMany')
  if (status === 404) return t('publicPages:errors.notFound')
  if (status === 403) return t('publicPages:errors.forbidden')
  if (status === 0) return t('publicPages:errors.network')

  return data?.error || t('publicPages:errors.failed')
}

/** Largest file a file field takes when it sets none, in MB, as the API has it. */
export const DEFAULT_MAX_FILE_MB = 10

/**
 * The fields of a form in its layout: `[{ title, description, sections: [{ title, description, columns, fields }] }]`,
 * each field with its `span`, `showWhen` and, for a file field, `control: 'file'`, `accept` and `maxSizeMb`. Fields
 * of the schema the layout does not place come after the placed ones in the last step; placed names the schema no
 * longer has are skipped. Without a layout: one step, one section, one field a row.
 */
export function arrangeFields(fields, layout) {
  const byName = new Map(fields.map(f => [f.name, f]))
  const placed = new Set()
  const steps = []

  for (const step of Array.isArray(layout?.steps) ? layout.steps : []) {
    const sections = []

    for (const section of Array.isArray(step?.sections) ? step.sections : []) {
      const columns = Math.min(Math.max(Number(section?.columns) || 1, 1), 4)
      const items = []

      for (const entry of Array.isArray(section?.fields) ? section.fields : []) {
        const field = byName.get(entry?.name)

        if (!field || placed.has(field.name)) continue

        placed.add(field.name)

        const file = entry.control === 'file'

        items.push({
          ...field,
          span: Math.min(Math.max(Number(entry.span) || 1, 1), columns),
          showWhen: entry.showWhen ?? null,
          ...(file ? { control: 'file', accept: entry.accept ?? '', maxSizeMb: entry.maxSizeMb ?? DEFAULT_MAX_FILE_MB } : {}),
        })
      }

      sections.push({ title: section?.title ?? '', description: section?.description ?? '', columns, fields: items })
    }

    steps.push({ title: step?.title ?? '', description: step?.description ?? '', sections })
  }

  const rest = fields.filter(f => !placed.has(f.name)).map(f => ({ ...f, span: 1, showWhen: null }))

  if (steps.length === 0) steps.push({ title: '', description: '', sections: [] })

  if (rest.length) steps[steps.length - 1].sections.push({ title: '', description: '', columns: 1, fields: rest })

  return steps
}

/** An answer as text, the way the API compares it with a condition's value. */
function conditionText(value) {
  if (value === undefined || value === null) return ''
  if (typeof value === 'string') return value

  return JSON.stringify(value)
}

/** The answer a field gives now, as the API would receive it (null when it would not be sent). */
export function currentAnswer(field, raw) {
  if (!field) return null
  if (field.control === 'checkbox') return raw === true
  if (field.control === 'file') return raw?.ref ?? null
  if (field.control === 'select') return raw === '' || raw === undefined || raw === null ? null : field.options[Number(raw)] ?? null
  if (raw === undefined || raw === null || String(raw).trim() === '') return null
  if (field.control === 'number') {
    const number = Number(String(raw).trim())
    return Number.isFinite(number) ? number : String(raw)
  }

  return String(raw)
}

/**
 * Whether a condition holds for the answers: equals, notEquals, filled or empty, as the API checks it. Values are
 * compared as text, so 3 equals "3"; false counts as an answer.
 */
export function conditionMet(condition, answer) {
  if (!condition) return true

  const op = String(condition.op ?? 'equals').toLowerCase()
  const filled = answer !== null && answer !== undefined && !(typeof answer === 'string' && answer.length === 0) && !(Array.isArray(answer) && answer.length === 0)

  if (op === 'filled') return filled
  if (op === 'empty') return !filled

  const same = conditionText(answer) === conditionText(condition.value)

  return op === 'notequals' ? !same : same
}

/**
 * A function that tells whether a field is shown with the values of now. A field shown under a hidden one is hidden
 * too, so a chain of conditions folds away together.
 */
export function visibility(fields, values) {
  const byName = new Map(fields.map(f => [f.name, f]))
  const cache = new Map()

  const shown = (field, depth = 0) => {
    if (!field?.showWhen) return true
    if (cache.has(field.name)) return cache.get(field.name)
    if (depth > 20) return true

    const source = byName.get(field.showWhen.field)
    const result = (!source || shown(source, depth + 1)) && conditionMet(field.showWhen, currentAnswer(source, values[source?.name]))

    cache.set(field.name, result)

    return result
  }

  return (field) => shown(field)
}

/** Whether a file fits the accept list of a field (`.pdf,image/*`), as the API checks it. */
export function fileAccepted(accept, file) {
  if (!accept?.trim()) return true

  const name = (file?.name ?? '').toLowerCase()
  const type = (file?.type ?? '').toLowerCase()

  return accept.split(',').map(a => a.trim().toLowerCase()).filter(Boolean).some(item => {
    if (item.startsWith('.')) return name.endsWith(item)
    if (item.endsWith('/*')) return type.startsWith(item.slice(0, -1))

    return type === item
  })
}

const isRecord = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)
const isRowList = (value) => Array.isArray(value) && value.length > 0 && value.every(isRecord)
const isPlain = (value) => value === null || typeof value !== 'object'

/** The columns of rows: their keys in the order they first appear, at most 30. */
function columnsOf(rows) {
  const keys = []

  for (const row of rows) {
    for (const key of Object.keys(row)) {
      if (keys.length >= 30) return keys
      if (!keys.includes(key)) keys.push(key)
    }
  }

  return keys
}

/** A value in a cell or beside its name: plain values as they are, objects and lists as JSON. */
export function resultText(value) {
  if (value === null || value === undefined) return ''
  if (typeof value === 'object') return JSON.stringify(value)

  return String(value)
}

/**
 * How the result of a run is shown: a text; values beside their names; a table of rows, under the plain values beside
 * it; or JSON for anything else. The results of a run are keyed by step, so one step's result is the result itself.
 */
export function describeResult(result) {
  if (result === undefined || result === null) return null
  if (typeof result !== 'object') return { kind: 'text', text: String(result) }
  if (isRowList(result)) return { kind: 'rows', pairs: [], columns: columnsOf(result), rows: result }

  if (!Array.isArray(result)) {
    const entries = Object.entries(result)

    if (entries.length === 1 && isPlain(entries[0][1])) return { kind: 'text', text: String(entries[0][1] ?? '') }
    if (entries.length === 1) return describeResult(entries[0][1])

    const plain = entries.filter(([, v]) => isPlain(v))
    const lists = entries.filter(([, v]) => isRowList(v))

    if (entries.length > 0 && plain.length === entries.length) return { kind: 'pairs', pairs: plain.map(([k, v]) => [k, resultText(v)]) }

    if (lists.length === 1 && plain.length + 1 === entries.length) {
      const rows = lists[0][1]

      return { kind: 'rows', pairs: plain.map(([k, v]) => [k, resultText(v)]), columns: columnsOf(rows), rows }
    }
  }

  return { kind: 'json', text: JSON.stringify(result, null, 2) }
}

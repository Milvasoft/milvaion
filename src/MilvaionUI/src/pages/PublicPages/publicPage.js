/**
 * Helpers for the public pages of a workflow: a form (/f/{token}) whose answers start a run, and a chat (/c/{token})
 * whose messages do. No sign-in: the token in the address is what opens the page.
 */

import { t } from '../../i18n'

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

  return Object.entries(properties)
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
export function answersFromValues(fields, values) {
  const answers = {}

  for (const field of fields) {
    const raw = values[field.name]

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
export const chatStorageKey = (token) => `milvaion.chat.${token}`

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

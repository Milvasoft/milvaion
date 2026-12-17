/** The JSON Schema of a workflow's run input, kept as text while it is edited. */

import { t } from '../../../i18n'
import { ORDER_KEY, orderedProperties } from '../../../utils/schemaOrder'

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

/** The schema as `{ value }`, null for none, or `{ error }`. */
export function parseSchema(text) {
  if (!text?.trim()) return { value: null }

  try {
    const value = JSON.parse(text)

    return isObject(value) ? { value } : { error: t('builder:validation.jsonObject') }
  } catch (err) {
    return { error: err.message }
  }
}

export const FIELD_TYPES = ['string', 'number', 'integer', 'boolean', 'object', 'array']

/** Can the schema be edited field by field? Otherwise it is only shown as JSON. */
export function isFieldSchema(schema) {
  if (schema === null) return true
  if (schema.type !== undefined && schema.type !== 'object') return false
  if (schema.required !== undefined && !Array.isArray(schema.required)) return false

  return schema.properties === undefined || (isObject(schema.properties) && Object.values(schema.properties).every(isObject))
}

/** The fields of a schema, in order. `type` is empty when the schema does not name a single one. */
export const schemaFields = (schema) => orderedProperties(schema).map(([name, definition]) => ({
  name,
  type: typeof definition.type === 'string' ? definition.type : '',
  description: typeof definition.description === 'string' ? definition.description : '',
  required: (schema.required ?? []).includes(name),
  definition,
}))

const omit = (object, ...keys) => Object.fromEntries(Object.entries(object).filter(([key]) => !keys.includes(key)))

/** A schema with these properties and required names; null when nothing at all is left of it. */
function write(schema, properties, required) {
  const rest = omit(schema ?? { type: 'object' }, 'properties', 'required', ORDER_KEY)
  const next = { ...rest, properties }

  if (required.length > 0) next.required = required

  return Object.keys(properties).length === 0 && Object.keys(rest).every(key => key === 'type') ? null : next
}

const requiredOf = (schema) => schema?.required ?? []

export function addField(schema) {
  const properties = schema?.properties ?? {}

  let name = 'field'

  for (let n = 2; Object.hasOwn(properties, name); n++) name = `field_${n}`

  return write(schema, { ...properties, [name]: { type: 'string' } }, requiredOf(schema))
}

export function removeField(schema, name) {
  return write(schema, omit(schema.properties, name), requiredOf(schema).filter(n => n !== name))
}

export function renameField(schema, name, to) {
  const properties = Object.fromEntries(Object.entries(schema.properties).map(([key, value]) => [key === name ? to : key, value]))

  return write(schema, properties, requiredOf(schema).map(n => n === name ? to : n))
}

export function setRequired(schema, name, required) {
  const others = requiredOf(schema).filter(n => n !== name)

  return write(schema, schema.properties, required ? [...others, name] : others)
}

/** Changes keywords of one field; an empty value removes the keyword. */
export function setKeyword(schema, name, keyword, value) {
  const old = schema.properties[name]
  const definition = value === '' ? omit(old, keyword) : { ...old, [keyword]: value }

  return write(schema, { ...schema.properties, [name]: definition }, requiredOf(schema))
}

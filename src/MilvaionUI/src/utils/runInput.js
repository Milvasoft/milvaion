/**
 * The input of a workflow run, as a form made from the workflow's input schema. Only a schema
 * whose top level is an object of simple fields becomes a form; anything else is edited as JSON.
 * The API checks the input against the schema either way.
 */

import { t } from '../i18n'

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

const SIMPLE = new Set(['string', 'number', 'integer', 'boolean'])

/** The fields of the form, or null when the schema is edited as JSON. */
export function inputFields(schema) {
  if (!isObject(schema) || (schema.type !== undefined && schema.type !== 'object') || !isObject(schema.properties ?? {})) return null

  const required = Array.isArray(schema.required) ? schema.required : []

  const fields = Object.entries(schema.properties ?? {}).map(([name, definition]) => {
    const type = isObject(definition) && typeof definition.type === 'string' ? definition.type : null

    return {
      name,
      type: SIMPLE.has(type) ? type : 'json',
      required: required.includes(name),
      enum: Array.isArray(definition?.enum) && definition.enum.every(v => typeof v === 'string' || typeof v === 'number') ? definition.enum : null,
      title: typeof definition?.title === 'string' ? definition.title : null,
      description: typeof definition?.description === 'string' ? definition.description : null,
      default: definition?.default,
    }
  })

  // Required fields first; the store may have changed the order of the rest (jsonb sorts keys).
  return [...fields.filter(f => f.required), ...fields.filter(f => !f.required)]
}

/** What the form starts with: the defaults of the schema, as text. */
export const initialValues = (fields) => Object.fromEntries(fields.map(f => [f.name,
  f.default === undefined ? (f.type === 'boolean' ? '' : '') : f.type === 'json' ? JSON.stringify(f.default) : String(f.default)]))

/**
 * The input the form describes, as `{ value }` or `{ errors: { field: message } }`. An empty
 * field is left out, so that a field that is not required stays missing rather than empty.
 */
export function buildInput(fields, values) {
  const value = {}
  const errors = {}

  for (const field of fields) {
    const text = values[field.name] ?? ''

    if (text === '') {
      if (field.required) errors[field.name] = t('shared:runInput.required')
      continue
    }

    switch (field.type) {
      case 'number':
      case 'integer': {
        const number = Number(text)

        if (text.trim() === '' || !Number.isFinite(number)) errors[field.name] = t('shared:runInput.number')
        else if (field.type === 'integer' && !Number.isInteger(number)) errors[field.name] = t('shared:runInput.integer')
        else value[field.name] = number
        break
      }

      case 'boolean':
        value[field.name] = text === 'true'
        break

      case 'json':
        try {
          value[field.name] = JSON.parse(text)
        } catch {
          errors[field.name] = t('shared:runInput.json')
        }
        break

      default:
        value[field.name] = text
    }
  }

  return Object.keys(errors).length > 0 ? { errors } : { value }
}

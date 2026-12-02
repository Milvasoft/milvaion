import { createContext } from 'react'

/**
 * The fields of what a step returns, for the input column and the field picker.
 */

/**
 * The fields that can be read by the step being edited, as
 * `[{ key, stepName, fields: [{ path, type }] }]`, the closest step first.
 */
export const FieldsContext = createContext([])

const MAX_DEPTH = 4

const typeOf = (value) => value === null ? 'null' : Array.isArray(value) ? 'array' : typeof value

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

function fieldsOfValue(value, path = []) {
  if (!isObject(value) || path.length > MAX_DEPTH) return []

  return Object.entries(value).flatMap(([key, child]) => [
    { path: [...path, key], type: typeOf(child) },
    ...fieldsOfValue(child, [...path, key]),
  ])
}

/**
 * Fields as the worker describes them, otherwise those of the sample value.
 *
 * @param {object[]} resultFields Result schema from the worker, flattened.
 * @param {*} sample Value the step returned in the sample run.
 * @returns {{fields: object[], fromSample: boolean}}
 */
export function stepFields(resultFields, sample) {
  return resultFields?.length > 0
    ? { fields: resultFields.map(field => ({ ...field, path: field.name.split('.') })), fromSample: false }
    : { fields: fieldsOfValue(sample), fromSample: true }
}

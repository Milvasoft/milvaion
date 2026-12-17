/**
 * The order of the fields of an input schema. The database keeps JSON objects with their keys sorted, so the API
 * writes the order the author gave the properties to "x-order"; these helpers read it back.
 */

export const ORDER_KEY = 'x-order'

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

/** The [name, definition] pairs of the properties of a schema, in the author's order. */
export function orderedProperties(schema) {
  const properties = schema?.properties

  if (!isObject(properties)) return []

  const order = Array.isArray(schema[ORDER_KEY]) ? schema[ORDER_KEY].filter(name => Object.hasOwn(properties, name)) : []
  const names = [...new Set(order), ...Object.keys(properties).filter(name => !order.includes(name))]

  return names.map(name => [name, properties[name]])
}

/**
 * The schema with its properties rebuilt in the author's order and without "x-order", for an editor that changes
 * them: the API writes the order again from the properties it gets.
 */
export function withPropertyOrder(schema) {
  if (!isObject(schema) || !isObject(schema.properties)) return schema

  const rest = Object.fromEntries(Object.entries(schema).filter(([key]) => key !== ORDER_KEY))

  return { ...rest, properties: Object.fromEntries(orderedProperties(schema)) }
}

import { describe, expect, it } from 'vitest'
import { orderedProperties, withPropertyOrder } from './schemaOrder'

describe('schemaOrder', () => {
  const stored = {
    type: 'object',
    // The order the database keeps: shorter keys first.
    properties: { count: { type: 'integer' }, customer: { type: 'string' }, priority: { type: 'string' } },
    'x-order': ['customer', 'count', 'priority'],
  }

  it('lists the properties in the author order', () => {
    expect(orderedProperties(stored).map(([name]) => name)).toEqual(['customer', 'count', 'priority'])
  })

  it('puts properties missing from the order after the others', () => {
    const schema = { ...stored, properties: { ...stored.properties, note: { type: 'string' } } }

    expect(orderedProperties(schema).map(([name]) => name)).toEqual(['customer', 'count', 'priority', 'note'])
  })

  it('ignores names in the order that are not properties', () => {
    expect(orderedProperties({ properties: { a: {}, b: {} }, 'x-order': ['gone', 'b'] }).map(([name]) => name)).toEqual(['b', 'a'])
  })

  it('rebuilds the properties in order without the order keyword', () => {
    const schema = withPropertyOrder(stored)

    expect(Object.keys(schema.properties)).toEqual(['customer', 'count', 'priority'])
    expect(schema['x-order']).toBeUndefined()
    expect(schema.type).toBe('object')
  })

  it('leaves a schema without properties as it is', () => {
    expect(withPropertyOrder(null)).toBeNull()
    expect(orderedProperties({})).toEqual([])
  })
})

import { describe, expect, it } from 'vitest'
import { addField, isFieldSchema, parseSchema, removeField, renameField, schemaFields, setKeyword, setRequired } from './inputSchema'

const schema = {
  $schema: 'https://json-schema.org/draft/2020-12/schema',
  type: 'object',
  additionalProperties: false,
  properties: { id: { type: 'string', format: 'uuid' }, count: { type: ['integer', 'null'], minimum: 1 } },
  required: ['id'],
}

describe('the input schema', () => {
  it('is none, an object, or an error', () => {
    expect(parseSchema('  ')).toEqual({ value: null })
    expect(parseSchema('{"a":1}')).toEqual({ value: { a: 1 } })
    expect(parseSchema('[]').error).toBeTruthy()
    expect(parseSchema('null').error).toBeTruthy()
    expect(parseSchema('{').error).toBeTruthy()
  })

  it('is only edited by field when its fields can be shown', () => {
    expect(isFieldSchema(null)).toBe(true)
    expect(isFieldSchema(schema)).toBe(true)
    expect(isFieldSchema({ $ref: '#/x' })).toBe(true)
    expect(isFieldSchema({ type: 'array' })).toBe(false)
    expect(isFieldSchema({ properties: { a: true } })).toBe(false)
    expect(isFieldSchema({ required: 'id' })).toBe(false)
  })

  it('lists its fields', () => {
    expect(schemaFields(schema).map(f => [f.name, f.type, f.required])).toEqual([['id', 'string', true], ['count', '', false]])
  })

  it('keeps what an edit does not touch', () => {
    const next = setKeyword(renameField(schema, 'id', 'key'), 'count', 'description', 'How many')

    expect(next).toEqual({
      ...schema,
      properties: { key: { type: 'string', format: 'uuid' }, count: { type: ['integer', 'null'], minimum: 1, description: 'How many' } },
      required: ['key'],
    })
    expect(Object.keys(next.properties)).toEqual(['key', 'count'])
  })

  it('adds, requires and removes fields', () => {
    const one = addField(null)

    expect(one).toEqual({ type: 'object', properties: { field: { type: 'string' } } })
    expect(Object.keys(addField(one).properties)).toEqual(['field', 'field_2'])
    expect(setRequired(one, 'field', true).required).toEqual(['field'])
    expect(setRequired(setRequired(one, 'field', true), 'field', false)).toEqual(one)
    expect(removeField(setRequired(one, 'field', true), 'field')).toBeNull()
  })

  it('does not drop other keywords with its last field', () => {
    expect(removeField({ type: 'object', title: 'kept', properties: { a: {} } }, 'a')).toEqual({ type: 'object', title: 'kept', properties: {} })
  })

  it('removes an emptied description', () => {
    expect(setKeyword({ properties: { a: { type: 'string', description: 'x' } } }, 'a', 'description', '').properties.a).toEqual({ type: 'string' })
  })
})

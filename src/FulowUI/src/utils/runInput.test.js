import { describe, expect, it } from 'vitest'
import { buildInput, initialValues, inputFields } from './runInput'

const schema = {
  type: 'object',
  required: ['postId', 'channel'],
  properties: {
    postId: { type: 'integer', title: 'Post' },
    channel: { type: 'string', enum: ['web', 'mail'] },
    ratio: { type: 'number', default: 0.5 },
    urgent: { type: 'boolean' },
    tags: { type: 'array', items: { type: 'string' } },
    nullable: { type: ['string', 'null'] },
  },
}

describe('the run input form', () => {
  it('puts required fields first', () => {
    expect(inputFields({ required: ['b'], properties: { a: { type: 'string' }, b: { type: 'string' } } }).map(f => f.name)).toEqual(['b', 'a'])
  })

  it('has a field for each property, and JSON for the rest', () => {
    expect(inputFields(schema).map(f => [f.name, f.type, f.required, f.enum])).toEqual([
      ['postId', 'integer', true, null],
      ['channel', 'string', true, ['web', 'mail']],
      ['ratio', 'number', false, null],
      ['urgent', 'boolean', false, null],
      ['tags', 'json', false, null],
      ['nullable', 'json', false, null],
    ])
  })

  it('is no form for a schema that is not an object', () => {
    expect(inputFields({ type: 'array' })).toBeNull()
    expect(inputFields(null)).toBeNull()
    expect(inputFields({ properties: [] })).toBeNull()
    expect(inputFields({})).toEqual([])
  })

  it('starts with the defaults', () => {
    expect(initialValues(inputFields(schema))).toMatchObject({ ratio: '0.5', postId: '' })
  })

  it('builds the input with the types of the schema, leaving empty fields out', () => {
    const fields = inputFields(schema)

    expect(buildInput(fields, { postId: '42', channel: 'web', ratio: '', urgent: 'false', tags: '["a"]', nullable: 'null' }))
      .toEqual({ value: { postId: 42, channel: 'web', urgent: false, tags: ['a'], nullable: null } })
  })

  it('names what is wrong', () => {
    const fields = inputFields(schema)

    expect(buildInput(fields, { postId: '4.5', ratio: 'x', tags: '[' })).toEqual({
      errors: { postId: 'A whole number is needed.', channel: 'Required.', ratio: 'A number is needed.', tags: 'This is not JSON.' },
    })
  })
})

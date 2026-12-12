import { describe, expect, it } from 'vitest'
import { answersFromValues, chatSession, chatStorageKey, fieldsFromSchema, initialValues, isEmbed, pageErrorMessage, pagesEndpoint } from './publicPage'

const schema = {
  type: 'object',
  required: ['name', 'size'],
  properties: {
    name: { type: 'string', title: 'Your name', description: 'As on your ID', maxLength: 80, examples: ['Ada'] },
    email: { type: 'string', format: 'email' },
    notes: { type: 'string', 'x-multiline': true },
    long: { type: 'string', maxLength: 5000 },
    size: { type: 'string', enum: ['S', 'M', 'L'], default: 'M' },
    count: { type: 'integer', minimum: 1, maximum: 10 },
    price: { type: ['number', 'null'] },
    agree: { type: 'boolean', default: true },
    tags: { type: 'array', items: { type: 'string' } },
    meta: { type: 'object' },
    when: { type: 'string', format: 'date-time' },
    code: { type: 'string', pattern: '^[A-Z]{3}$' },
  },
}

const byName = (fields) => Object.fromEntries(fields.map(f => [f.name, f]))

describe('the fields of a form', () => {
  const fields = byName(fieldsFromSchema(schema))

  it('follow the schema, in its order', () => {
    expect(Object.keys(fields)).toEqual(Object.keys(schema.properties))
  })

  it('get a control for their type', () => {
    expect(fields.name).toMatchObject({ control: 'text', inputType: 'text', label: 'Your name', description: 'As on your ID', required: true, placeholder: 'Ada' })
    expect(fields.email).toMatchObject({ control: 'text', inputType: 'email', label: 'email', required: false })
    expect(fields.notes.control).toBe('textarea')
    expect(fields.long.control).toBe('textarea')
    expect(fields.size).toMatchObject({ control: 'select', options: ['S', 'M', 'L'], required: true })
    expect(fields.count).toMatchObject({ control: 'number', type: 'integer' })
    expect(fields.price).toMatchObject({ control: 'number', type: 'number' })
    expect(fields.agree.control).toBe('checkbox')
    expect(fields.tags).toMatchObject({ control: 'json', type: 'array' })
    expect(fields.meta).toMatchObject({ control: 'json', type: 'object' })
    expect(fields.when.inputType).toBe('datetime-local')
  })

  it('are none without a schema', () => {
    expect(fieldsFromSchema(null)).toEqual([])
    expect(fieldsFromSchema({ type: 'object' })).toEqual([])
  })

  it('start from their defaults', () => {
    const values = initialValues(fieldsFromSchema(schema))

    expect(values.size).toBe('1')
    expect(values.agree).toBe(true)
    expect(values.name).toBe('')
  })
})

describe('the answers of a form', () => {
  const fields = fieldsFromSchema(schema)
  const base = { ...initialValues(fields), name: 'Ada' }

  it('become the input of the run, without empty optional fields', () => {
    expect(answersFromValues(fields, { ...base, count: '3', price: '9.5', tags: '["a"]', meta: '{"x":1}', code: 'ABC' })).toEqual({
      value: { name: 'Ada', size: 'M', count: 3, price: 9.5, agree: true, tags: ['a'], meta: { x: 1 }, code: 'ABC' },
    })
  })

  it('keep a false check box', () => {
    expect(answersFromValues(fields, { ...base, agree: false }).value.agree).toBe(false)
  })

  it('turn a local date and time into ISO 8601', () => {
    expect(answersFromValues(fields, { ...base, when: '2026-12-12T10:30' }).value.when).toBe(new Date('2026-12-12T10:30').toISOString())
  })

  it('name the first field that is wrong', () => {
    expect(answersFromValues(fields, { ...base, name: ' ' })).toMatchObject({ field: 'name', error: 'Your name is required.' })
    expect(answersFromValues(fields, { ...base, size: '' }).field).toBe('size')
    expect(answersFromValues(fields, { ...base, count: 'x' }).field).toBe('count')
    expect(answersFromValues(fields, { ...base, count: '1.5' }).field).toBe('count')
    expect(answersFromValues(fields, { ...base, count: '11' }).error).toBe('count must be at most 10.')
    expect(answersFromValues(fields, { ...base, tags: '{}' }).field).toBe('tags')
    expect(answersFromValues(fields, { ...base, meta: '[1]' }).field).toBe('meta')
    expect(answersFromValues(fields, { ...base, meta: '{' }).field).toBe('meta')
    expect(answersFromValues(fields, { ...base, code: 'abc' }).field).toBe('code')
    expect(answersFromValues(fields, { ...base, name: 'x'.repeat(81) }).field).toBe('name')
  })
})

describe('a chat session', () => {
  const memory = () => {
    const items = {}

    return { getItem: k => items[k] ?? null, setItem: (k, v) => { items[k] = v }, items }
  }

  it('is kept per page', () => {
    const storage = memory()
    const first = chatSession('tok', storage, () => 'abc-1')

    expect(first).toBe('abc-1')
    expect(storage.items[chatStorageKey('tok')]).toBe('abc-1')
    expect(chatSession('tok', storage, () => 'other')).toBe('abc-1')
    expect(chatSession('tok2', storage, () => 'b-2')).toBe('b-2')
  })

  it('is made again when the stored one is not valid', () => {
    const storage = memory()

    storage.setItem(chatStorageKey('tok'), 'not valid!')
    expect(chatSession('tok', storage, () => 'fresh')).toBe('fresh')
  })

  it('works without storage', () => {
    const broken = { getItem: () => { throw new Error('no') }, setItem: () => { throw new Error('no') } }

    expect(chatSession('tok', broken, () => 'x')).toBe('x')
    expect(chatSession('tok', null, () => 'y')).toBe('y')
    expect(chatSession('tok', null)).toMatch(/^[A-Za-z0-9_-]+$/)
  })
})

describe('the public page endpoints', () => {
  it('are under the API', () => {
    expect(pagesEndpoint('https://m.example.com/milvaion/api/v1/', '/chat')).toBe('https://m.example.com/milvaion/api/v1/public/pages/chat')
    expect(pagesEndpoint('/api/v1', '/describe')).toBe('/api/v1/public/pages/describe')
  })

  it('know an embedded page', () => {
    expect(isEmbed('?embed=1')).toBe(true)
    expect(isEmbed('?embed=0')).toBe(false)
    expect(isEmbed('')).toBe(false)
  })

  it('explain their errors', () => {
    expect(pageErrorMessage(429, { error: 'x' })).toMatch(/Too many/)
    expect(pageErrorMessage(404, { error: 'x' })).toBe('This page is not available.')
    expect(pageErrorMessage(422, { error: 'name is required' })).toBe('name is required')
    expect(pageErrorMessage(0)).toMatch(/could not be reached/)
    expect(pageErrorMessage(500, null)).toMatch(/went wrong/)
  })
})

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
    expect(pagesEndpoint('https://m.example.com/fulow/api/v1/', '/chat')).toBe('https://m.example.com/fulow/api/v1/public/pages/chat')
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

describe('form layout', async () => {
  const { arrangeFields, conditionMet, visibility, answersFromValues, fieldsFromSchema, initialValues, fileAccepted, describeResult } = await import('./publicPage')

  const schema = {
    properties: {
      kind: { type: 'string', enum: ['person', 'business'] },
      company: { type: 'string' },
      size: { type: 'integer' },
      cv: { type: 'string' },
      note: { type: 'string' },
    },
    required: ['company', 'cv'],
  }

  const layout = {
    steps: [
      { title: 'Who', sections: [{ columns: 2, fields: [{ name: 'kind' }, { name: 'company', span: 2, showWhen: { field: 'kind', op: 'equals', value: 'business' } }, { name: 'size', showWhen: { field: 'company', op: 'filled' } }] }] },
      { title: 'Files', sections: [{ columns: 1, fields: [{ name: 'cv', control: 'file', accept: '.pdf' }, { name: 'missing' }] }] },
    ],
  }

  it('places the fields and adds the rest to the last step', () => {
    const steps = arrangeFields(fieldsFromSchema(schema), layout)

    expect(steps).toHaveLength(2)
    expect(steps[0].sections[0].fields.map(f => [f.name, f.span])).toEqual([['kind', 1], ['company', 2], ['size', 1]])
    expect(steps[1].sections.map(s => s.fields.map(f => f.name))).toEqual([['cv'], ['note']])
    expect(steps[1].sections[0].fields[0]).toMatchObject({ control: 'file', accept: '.pdf', maxSizeMb: 10 })
  })

  it('without a layout shows one step', () => {
    expect(arrangeFields(fieldsFromSchema(schema), null)).toHaveLength(1)
  })

  it('compares answers as the API does', () => {
    expect(conditionMet({ op: 'equals', value: '3' }, 3)).toBe(true)
    expect(conditionMet({ op: 'notEquals', value: 'a' }, 'b')).toBe(true)
    expect(conditionMet({ op: 'notequals', value: 'a' }, 'a')).toBe(false)
    expect(conditionMet({ op: 'filled' }, false)).toBe(true)
    expect(conditionMet({ op: 'empty' }, '')).toBe(true)
    expect(conditionMet({ op: 'equals', value: 'true' }, true)).toBe(true)
  })

  it('hides a chain of conditions and skips hidden required fields', () => {
    const fields = arrangeFields(fieldsFromSchema(schema), layout).flatMap(s => s.sections.flatMap(x => x.fields))
    const values = { ...initialValues(fields), company: 'Acme', kind: '0' }
    const isVisible = visibility(fields, values)

    expect(isVisible(fields.find(f => f.name === 'company'))).toBe(false)
    expect(isVisible(fields.find(f => f.name === 'size'))).toBe(false)

    const answers = answersFromValues(fields, { ...values, cv: { ref: 'fulow://p/uploads/1/cv.pdf', name: 'cv.pdf' } }, isVisible)

    expect(answers.value).toEqual({ kind: 'person', cv: 'fulow://p/uploads/1/cv.pdf' })
    expect(answersFromValues(fields, values, isVisible).field).toBe('cv')
  })

  it('checks file types', () => {
    expect(fileAccepted('.pdf,image/*', { name: 'a.PDF', type: 'application/pdf' })).toBe(true)
    expect(fileAccepted('image/*', { name: 'a.png', type: 'image/png' })).toBe(true)
    expect(fileAccepted('.pdf', { name: 'a.txt', type: 'text/plain' })).toBe(false)
    expect(fileAccepted('', { name: 'a.txt' })).toBe(true)
  })

  it('describes results', () => {
    expect(describeResult({ summarize: 'done' })).toEqual({ kind: 'text', text: 'done' })
    expect(describeResult({ step: { a: 1, b: 'x' } })).toEqual({ kind: 'pairs', pairs: [['a', '1'], ['b', 'x']] })
    expect(describeResult([1, 2]).kind).toBe('json')
    expect(describeResult(null)).toBeNull()
  })

  it('shows a result with rows as its plain values and a table', async () => {
    const { describeResult } = await import('./publicPage')
    const items = [{ no: 1, amount: 10 }, { no: 2, amount: 20, note: { a: 1 } }]

    expect(describeResult({ orders: { customer: 'Acme', total: 30, items } })).toEqual({
      kind: 'rows', pairs: [['customer', 'Acme'], ['total', '30']], columns: ['no', 'amount', 'note'], rows: items,
    })
    expect(describeResult(items)).toMatchObject({ kind: 'rows', pairs: [] })
    // Two lists, or a nested object beside the list: shown as JSON.
    expect(describeResult({ a: items, b: items }).kind).toBe('json')
    expect(describeResult({ a: items, b: { c: 1 } }).kind).toBe('json')
  })
})

import { describe, expect, it } from 'vitest'
import {
  ALL, appendRule, expressionStrings, fieldExpression, fieldLabel, fieldName, hasExpression, insertIntoJson, insertReference,
  isSingleExpression, literalText, readsStep, renameStepInJson, renameStepInText, renameStepInValue, ruleText,
} from './expressions'

describe('building references', () => {
  it.each([
    [[], '{{ steps.load.result }}'],
    [['item', 'name'], '{{ steps.load.result.item.name }}'],
    [['items', 0, 'id'], '{{ steps.load.result.items[0].id }}'],
    [['items', ALL, 'id'], '{{ steps.load.result.items[*].id }}'],
    [["it's", 'a b'], "{{ steps.load.result['it\\'s']['a b'] }}"],
    [['[*]'], "{{ steps.load.result['[*]'] }}"],
  ])('%j', (path, expected) => expect(fieldExpression({ key: 'load', path })).toBe(expected))

  it('survives the drag, which passes it as JSON', () => {
    expect(fieldExpression(JSON.parse(JSON.stringify({ key: 'load', path: ['a', ALL, 'b'] })))).toBe('{{ steps.load.result.a[*].b }}')
  })

  it('reads the status and error of a step too', () => {
    expect(fieldExpression({ key: 'load', root: 'status' })).toBe('{{ steps.load.status }}')
    expect(fieldName({ root: 'error' })).toBe('error')
  })

  it('names a field after its last property', () => {
    expect(fieldName({ path: ['items', 0] })).toBe('items')
    expect(fieldName({ path: [ALL] })).toBe('value')
  })
})

describe('finding expressions', () => {
  it.each([
    ['plain', false],
    ['{{secret:db}} and {{ secret:other }}', false],
    ['{{secret:db}} {{ now() }}', true],
    ['{{ unfinished', true],
    [null, false],
    [5, false],
  ])('%j holds an expression: %s', (text, expected) => expect(hasExpression(text)).toBe(expected))

  it.each([
    ['{{ a }}', true],
    ['  {{ a }}  ', true],
    ["{{ '}}' == x }}", true],
    ['{{ a }} {{ b }}', false],
    ['x {{ a }}', false],
    ['{{ a', false],
    ['{{ }}', false],
    ['{{secret:db}}', false],
    ['', false],
    [undefined, false],
  ])('%j is one expression: %s', (text, expected) => expect(isSingleExpression(text)).toBe(expected))

  it('lists the strings of a value with their paths', () => {
    expect(expressionStrings({ a: '{{ x }}', b: { c: ['no', '{{ y }}'] }, d: '{{secret:s}}', e: 5, f: null })).toEqual([
      { path: 'a', template: '{{ x }}' },
      { path: 'b.c[1]', template: '{{ y }}' },
    ])
  })
})

describe('inserting a reference', () => {
  it('wraps it, except inside an expression', () => {
    expect(insertReference('Hi ', 3, { key: 'a' })).toBe('Hi {{ steps.a.result }}')
    expect(insertReference('{{ length() }}', 10, { key: 'a' })).toBe('{{ length(steps.a.result) }}')
  })

  it('keeps JSON valid wherever it lands', () => {
    expect(JSON.parse(insertIntoJson('', 0, { key: 'a', path: ['x'] }))).toEqual({ x: '{{ steps.a.result.x }}' })
    expect(JSON.parse(insertIntoJson('{"k": }', 6, { key: 'a', path: ['x'] }))).toEqual({ k: '{{ steps.a.result.x }}' })
    expect(JSON.parse(insertIntoJson('{"k": "id "}', 10, { key: 'a', path: ["it's"] }))).toEqual({ k: "id {{ steps.a.result['it\\'s'] }}" })
    expect(JSON.parse(insertIntoJson('{"k": "{{ lower() }}"}', 16, { key: 'a', path: ['x'] }))).toEqual({ k: '{{ lower(steps.a.result.x) }}' })
    expect(JSON.parse(insertIntoJson('{"q\\"": "v"}', 9, { key: 'a', path: ['x'] }))).toEqual({ 'q"': '{{ steps.a.result.x }}v' })
    // Between fields, or after the last one, it becomes a field of its own.
    expect(JSON.parse(insertIntoJson('{"text": "x"}', 12, { key: 'a', path: ['id'] }))).toEqual({ text: 'x', id: '{{ steps.a.result.id }}' })
    expect(JSON.parse(insertIntoJson('{"id": 1}', 1, { key: 'a', path: ['id'] }))).toEqual({ id_2: '{{ steps.a.result.id }}', id: 1 })
    expect(JSON.parse(insertIntoJson('{"a": 1, "b": 2}', 8, { root: 'input', path: ['n'] }))).toEqual({ a: 1, n: '{{ input.n }}', b: 2 })
    expect(JSON.parse(insertIntoJson('{}', 1, { root: 'input', path: ['n'] }))).toEqual({ n: '{{ input.n }}' })
    expect(JSON.parse(insertIntoJson('[1, ]', 4, { root: 'input', path: ['n'] }))).toEqual([1, '{{ input.n }}'])
  })
})

describe('renaming a step', () => {
  it.each([
    ['{{ steps.a.result.x }}', '{{ steps.b.result.x }}'],
    ["{{ steps . a.status == 'steps.a' }}", "{{ steps . b.status == 'steps.a' }}"],
    ['{{ steps.ab.result }} {{ steps.a2.result }}', '{{ steps.ab.result }} {{ steps.a2.result }}'],
    ['{{ mysteps.a.x + input.steps.a }}', '{{ mysteps.a.x + input.steps.a }}'],
    ['steps.a.result stays outside', 'steps.a.result stays outside'],
    ['{{secret:steps.a}} {{ steps.a.error }}', '{{secret:steps.a}} {{ steps.b.error }}'],
    ["{{ '\\'' == steps.a.status }}", "{{ '\\'' == steps.b.status }}"],
    ['{{ steps.a.result', '{{ steps.b.result'],
    ["{{ '{{' }}name steps.a", "{{ '{{' }}name steps.a"],
  ])('%s', (text, expected) => expect(renameStepInText(text, 'a', 'b')).toBe(expected))

  it('knows which steps a text reads', () => {
    expect(readsStep('{{ steps.a.status }}', 'a')).toBe(true)
    expect(readsStep("{{ steps.ab.status == 'steps.a' }}", 'a')).toBe(false)
  })

  it('reaches every string of a value, and returns the value itself when nothing changed', () => {
    const value = { x: ['{{ steps.a.result }}', 1, null], y: { z: 'plain' } }

    expect(renameStepInValue(value, 'a', 'b')).toEqual({ x: ['{{ steps.b.result }}', 1, null], y: { z: 'plain' } })
    expect(renameStepInValue(value, 'other', 'b')).toBe(value)
  })

  it('leaves the formatting of JSON alone unless something changes', () => {
    const text = '{ "x":   "{{ steps.a.result }}" }'

    expect(renameStepInJson(text, 'zzz', 'b')).toBe(text)
    expect(JSON.parse(renameStepInJson(text, 'a', 'b'))).toEqual({ x: '{{ steps.b.result }}' })
    expect(renameStepInJson('{ "x": "{{ steps.a.result }}"', 'a', 'b')).toBe('{ "x": "{{ steps.b.result }}"')
    expect(renameStepInJson('', 'a', 'b')).toBe('')
  })
})

describe('comparisons', () => {
  it.each([
    ['5', '5'], ['-1.5', '-1.5'], ['true', 'true'], ['null', 'null'], ['a b', "'a b'"], ["it's", "'it\\'s'"], ['', "''"], ['1e', "'1e'"],
  ])('writes %j as %s', (value, expected) => expect(literalText(value)).toBe(expected))

  it('writes a status and a field', () => {
    expect(ruleText({ key: 'a', kind: 'status', operator: '==', value: 'Failed' })).toBe("steps.a.status == 'Failed'")
    expect(ruleText({ key: 'a', kind: 'field', field: 'item.count', operator: '>', value: '3' })).toBe('steps.a.result.item.count > 3')
    expect(ruleText({ key: 'a', kind: 'field', field: '', operator: '!=', value: 'null' })).toBe('steps.a.result != null')
  })

  it('joins them without changing what was there', () => {
    expect(appendRule('', 'x', '&&')).toBe('{{ x }}')
    expect(appendRule('{{ a }}', 'x', '&&')).toBe('{{ a && x }}')
    expect(appendRule('{{ a || b }}', 'x', '&&')).toBe('{{ (a || b) && x }}')
    expect(appendRule('{{ a && b }}', 'x', '||')).toBe('{{ a && b || x }}')
    expect(appendRule('{{ a ? b : c }}', 'x', '||')).toBe('{{ (a ? b : c) || x }}')
    expect(appendRule('{{ a ?? b }}', 'x', '&&')).toBe('{{ (a ?? b) && x }}')
  })
})

describe('the run input', () => {
  it('is read without a step', () => {
    expect(fieldExpression({ root: 'input', path: ['order', 'id'] })).toBe('{{ input.order.id }}')
    expect(fieldExpression({ root: 'input', path: [] })).toBe('{{ input }}')
    expect(fieldLabel({ root: 'input', path: ['a b'] })).toBe("input['a b']")
    expect(fieldName({ root: 'input', path: [] })).toBe('input')
    expect(insertReference('x', 1, { root: 'input', path: ['n'] })).toBe('x{{ input.n }}')
  })
})

describe('the item of a ForEach', () => {
  it('is read as item and index, without a step', () => {
    expect(fieldExpression({ key: '', root: 'item', path: [] })).toBe('{{ item }}')
    expect(fieldExpression({ key: '', root: 'item', path: ['customer', 'id'] })).toBe('{{ item.customer.id }}')
    expect(fieldExpression({ key: '', root: 'index' })).toBe('{{ index }}')
    expect(fieldLabel({ root: 'item', path: ['id'] })).toBe('item.id')
    expect(fieldName({ root: 'item', path: ['id'] })).toBe('id')
  })
})

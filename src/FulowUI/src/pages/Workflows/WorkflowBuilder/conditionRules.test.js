import { describe, expect, it } from 'vitest'
import { isComplete, ruleExpression, ruleProblem, rulesExpression, rulesMatch } from './conditionRules'

const rows = { ref: 'steps.read_file.result.rows', label: 'rows', type: 'array' }
const code = { ref: 'input.code' }
const name = { ref: 'input.name', type: 'string' }
const price = { ref: 'input.price', type: 'number' }
const emptyOfAnyType = (ref) => `(toString(${ref}) == '' || toString(${ref}) == '[]' || toString(${ref}) == '{}')`

describe('condition rules', () => {
  it('writes comparisons with quoted texts and plain numbers', () => {
    expect(ruleExpression({ field: rows, operator: 'gt', value: '3' })).toBe('steps.read_file.result.rows > 3')
    expect(ruleExpression({ field: { ref: 'input.name' }, operator: 'eq', value: "O'Neil" })).toBe("input.name == 'O\\'Neil'")
  })

  it('counts items, and checks for empty values without failing on null', () => {
    expect(ruleExpression({ field: { ...rows, count: true }, operator: 'gte', value: '1' })).toBe("length(steps.read_file.result.rows ?? '') >= 1")
    expect(ruleExpression({ field: rows, operator: 'empty' })).toBe("length(steps.read_file.result.rows ?? '') == 0")
    expect(ruleExpression({ field: rows, operator: 'notEmpty' })).toBe("length(steps.read_file.result.rows ?? '') > 0")
    expect(ruleExpression({ field: rows, operator: 'notContains', value: 'x' })).toBe("!contains(steps.read_file.result.rows ?? '', 'x')")
  })

  it('searches the text of a field for the value as text, even when either looks like a number or true', () => {
    for (const value of ['99', '1.5', 'true']) {
      expect(ruleExpression({ field: code, operator: 'contains', value })).toBe(`contains(toString(input.code ?? ''), '${value}')`)
      expect(ruleExpression({ field: code, operator: 'notContains', value })).toBe(`!contains(toString(input.code ?? ''), '${value}')`)
      expect(ruleExpression({ field: code, operator: 'startsWith', value })).toBe(`startsWith(toString(input.code ?? ''), '${value}')`)
      expect(ruleExpression({ field: code, operator: 'endsWith', value })).toBe(`endsWith(toString(input.code ?? ''), '${value}')`)
    }

    // A number field is read as text too.
    expect(ruleExpression({ field: price, operator: 'contains', value: '5' })).toBe("contains(toString(input.price ?? ''), '5')")
    // A list is searched for an item.
    expect(ruleExpression({ field: rows, operator: 'contains', value: '99' })).toBe("contains(steps.read_file.result.rows ?? '', 99)")
  })

  it('keeps a value with a leading zero, or one for a text field, as text', () => {
    expect(ruleExpression({ field: code, operator: 'eq', value: '01234' })).toBe("input.code == '01234'")
    expect(ruleExpression({ field: code, operator: 'neq', value: '-007' })).toBe("input.code != '-007'")
    expect(ruleExpression({ field: name, operator: 'eq', value: '5' })).toBe("input.name == '5'")
    expect(ruleExpression({ field: name, operator: 'eq', value: 'true' })).toBe("input.name == 'true'")
    expect(ruleExpression({ field: { ref: 'steps.a.status', status: true }, operator: 'eq', value: 'Completed' })).toBe("steps.a.status == 'Completed'")
  })

  it('writes plain numbers, true, false and null as they are for other fields', () => {
    expect(ruleExpression({ field: code, operator: 'eq', value: '5' })).toBe('input.code == 5')
    expect(ruleExpression({ field: code, operator: 'eq', value: '0.5' })).toBe('input.code == 0.5')
    expect(ruleExpression({ field: code, operator: 'eq', value: 'true' })).toBe('input.code == true')
    expect(ruleExpression({ field: price, operator: 'eq', value: '12' })).toBe('input.price == 12')
    expect(ruleExpression({ field: { ...rows, count: true }, operator: 'eq', value: '0' })).toBe("length(steps.read_file.result.rows ?? '') == 0")
  })

  it('checks for empty values in a way that works for numbers and for fields of unknown type', () => {
    expect(ruleExpression({ field: price, operator: 'empty' })).toBe('input.price == null')
    expect(ruleExpression({ field: price, operator: 'notEmpty' })).toBe('input.price != null')
    expect(ruleExpression({ field: name, operator: 'empty' })).toBe("length(input.name ?? '') == 0")
    expect(ruleExpression({ field: code, operator: 'empty' })).toBe(emptyOfAnyType('input.code'))
    expect(ruleExpression({ field: code, operator: 'notEmpty' })).toBe(`!${emptyOfAnyType('input.code')}`)
  })

  it('compares greater or less than a text as text, and flags it on a number field', () => {
    expect(ruleExpression({ field: code, operator: 'gt', value: 'abc' })).toBe("input.code > 'abc'")
    expect(ruleExpression({ field: code, operator: 'lte', value: '2026-01-01' })).toBe("input.code <= '2026-01-01'")
    expect(ruleExpression({ field: code, operator: 'lt', value: '-1.5' })).toBe('input.code < -1.5')

    expect(ruleProblem({ field: price, operator: 'gt', value: 'abc' })).toBe('numberExpected')
    expect(ruleProblem({ field: { ...rows, count: true }, operator: 'gte', value: 'many' })).toBe('numberExpected')
    expect(ruleProblem({ field: price, operator: 'eq', value: 'abc' })).toBe('numberExpected')
    expect(ruleProblem({ field: price, operator: 'gt', value: '3' })).toBeNull()
    expect(ruleProblem({ field: price, operator: 'contains', value: 'abc' })).toBeNull()
    expect(ruleProblem({ field: code, operator: 'gt', value: 'abc' })).toBeNull()
    expect(ruleProblem({ field: price, operator: 'gt', value: '' })).toBeNull()
  })

  it('joins the complete rules', () => {
    const items = [
      { field: rows, operator: 'notEmpty' },
      { field: { ref: 'steps.a.status' }, operator: 'eq', value: 'Completed' },
      { field: null, operator: 'eq', value: '1' },
      { field: rows, operator: 'eq', value: '' },
    ]

    expect(items.map(isComplete)).toEqual([true, true, false, false])
    expect(rulesExpression({ join: 'or', items })).toBe("{{ length(steps.read_file.result.rows ?? '') > 0 || steps.a.status == 'Completed' }}")
    expect(rulesExpression({ items: [] })).toBe('')
  })

  it('knows when the expression was edited by hand', () => {
    const rules = { join: 'and', items: [{ field: rows, operator: 'notEmpty' }] }

    expect(rulesMatch({ rules, expression: rulesExpression(rules) })).toBe(true)
    expect(rulesMatch({ rules, expression: '{{ true }}' })).toBe(false)
    expect(rulesMatch({ expression: '{{ true }}' })).toBe(false)
  })
})

import { describe, expect, it } from 'vitest'
import { isComplete, ruleExpression, rulesExpression, rulesMatch } from './conditionRules'

const rows = { ref: 'steps.read_file.result.rows', label: 'rows' }

describe('condition rules', () => {
  it('writes comparisons with quoted texts and plain numbers', () => {
    expect(ruleExpression({ field: rows, operator: 'gt', value: '3' })).toBe('steps.read_file.result.rows > 3')
    expect(ruleExpression({ field: { ref: 'input.name' }, operator: 'eq', value: "O'Neil" })).toBe("input.name == 'O\\'Neil'")
  })

  it('counts items, and checks for empty values without failing on null', () => {
    expect(ruleExpression({ field: { ...rows, count: true }, operator: 'gte', value: '1' })).toBe("length(steps.read_file.result.rows ?? '') >= 1")
    expect(ruleExpression({ field: rows, operator: 'empty' })).toBe("length(steps.read_file.result.rows ?? '') == 0")
    expect(ruleExpression({ field: rows, operator: 'notContains', value: 'x' })).toBe("!contains(steps.read_file.result.rows ?? '', 'x')")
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

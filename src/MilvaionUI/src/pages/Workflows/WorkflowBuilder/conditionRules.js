import { literalText } from './expressions'

/**
 * Conditions made of rules, for users who do not write expressions: "the rows of Read file, count, is greater than 3".
 * The rules are kept in the step's config beside the expression they make (`config.rules`), so the builder can show
 * them again; the engine reads only the expression. No React in here.
 *
 * A rule is `{ field: { ref, label, count }, operator, value }`: `ref` is what the expression reads
 * (`steps.read_file.result.rows`), `count` compares the number of items or characters instead of the value.
 */

/** The operators, by id, with whether they need a value and what types they suit. */
export const OPERATORS = [
  { id: 'eq', value: true },
  { id: 'neq', value: true },
  { id: 'gt', value: true, numeric: true },
  { id: 'gte', value: true, numeric: true },
  { id: 'lt', value: true, numeric: true },
  { id: 'lte', value: true, numeric: true },
  { id: 'contains', value: true },
  { id: 'notContains', value: true },
  { id: 'startsWith', value: true },
  { id: 'endsWith', value: true },
  { id: 'empty', value: false },
  { id: 'notEmpty', value: false },
  { id: 'isTrue', value: false },
  { id: 'isFalse', value: false },
]

export const operatorOf = (id) => OPERATORS.find(o => o.id === id) ?? OPERATORS[0]

const COMPARE = { eq: '==', neq: '!=', gt: '>', gte: '>=', lt: '<', lte: '<=' }

/** A new rule on a field. */
export const newRule = (field = null) => ({ field, operator: field?.count ? 'gt' : 'eq', value: '' })

/** Whether a rule says enough to be written. */
export const isComplete = (rule) => !!rule?.field?.ref && (!operatorOf(rule.operator).value || `${rule.value ?? ''}`.trim() !== '')

/** One rule as the body of an expression, without the braces. */
export function ruleExpression(rule) {
  const subject = rule.field.count ? `length(${rule.field.ref} ?? '')` : rule.field.ref
  const value = literalText(`${rule.value ?? ''}`)

  switch (rule.operator) {
    case 'contains': return `contains(${rule.field.ref} ?? '', ${value})`
    case 'notContains': return `!contains(${rule.field.ref} ?? '', ${value})`
    case 'startsWith': return `startsWith(toString(${rule.field.ref} ?? ''), ${value})`
    case 'endsWith': return `endsWith(toString(${rule.field.ref} ?? ''), ${value})`
    case 'empty': return `length(${rule.field.ref} ?? '') == 0`
    case 'notEmpty': return `length(${rule.field.ref} ?? '') > 0`
    case 'isTrue': return `${rule.field.ref} == true`
    case 'isFalse': return `${rule.field.ref} != true`
    default: return `${subject} ${COMPARE[rule.operator] ?? '=='} ${value}`
  }
}

/** The expression of the rules: all of them (`and`) or any of them (`or`). Empty when no rule is complete. */
export function rulesExpression({ join = 'and', items = [] } = {}) {
  const parts = items.filter(isComplete).map(ruleExpression)

  if (parts.length === 0) return ''

  return `{{ ${parts.join(join === 'or' ? ' || ' : ' && ')} }}`
}

/** Whether the step's expression is still the one its rules make: if the user edited it by hand, it is not. */
export function rulesMatch(config) {
  const rules = config?.rules

  if (!rules || !Array.isArray(rules.items)) return false

  return (config.expression ?? '').trim() === rulesExpression(rules)
}

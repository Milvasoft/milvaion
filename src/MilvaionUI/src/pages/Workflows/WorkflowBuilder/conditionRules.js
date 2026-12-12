import { literalText, textLiteral } from './expressions'

/**
 * Conditions made of rules, for users who do not write expressions: "the rows of Read file, count, is greater than 3".
 * The rules are kept in the step's config beside the expression they make (`config.rules`), so the builder can show
 * them again; the engine reads only the expression. No React in here.
 *
 * A rule is `{ field: { ref, label, count, status, type }, operator, value }`: `ref` is what the expression reads
 * (`steps.read_file.result.rows`), `count` compares the number of items or characters instead of the value and `type`,
 * when known, is the JSON type of the field (`string`, `number`, `integer`, `boolean`, `array`, `object`).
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

const NUMERIC_TYPES = ['number', 'integer']

/** A number as the expression reads it. One with a leading zero is a code (01234) and stays text. */
const isPlainNumber = (text) => /^-?(0|[1-9]\d*)(\.\d+)?$/.test(text)

/** Whether the field holds a number: a count, or a field described as one. */
const isNumericField = (field) => !!field?.count || NUMERIC_TYPES.includes(field?.type)

/**
 * Why a rule cannot work as it is written; null when it can. A field that holds a number can only be compared with a
 * number: `'abc'` would fail when the condition runs.
 */
export function ruleProblem(rule) {
  const text = `${rule?.value ?? ''}`.trim()

  if (!rule?.field?.ref || !operatorOf(rule.operator).value || text === '') return null
  if (['contains', 'notContains', 'startsWith', 'endsWith'].includes(rule.operator)) return null
  if (isNumericField(rule.field) && !isPlainNumber(text)) return 'numberExpected'

  return null
}

/**
 * The value of an equality: a number, true, false or null plainly when the field can hold one, the rest quoted. A field
 * known to be text (or a status) always gets text, so `5` finds the text "5".
 */
function equalityValue(field, value) {
  if (field.status || field.type === 'string') return textLiteral(value)
  if (isNumericField(field)) return isPlainNumber(value.trim()) ? value.trim() : textLiteral(value)

  return literalText(value)
}

/**
 * Whether the field is empty: null, empty text, an empty list or an empty object. `length` fails on a number or on true
 * and false, so a field of unknown type is read as text: those are never empty.
 */
function emptyCheck(field, empty) {
  if (['array', 'object', 'string'].includes(field.type)) return `length(${field.ref} ?? '') ${empty ? '==' : '>'} 0`
  if (NUMERIC_TYPES.includes(field.type) || field.type === 'boolean') return `${field.ref} ${empty ? '==' : '!='} null`

  const text = `toString(${field.ref})`
  const check = `(${text} == '' || ${text} == '[]' || ${text} == '{}')`

  return empty ? check : `!${check}`
}

/** One rule as the body of an expression, without the braces. */
export function ruleExpression(rule) {
  const field = rule.field
  const subject = field.count ? `length(${field.ref} ?? '')` : field.ref
  const raw = `${rule.value ?? ''}`
  // The text operators read the field as text, so a number can be searched too, and look for the value as typed.
  const asText = `toString(${field.ref} ?? '')`
  const text = textLiteral(raw)
  // A list is searched for an item equal to the value; anything else for the text.
  const contains = field.type === 'array' ? `contains(${field.ref} ?? '', ${literalText(raw)})` : `contains(${asText}, ${text})`

  switch (rule.operator) {
    case 'contains': return contains
    case 'notContains': return `!${contains}`
    case 'startsWith': return `startsWith(${asText}, ${text})`
    case 'endsWith': return `endsWith(${asText}, ${text})`
    case 'empty': return emptyCheck(field, true)
    case 'notEmpty': return emptyCheck(field, false)
    case 'isTrue': return `${field.ref} == true`
    case 'isFalse': return `${field.ref} != true`
    case 'eq':
    case 'neq': return `${subject} ${COMPARE[rule.operator]} ${equalityValue(field, raw)}`
    // Greater or less than a number; any other value is compared as text, as ISO dates sort. A number field compared
    // with text is a problem (ruleProblem).
    default: return `${subject} ${COMPARE[rule.operator] ?? '=='} ${isPlainNumber(raw.trim()) ? raw.trim() : text}`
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

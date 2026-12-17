/**
 * Transform nodes: they map what earlier steps returned to a new result inside the engine, with a
 * JSONata expression or a Filter, Map or Aggregate that the server makes into one. The document
 * they read is what other expressions read: `input`, `run` and `steps.<key>.result`. No React in
 * here; the server checks the expression itself and runs the preview.
 */

export const TRANSFORM_NODE_TYPE = 20

export const TRANSFORM_MODES = ['jsonata', 'filter', 'map', 'aggregate']

export const FILTER_OPERATORS = ['eq', 'ne', 'gt', 'gte', 'lt', 'lte', 'contains', 'startsWith', 'exists', 'notExists']

/** Operators that compare with no value. */
export const VALUELESS_OPERATORS = ['exists', 'notExists']

export const AGGREGATE_FUNCTIONS = ['count', 'sum', 'avg', 'min', 'max', 'first', 'last', 'list', 'distinct']

/** Longest expression, as the API allows. */
export const MAX_EXPRESSION_LENGTH = 16 * 1024

/** Most conditions, fields or aggregations of a simple mode. */
export const MAX_ITEMS = 50

/** The configuration a new Transform starts with. */
export const defaultTransformConfig = () => ({ mode: 'jsonata', expression: '' })

/** The mode of a configuration; JSONata when it names none. */
export const modeOf = (config) => (TRANSFORM_MODES.includes(config?.mode) ? config.mode : 'jsonata')

/** What a mode starts with when the user switches to it. The source is kept. */
export function switchMode(config, mode) {
  const source = typeof config?.source === 'string' ? config.source : ''

  switch (mode) {
    case 'filter': return { mode, source, match: 'all', conditions: [{ field: '', operator: 'eq', value: '' }] }
    case 'map': return { mode, source, fields: [{ name: '', path: '' }] }
    case 'aggregate': return { mode, source, groupBy: '', aggregations: [{ name: 'count', function: 'count', field: '' }] }
    default: return { mode: 'jsonata', expression: typeof config?.expression === 'string' ? config.expression : '' }
  }
}

const text = (value) => (typeof value === 'string' ? value.trim() : '')

/** A dotted path such as steps.load.result.items: names separated by dots, without backticks. */
export const isPath = (value) => {
  const path = text(value)

  return path !== '' && path.split('.').every(segment => segment.length > 0 && !segment.includes('`'))
}

/**
 * What is wrong with a configuration, as `{ key, values }` naming a problem of the `transform`
 * namespace, or null. The server makes the same checks and parses the expression.
 */
export function transformProblem(config) {
  const mode = modeOf(config)
  const problem = (key, values = {}) => ({ key, values })

  if (config?.mode != null && !TRANSFORM_MODES.includes(config.mode)) return problem('mode')

  if (mode === 'jsonata') {
    const expression = text(config?.expression)

    if (!expression) return problem('expression')
    if (expression.length > MAX_EXPRESSION_LENGTH) return problem('expressionLength', { max: MAX_EXPRESSION_LENGTH })

    return null
  }

  if (config.source != null && text(config.source) !== '' && text(config.source) !== '$' && !isPath(config.source)) return problem('source')

  const list = mode === 'filter' ? config.conditions : mode === 'map' ? config.fields : config.aggregations

  if (!Array.isArray(list) || list.length === 0) return problem(`${mode}Empty`)
  if (list.length > MAX_ITEMS) return problem('tooMany', { max: MAX_ITEMS })

  const names = new Set()

  // Aggregate puts the group in a column named after the last segment of groupBy; the server
  // rejects an aggregation with the same name.
  const groupName = mode === 'aggregate' && isPath(config.groupBy) ? text(config.groupBy).split('.').at(-1) : null

  for (const [i, item] of list.entries()) {
    const n = i + 1

    if (mode === 'filter') {
      if (!isPath(item?.field)) return problem('conditionField', { n })
      if (item.operator != null && !FILTER_OPERATORS.includes(item.operator)) return problem('conditionOperator', { n })
      continue
    }

    const name = text(item?.name)

    if (!name) return problem('name', { n })
    if (names.has(name)) return problem('nameTaken', { field: name })
    if (name === groupName) return problem('groupByTaken', { field: name })

    names.add(name)

    if (mode === 'map' && !isPath(item.path)) return problem('mapPath', { n })

    if (mode === 'aggregate') {
      const fn = item.function ?? 'count'

      if (!AGGREGATE_FUNCTIONS.includes(fn)) return problem('aggregateFunction', { n })
      if (fn !== 'count' && !isPath(item.field)) return problem('aggregateField', { n, fn })
      if (item.field != null && text(item.field) !== '' && !isPath(item.field)) return problem('aggregateField', { n, fn })
    }
  }

  if (mode === 'aggregate' && text(config.groupBy) !== '' && !isPath(config.groupBy)) return problem('groupBy')

  return null
}

/**
 * The document a Transform reads, made from the preview context of the step panel (the last run):
 * the run input, the run, and the results of the steps before it.
 */
export function sampleDocument(context) {
  if (!context) return { input: {}, steps: {} }

  const document = { ...context }

  // The keys of steps that did not run: the panel's own note, not data.
  delete document.missing

  return document
}

/** A short text of what a Transform does, for its card. */
export function transformSummary(config) {
  const mode = modeOf(config)

  if (mode === 'jsonata') return text(config?.expression).split('\n')[0]

  const source = text(config?.source) || '$'
  const count = (mode === 'filter' ? config.conditions : mode === 'map' ? config.fields : config.aggregations)?.length ?? 0

  return `${mode} · ${source} · ${count}`
}

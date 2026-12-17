/**
 * KV nodes: they read, set, calculate with (increment, decrement, multiply, divide) or delete a value of the project's key/value store inside
 * the engine, without a worker. The result is `{ exists, namespace, key, value, version }`, so a
 * later step reads `steps.<key>.result.value`. Expressions elsewhere read a value with
 * `kv('key')` or `kv('key', 'namespace')`. No React in here; the server makes the same checks.
 */

export const KV_NODE_TYPE = 30

export const KV_OPERATIONS = ['get', 'set', 'increment', 'decrement', 'multiply', 'divide', 'delete']

/** Operations that change a number by an amount (`by`). */
export const KV_ARITHMETIC = ['increment', 'decrement', 'multiply', 'divide']

/** Whether an operation changes a number by an amount. */
export const isArithmetic = (operation) => KV_ARITHMETIC.includes(operation)

const KEY_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._:/@-]{0,199}$/
const NAMESPACE_PATTERN = /^[a-z0-9][a-z0-9._-]{0,99}$/

/** Longest time to live, as the API allows: ten years. */
export const MAX_TTL_SECONDS = 10 * 366 * 24 * 3600

/** The configuration a new KV node starts with. */
export const defaultKvConfig = () => ({ operation: 'get', namespace: '', key: '' })

const text = (value) => (typeof value === 'string' ? value.trim() : '')
const hasTemplate = (value) => typeof value === 'string' && value.includes('{{')

/** The operation of a configuration; get when it names none. */
export const operationOf = (config) => (KV_OPERATIONS.includes(config?.operation) ? config.operation : 'get')

/** A copy of the configuration for another operation; fields the operation does not use are dropped. */
export function switchOperation(config, operation) {
  const base = { operation, namespace: config?.namespace ?? '', key: config?.key ?? '' }

  switch (operation) {
    case 'set': return { ...base, value: config?.value ?? '', ...(config?.ttlSeconds != null ? { ttlSeconds: config.ttlSeconds } : {}) }
    case 'increment':
    case 'decrement':
    case 'multiply':
    case 'divide':
      return { ...base, by: config?.by ?? (operation === 'multiply' || operation === 'divide' ? 2 : 1), ...(config?.ttlSeconds != null ? { ttlSeconds: config.ttlSeconds } : {}) }
    case 'delete': return base
    default: return base
  }
}

const isNumberOrTemplate = (value, min, max) => {
  if (value == null || value === '') return true
  if (hasTemplate(value)) return true

  const number = Number(value)

  return Number.isFinite(number) && number >= min && number <= max
}

/**
 * What is wrong with a configuration, as `{ key, values }` naming a problem of the `kv`
 * namespace (`node.problems.<key>`), or null.
 */
export function kvProblem(config) {
  const problem = (key, values = {}) => ({ key, values })

  if (config?.operation != null && !KV_OPERATIONS.includes(config.operation)) return problem('operation')

  const key = text(config?.key)

  if (!key) return problem('key')
  if (!hasTemplate(key) && !KEY_PATTERN.test(key)) return problem('keyFormat')

  const namespace = text(config?.namespace)

  if (namespace && !hasTemplate(namespace) && !NAMESPACE_PATTERN.test(namespace)) return problem('namespace')

  const operation = operationOf(config)

  if (operation === 'set' && (config.value === undefined || config.value === '')) return problem('value')
  if (!isNumberOrTemplate(config.ttlSeconds, 0, MAX_TTL_SECONDS)) return problem('ttl')
  if (!isNumberOrTemplate(config.expectedVersion, 0, Number.MAX_SAFE_INTEGER)) return problem('version')
  if (!isNumberOrTemplate(config.by, -1e12, 1e12)) return problem('by')
  if (operation === 'divide' && !hasTemplate(config.by) && config.by !== '' && config.by != null && Number(config.by) === 0) return problem('divideByZero')

  return null
}

/** One line for the card of the node: `set orders/last-id`. */
export function kvSummary(config) {
  const key = text(config?.key)

  if (!key) return null

  const namespace = text(config?.namespace)

  return `${operationOf(config)} ${namespace && namespace !== 'default' ? `${namespace}/` : ''}${key}`
}

/** The expression that reads a key elsewhere in the workflow. */
export function kvExpression(key, namespace) {
  const quote = (s) => `'${String(s).replace(/\\/g, '\\\\').replace(/'/g, "\\'")}'`
  const ns = text(namespace)

  return ns && ns !== 'default' ? `{{ kv(${quote(text(key))}, ${quote(ns)}) }}` : `{{ kv(${quote(text(key))}) }}`
}

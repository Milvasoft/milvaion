/**
 * A field of an upstream step's result, as it is dragged from the input column, and the forms
 * it takes where it is dropped. Text only: nothing here evaluates an expression.
 *
 * A path is a list of property names (strings), array indexes (numbers) and `ALL` for every
 * element of an array.
 */

// An object rather than a string, so it cannot be mistaken for a property of that name.
export const ALL = { all: true }

const isAll = (segment) => segment !== null && typeof segment === 'object'

const FIELD_TYPE = 'application/x-milvaion-field'

export function startFieldDrag(event, field) {
  event.dataTransfer.setData(FIELD_TYPE, JSON.stringify(field))
  event.dataTransfer.effectAllowed = 'copy'
}

const isFieldDrag = (event) => event.dataTransfer.types.includes(FIELD_TYPE)

/** For `onDragOver`: says that a field may be dropped here. */
export function allowFieldDrop(event) {
  if (!isFieldDrag(event)) return

  event.preventDefault()
  event.dataTransfer.dropEffect = 'copy'
}

/** The dropped `{ stepId, path }`, or null when something else was dropped. */
export function readFieldDrop(event) {
  if (!isFieldDrag(event)) return null

  event.preventDefault()
  event.stopPropagation()

  try {
    return JSON.parse(event.dataTransfer.getData(FIELD_TYPE))
  } catch {
    return null
  }
}

/** Where in a text area something was dropped, or its caret when the browser does not say. */
export function dropPosition(event) {
  const area = event.currentTarget
  const at = document.caretPositionFromPoint?.(event.clientX, event.clientY)

  return at?.offsetNode === area ? at.offset : area.selectionStart ?? area.value.length
}

/* ── Expressions ─────────────────────────────────────────────────────────── */

/**
 * The name each step has in expressions. The definition will carry it as `key`; until it does,
 * it is derived from the step name.
 */
export function stepKeys(steps) {
  const keys = new Map()
  const used = new Set(steps.map(s => s.key).filter(Boolean))

  for (const step of steps) {
    if (step.key) {
      keys.set(step.tempId, step.key)
      continue
    }

    let base = (step.stepName || 'step').toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 40)

    if (!/^[a-z]/.test(base)) base = `step_${base}`.replace(/_+$/, '')

    let key = base

    for (let n = 2; used.has(key); n++) key = `${base}_${n}`

    used.add(key)
    keys.set(step.tempId, key)
  }

  return keys
}

function segmentText(segment) {
  if (isAll(segment)) return '[*]'
  if (typeof segment === 'number') return `[${segment}]`
  if (/^[A-Za-z_][A-Za-z0-9_]*$/.test(segment)) return `.${segment}`

  return `['${segment.replace(/\\/g, '\\\\').replace(/'/g, "\\'")}']`
}

export function fieldExpression(key, path) {
  return `{{ steps.${key}.result${path.map(segmentText).join('')} }}`
}

const SECRET = /\{\{\s*secret:[^{}\s"\\]+\s*\}\}/g

/** Is there an expression in the text? Secret references are not expressions. */
export const hasExpression = (text) => typeof text === 'string' && text.replace(SECRET, '').includes('{{')

/**
 * Puts an expression into JSON text. Inside a string it is written as it is; anywhere else it
 * becomes a string of its own. Into empty text it becomes the first field of an object.
 */
export function insertIntoJson(text, position, expression, path) {
  const escaped = JSON.stringify(expression).slice(1, -1)

  if (!text.trim()) {
    const name = [...path].reverse().find(s => typeof s === 'string') ?? 'value'

    return `{\n  ${JSON.stringify(name)}: "${escaped}"\n}`
  }

  let inString = false

  for (let i = 0; i < position; i++) {
    if (inString && text[i] === '\\') i++
    else if (text[i] === '"') inString = !inString
  }

  return text.slice(0, position) + (inString ? escaped : `"${escaped}"`) + text.slice(position)
}

/** Every string in a JSON value that holds an expression, with a readable path to it. */
export function expressionStrings(value, path = '') {
  if (typeof value === 'string') return hasExpression(value) ? [{ path: path || 'value', template: value }] : []
  if (value === null || typeof value !== 'object') return []

  return Object.entries(value).flatMap(([key, child]) =>
    expressionStrings(child, Array.isArray(value) ? `${path}[${key}]` : path ? `${path}.${key}` : key))
}

/* ── Mappings and conditions ─────────────────────────────────────────────── */

/**
 * The path as data mappings write it, or null when they cannot: they only know property names
 * separated by dots.
 */
export function mappingPath(path) {
  if (path.length === 0) return '*'
  if (path.some(s => typeof s !== 'string' || s.trim() === '' || s.includes('.') || s.startsWith('$'))) return null

  return path.join('.')
}

/** The path as a condition clause writes it, or null when it cannot. */
export function conditionField(path) {
  const text = mappingPath(path)

  return text === null || text === '*' || /[\s=!<>()'"&|]/.test(text) ? null : text
}

export const NOT_MAPPABLE = 'A data mapping can only read named properties. It cannot read inside a list.'
export const NOT_COMPARABLE = 'A condition can only check a named property. It cannot read a whole result or inside a list.'

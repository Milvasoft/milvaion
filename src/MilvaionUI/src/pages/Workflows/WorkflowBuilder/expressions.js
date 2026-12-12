/**
 * Expressions as text: building them from a dragged field, finding them and renaming the step
 * they read. Nothing here evaluates one; the API does.
 *
 * A path is a list of property names (strings), array indexes (numbers) and `ALL` for every
 * element of an array.
 */

// An object rather than a string, so it cannot be mistaken for a property of that name.
export const ALL = { all: true }

const isAll = (segment) => segment !== null && typeof segment === 'object'

/* ── Dragging ────────────────────────────────────────────────────────────── */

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

/** The dropped `{ key, path }`, or null when something else was dropped. */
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

/* ── Building ────────────────────────────────────────────────────────────── */

function segmentText(segment) {
  if (isAll(segment)) return '[*]'
  if (typeof segment === 'number') return `[${segment}]`
  if (/^[A-Za-z_][A-Za-z0-9_]*$/.test(segment)) return `.${segment}`

  return `['${segment.replace(/\\/g, '\\\\').replace(/'/g, "\\'")}']`
}

/**
 * What a field is read as inside an expression. `root` is the result, unless it says status or
 * error; `input` is the input of the run, which belongs to no step.
 */
export const fieldReference = ({ key, path = [], root = 'result' }) =>
  root === 'input' || root === 'item' ? `${root}${path.map(segmentText).join('')}`
    : root === 'index' ? 'index'
      : `steps.${key}.${root}${path.map(segmentText).join('')}`

export const fieldExpression = (field) => `{{ ${fieldReference(field)} }}`

/** The field without its step, as it is listed. */
export const fieldLabel = ({ path = [], root = 'result' }) => `${root}${path.map(segmentText).join('')}`

/** A name for the field, for a new entry of an input. */
export const fieldName = ({ path = [], root = 'result' }) =>
  [...path].reverse().find(s => typeof s === 'string') ?? (root === 'result' ? 'value' : root)

/** The end of the expression whose content starts at `start`: the index of its `}}`, or -1. */
function expressionEnd(text, start) {
  let quote = null

  for (let i = start; i < text.length; i++) {
    if (quote) {
      if (text[i] === '\\') i++
      else if (text[i] === quote) quote = null
    } else if (text[i] === "'" || text[i] === '"') {
      quote = text[i]
    } else if (text[i] === '}' && text[i + 1] === '}') {
      return i
    }
  }

  return -1
}

const SECRET = /^\{\{\s*secret:[^{}\s"\\]+\s*\}\}/

/** The expressions in a text as `{ start, end }` of their content. Secret references are not expressions. */
function findExpressions(text) {
  const found = []

  for (let open = text.indexOf('{{'); open !== -1; open = text.indexOf('{{', open)) {
    const secret = SECRET.exec(text.slice(open))

    if (secret) {
      open += secret[0].length
      continue
    }

    const end = expressionEnd(text, open + 2)

    if (end === -1) {
      found.push({ start: open + 2, end: text.length, open: true })
      break
    }

    found.push({ start: open + 2, end })
    open = end + 2
  }

  return found
}

/** Is there an expression in the text? */
export const hasExpression = (text) => typeof text === 'string' && findExpressions(text).length > 0

/** Is the text one whole expression and nothing else? Conditions must be. */
export function isSingleExpression(text) {
  const trimmed = (text ?? '').trim()
  const found = findExpressions(trimmed)

  return found.length === 1 && !found[0].open && found[0].start === 2 && found[0].end === trimmed.length - 2
    && trimmed.slice(found[0].start, found[0].end).trim() !== ''
}

/**
 * Puts a reference into a text: inside an expression it is added to it, anywhere else it becomes
 * an expression of its own.
 */
export function insertReference(text, position, field) {
  const reference = fieldReference(field)
  const inside = findExpressions(text).some(e => position >= e.start && position <= e.end)

  return text.slice(0, position) + (inside ? reference : `{{ ${reference} }}`) + text.slice(position)
}

/**
 * Puts a reference into JSON text. Inside a string it is added like in any text; anywhere else
 * it becomes a string of its own. Into empty text it becomes the first field of an object.
 */
export function insertIntoJson(text, position, field) {
  const reference = fieldReference(field)

  if (!text.trim()) return JSON.stringify({ [fieldName(field)]: `{{ ${reference} }}` }, null, 2)

  let stringStart = -1

  for (let i = 0; i < position; i++) {
    if (stringStart !== -1 && text[i] === '\\') i++
    else if (text[i] === '"') stringStart = stringStart === -1 ? i + 1 : -1
  }

  if (stringStart === -1) {
    const value = JSON.stringify(`{{ ${reference} }}`)
    const before = text.slice(0, position).trimEnd().slice(-1)
    const after = text.slice(position).trimStart()[0]

    // Where a value goes, it is the value.
    if (before === ':' || before === '[' || (before === ',' && !isKeyPosition(text, position))) return text.slice(0, position) + value + text.slice(position)

    // Where a key goes, or after a value of an object, it becomes a field of its own.
    if (before === '{' || before === ',' || ((after === '}' || after === ',') && isKeyPosition(text, position))) {
      const entry = `${JSON.stringify(uniqueFieldName(text, fieldName(field)))}: ${value}`
      // A key position needs a comma behind the new field when another one follows; after a value, one in front.
      const atKey = before === '{' || before === ','
      const followed = after !== undefined && after !== '}'

      return text.slice(0, position) + (atKey ? '' : ', ') + entry + (atKey && followed && after !== ',' ? ', ' : '') + text.slice(position)
    }

    return text.slice(0, position) + value + text.slice(position)
  }

  const inside = findExpressions(text.slice(stringStart, position)).some(e => e.open)
  const inserted = inside ? reference : `{{ ${reference} }}`

  return text.slice(0, position) + JSON.stringify(inserted).slice(1, -1) + text.slice(position)
}

/** Is a comma at `position` followed by an object key, not an array element? Looks at the nearest open bracket. */
function isKeyPosition(text, position) {
  let depth = 0
  let inString = false

  for (let i = position - 1; i >= 0; i--) {
    const ch = text[i]

    if (ch === '"' && text[i - 1] !== '\\') inString = !inString
    if (inString) continue
    if (ch === '}' || ch === ']') depth++
    else if (ch === '{' || ch === '[') {
      if (depth === 0) return ch === '{'
      depth--
    }
  }

  return false
}

/** A field name that the JSON text does not use yet. */
function uniqueFieldName(text, name) {
  let unique = name

  for (let n = 2; text.includes(`${JSON.stringify(unique)}:`) || text.includes(`${JSON.stringify(unique)} :`); n++) unique = `${name}_${n}`

  return unique
}

/** Every string in a JSON value that holds an expression, with a readable path to it. */
export function expressionStrings(value, path = '') {
  if (typeof value === 'string') return hasExpression(value) ? [{ path: path || 'value', template: value }] : []
  if (value === null || typeof value !== 'object') return []

  return Object.entries(value).flatMap(([key, child]) =>
    expressionStrings(child, Array.isArray(value) ? `${path}[${key}]` : path ? `${path}.${key}` : key))
}

/* ── Renaming ────────────────────────────────────────────────────────────── */

/** The text with the step `from` called `to` in every expression. Quoted text is left alone. */
export function renameStepInText(text, from, to) {
  let result = ''
  let copied = 0

  for (const { start, end } of findExpressions(text)) {
    result += text.slice(copied, start)
    copied = end

    let quote = null

    for (let i = start; i < end; i++) {
      const char = text[i]

      if (quote) {
        result += char

        if (char === '\\' && i + 1 < end) result += text[++i]
        else if (char === quote) quote = null

        continue
      }

      const match = /^steps\s*\.\s*([A-Za-z0-9_]+)/.exec(text.slice(i, end))

      if (match && !/[\w.]/.test(text[i - 1] ?? '')) {
        result += match[1] === from ? match[0].slice(0, -from.length) + to : match[0]
        i += match[0].length - 1
        continue
      }

      if (char === "'" || char === '"') quote = char

      result += char
    }
  }

  return result + text.slice(copied)
}

/** Does an expression in the text read the step? */
export const readsStep = (text, key) => renameStepInText(text, key, `${key}_`) !== text

/** The same for every string in a JSON value. The value itself comes back when nothing changed. */
export function renameStepInValue(value, from, to) {
  if (typeof value === 'string') return renameStepInText(value, from, to)
  if (value === null || typeof value !== 'object') return value

  const entries = Object.entries(value).map(([key, child]) => [key, renameStepInValue(child, from, to)])

  if (entries.every(([key, child]) => child === value[key])) return value

  return Array.isArray(value) ? entries.map(([, child]) => child) : Object.fromEntries(entries)
}

/** The same for JSON text. Text that is not JSON is treated as one text. */
export function renameStepInJson(text, from, to) {
  let value

  try {
    value = JSON.parse(text)
  } catch {
    return renameStepInText(text, from, to)
  }

  const renamed = renameStepInValue(value, from, to)

  // Formatting is the user's; it is only rewritten when something in it had to change.
  return renamed === value ? text : JSON.stringify(renamed, null, 2)
}

/* ── Comparisons ─────────────────────────────────────────────────────────── */

/** A value as quoted text in an expression, whatever it looks like. */
export const textLiteral = (value) => `'${value.replace(/\\/g, '\\\\').replace(/'/g, "\\'")}'`

/**
 * A value as it is written in an expression: numbers, true, false and null plainly, the rest quoted. A number with a
 * leading zero is a code (01234) and stays text.
 */
export function literalText(value) {
  const text = value.trim()

  if (text === 'true' || text === 'false' || text === 'null') return text
  if (/^-?(0|[1-9]\d*)(\.\d+)?$/.test(text)) return text

  return textLiteral(value)
}

/** One comparison of a step's status or of a field of its result. */
export function ruleText({ key, kind, field, operator, value }) {
  return kind === 'status'
    ? `steps.${key}.status ${operator} '${value}'`
    : `${fieldReference({ key, path: field.trim() ? field.trim().split('.') : [] })} ${operator} ${literalText(value)}`
}

/** The expression with a comparison joined to it. Brackets keep what was there together. */
export function appendRule(expression, rule, join) {
  if (!expression.trim()) return `{{ ${rule} }}`

  const content = expression.trim().slice(2, -2).trim()

  const needsBrackets = join === '&&' ? /\|\||\?/.test(content) : /\?/.test(content)

  return needsBrackets
    ? `{{ (${content}) ${join} ${rule} }}`
    : `{{ ${content} ${join} ${rule} }}`
}

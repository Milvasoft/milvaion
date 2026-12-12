/**
 * Knowledge nodes: inside the API, without a worker, they add a document to a knowledge base,
 * search a base by meaning or delete a document. A search returns `{ query, results, context }`,
 * where `context` is the text of every result joined, ready to go into a prompt. No React in
 * here; the server makes the same checks.
 */

export const KNOWLEDGE_NODE_TYPE = 50

export const KNOWLEDGE_OPERATIONS = ['add', 'search', 'delete']

/** Results a search returns by default, and at most. */
export const DEFAULT_TOP_K = 5
export const MAX_TOP_K = 50

/** Files a document can be made from, for the file chooser. */
export const KNOWLEDGE_FILE_ACCEPT = '.txt,.md,.csv,.tsv,.json,.html,.htm,.xlsx,.xlsm,.docx,.pdf'
export const KNOWLEDGE_FILE_MAX_MB = 20

/** The configuration a new node starts with: a search. */
export const defaultKnowledgeConfig = () => ({ operation: 'search', knowledgeBase: '', query: '', topK: DEFAULT_TOP_K })

const text = (value) => (typeof value === 'string' ? value.trim() : '')
const hasTemplate = (value) => typeof value === 'string' && value.includes('{{')

/** The operation as the API reads it: case and spaces ignored, so "Search" is a search. */
const normalizedOperation = (operation) => (typeof operation === 'string' ? operation.trim().toLowerCase() : null)

/** The operation of a configuration; search when it names none. */
export const knowledgeOperationOf = (config) => {
  const operation = normalizedOperation(config?.operation)

  return KNOWLEDGE_OPERATIONS.includes(operation) ? operation : 'search'
}

/**
 * The base named by a node or tool among the project's bases (`{ id, name }`): the API takes a
 * name, case ignored, or an id. Null when none fits.
 */
export function findKnowledgeBase(bases, value) {
  const wanted = text(value).toLowerCase()

  if (!wanted) return null

  return (bases ?? []).find(base => String(base?.id ?? '').toLowerCase() === wanted)
    ?? (bases ?? []).find(base => text(base?.name).toLowerCase() === wanted)
    ?? null
}

/** A copy of the configuration for another operation; the base stays, fields the operation does not use are dropped. */
export function switchKnowledgeOperation(config, operation) {
  const base = { operation, knowledgeBase: config?.knowledgeBase ?? '' }

  switch (operation) {
    case 'add': return { ...base, documentName: config?.documentName ?? '', text: '', replace: true }
    case 'delete': return { ...base, documentName: config?.documentName ?? '' }
    default: return { ...base, operation: 'search', query: config?.query ?? '', topK: config?.topK ?? DEFAULT_TOP_K }
  }
}

/** Where the content of an added document comes from: text, an uploaded file, or a file of an earlier step. */
export function knowledgeSourceOf(config) {
  if (config?.file != null && config.file !== '') return hasTemplate(config.file) || !/^milvaion:\/\//i.test(text(config.file)) ? 'expression' : 'upload'

  return config?.text != null ? 'text' : 'upload'
}

/** The configuration with another source; the content of the old one is dropped. */
export function switchKnowledgeSource(config, source) {
  const next = { ...config }

  delete next.text
  delete next.file

  return source === 'text' ? { ...next, text: '' } : { ...next, file: '' }
}

const inRange = (value, min, max, whole) => {
  if (value == null || value === '' || hasTemplate(value)) return true

  const number = Number(value)

  return Number.isFinite(number) && (!whole || Number.isInteger(number)) && number >= min && number <= max
}

/**
 * Everything wrong with a configuration, as `{ key, values }` naming problems of the `knowledge`
 * namespace (`node.problems.<key>`); empty when nothing.
 */
export function knowledgeProblems(config) {
  const problems = []
  const problem = (key, values = {}) => problems.push({ key, values })

  if (config?.operation != null && !KNOWLEDGE_OPERATIONS.includes(normalizedOperation(config.operation))) {
    problem('operation')
    return problems
  }

  if (!text(config?.knowledgeBase)) problem('knowledgeBase')

  const operation = knowledgeOperationOf(config)

  if (operation === 'add') {
    if (!text(config?.documentName)) problem('documentName')

    const hasText = text(config?.text) !== ''
    const hasFile = text(config?.file) !== ''

    if (!hasText && !hasFile) problem('content')
    else if (hasText && hasFile) problem('bothContents')
  } else if (operation === 'search') {
    if (!text(config?.query)) problem('query')
    if (!inRange(config?.topK, 1, MAX_TOP_K, true)) problem('topK', { max: MAX_TOP_K })
    if (!inRange(config?.minScore, 0, 1, false)) problem('minScore')
  } else if (!text(config?.documentName)) {
    problem('documentName')
  }

  return problems
}

/** The first problem of a configuration, or null. */
export const knowledgeProblem = (config) => knowledgeProblems(config)[0] ?? null

const short = (value, length = 40) => (value.length > length ? `${value.slice(0, length)}…` : value)

/** One line for the card of the node: `search manuals: {{ input.question }}`. */
export function knowledgeSummary(config) {
  const base = text(config?.knowledgeBase)

  if (!base) return null

  const operation = knowledgeOperationOf(config)
  const detail = operation === 'search' ? text(config?.query) : text(config?.documentName)

  return detail ? `${operation} ${base}: ${short(detail)}` : `${operation} ${base}`
}

/** The expression a later step reads the result with. */
export function knowledgeExpression(key, operation) {
  switch (operation) {
    case 'add': return `{{ steps.${key}.result.documentId }}`
    case 'delete': return `{{ steps.${key}.result.deleted }}`
    default: return `{{ steps.${key}.result.context }}`
  }
}

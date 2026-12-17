/**
 * Knowledge bases: the rules of the form, the document states and the files a base accepts. No
 * React in here; the server makes the same checks.
 */

/** Values of KnowledgeDocumentStatus on the API, as keys of their labels. */
export const DOCUMENT_STATUS = { 0: 'pending', 1: 'processing', 2: 'ready', 3: 'failed' }

/** The look of each state in a StatusCell. */
export const DOCUMENT_STATUS_STYLE = {
  pending: { tone: 'idle', icon: 'schedule' },
  processing: { tone: 'active', icon: 'progress_activity' },
  ready: { tone: 'success', icon: 'check_circle' },
  failed: { tone: 'danger', icon: 'error' },
}

/** The key of a document's state; pending when the API sends something unknown. */
export const documentStatusKey = (status) => DOCUMENT_STATUS[Number(status)] ?? (typeof status === 'string' && Object.values(DOCUMENT_STATUS).includes(status.toLowerCase()) ? status.toLowerCase() : 'pending')

/** Whether a document is still being chunked and embedded. */
export const isProcessing = (document) => ['pending', 'processing'].includes(documentStatusKey(document?.status))

/** Whether the list has to be asked again: some document is not finished yet. */
export const needsPolling = (documents) => Array.isArray(documents) && documents.some(isProcessing)

/** How often the documents are asked for while some are processing. */
export const POLL_INTERVAL_MS = 3000

/** Files a document can be made from, and their size limit. */
export const ACCEPTED_EXTENSIONS = ['.txt', '.md', '.csv', '.tsv', '.json', '.html', '.htm', '.xlsx', '.xlsm', '.docx', '.pdf']
export const ACCEPT = ACCEPTED_EXTENSIONS.join(',')
export const MAX_FILE_MB = 20

/** Embedding models offered as suggestions; any other name can be typed. */
export const EMBEDDING_MODELS = [
  { model: 'text-embedding-3-small', provider: 'OpenAI' },
  { model: 'text-embedding-3-large', provider: 'OpenAI' },
  { model: 'gemini-embedding-001', provider: 'Gemini' },
  { model: 'nomic-embed-text', provider: 'Ollama' },
]

export const DEFAULT_CHUNK_SIZE = 1000
export const DEFAULT_CHUNK_OVERLAP = 150
export const CHUNK_SIZE_RANGE = [200, 8000]
export const MAX_DIMENSIONS = 8192
export const DEFAULT_TOP_K = 5
export const MAX_TOP_K = 50

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$/

/** The form a new base starts with. Numbers are kept as text while they are edited. */
export const emptyKnowledgeBaseForm = () => ({
  name: '', description: '', connectionName: '', embeddingModel: '', dimensions: '',
  chunkSize: String(DEFAULT_CHUNK_SIZE), chunkOverlap: String(DEFAULT_CHUNK_OVERLAP),
})

/** The form of an existing base. */
export const knowledgeBaseForm = (base) => ({
  name: base?.name ?? '',
  description: base?.description ?? '',
  connectionName: base?.connectionName ?? '',
  embeddingModel: base?.embeddingModel ?? '',
  dimensions: base?.dimensions == null ? '' : String(base.dimensions),
  chunkSize: String(base?.chunkSize ?? DEFAULT_CHUNK_SIZE),
  chunkOverlap: String(base?.chunkOverlap ?? DEFAULT_CHUNK_OVERLAP),
})

const whole = (text) => {
  const value = String(text ?? '').trim()

  return /^\d+$/.test(value) ? Number(value) : NaN
}

/**
 * What is wrong with the form, as a key of `knowledge:validation`, or null. A new base needs a
 * name; the name of an existing one does not change.
 */
export function knowledgeBaseFormProblem(form, { isNew = true } = {}) {
  if (isNew && !NAME_PATTERN.test((form?.name ?? '').trim())) return 'name'
  if (!(form?.connectionName ?? '').trim()) return 'connection'
  if (!(form?.embeddingModel ?? '').trim()) return 'embeddingModel'

  const dimensions = String(form?.dimensions ?? '').trim()

  if (dimensions) {
    const value = whole(dimensions)

    if (!(value >= 16 && value <= MAX_DIMENSIONS)) return 'dimensions'
  }

  const chunkSize = whole(form?.chunkSize)

  if (!(chunkSize >= CHUNK_SIZE_RANGE[0] && chunkSize <= CHUNK_SIZE_RANGE[1])) return 'chunkSize'

  const overlap = whole(form?.chunkOverlap)

  if (!(overlap >= 0 && overlap <= Math.floor(chunkSize / 2))) return 'chunkOverlap'

  return null
}

/** The body the API takes, from a form that passed the checks. */
export function knowledgeBasePayload(form) {
  const dimensions = String(form.dimensions ?? '').trim()

  return {
    name: form.name.trim(),
    description: form.description?.trim() || null,
    connectionName: form.connectionName.trim(),
    embeddingModel: form.embeddingModel.trim(),
    dimensions: dimensions ? Number(dimensions) : null,
    chunkSize: Number(form.chunkSize),
    chunkOverlap: Number(form.chunkOverlap),
  }
}

/** A document name made from a file name: the name without its folder. */
export const documentNameFromFile = (fileName) => String(fileName ?? '').split(/[\\/]/).pop().trim()

/** A score from 0 to 1 as a percentage text: 0.8234 → "82%". */
export const scoreText = (score) => `${Math.round(Math.min(1, Math.max(0, Number(score) || 0)) * 100)}%`

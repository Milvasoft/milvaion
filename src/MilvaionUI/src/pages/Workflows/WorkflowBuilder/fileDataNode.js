/**
 * File data nodes: inside the engine, without a worker, they read a CSV, Excel or JSON file into
 * rows (`steps.<key>.result.rows`) or write rows to a new file (`steps.<key>.result.ref`). A file
 * is a file ref (`milvaion://...`), such as an upload or what another step wrote, or for a read
 * the content itself, such as the body an HTTP step returned. No React in here; the server makes
 * the same checks.
 */

export const FILE_DATA_NODE_TYPE = 40

export const FILE_OPERATIONS = ['read', 'write']
export const READ_FORMATS = ['auto', 'csv', 'xlsx', 'json']
export const WRITE_FORMATS = ['csv', 'xlsx', 'json']

/** Rows a read returns by default, and at most. */
export const DEFAULT_MAX_ROWS = 1000
export const MAX_READ_ROWS = 10000

/** The configuration a read starts with. */
export const defaultReadConfig = () => ({ operation: 'read', file: '', format: 'auto', hasHeader: true })

/** The configuration a write starts with. */
export const defaultWriteConfig = () => ({ operation: 'write', rows: '', format: 'xlsx', fileName: 'export.xlsx' })

/** The configuration a new node of the type starts with: a read. */
export const defaultFileDataConfig = defaultReadConfig

const text = (value) => (typeof value === 'string' ? value.trim() : '')
const hasTemplate = (value) => typeof value === 'string' && value.includes('{{')

/** The operation of a configuration; read when it names none. */
export const fileOperationOf = (config) => (config?.operation === 'write' ? 'write' : 'read')

/** A copy of the configuration for the other operation; the settings of the old one are dropped. */
export function switchFileOperation(config, operation) {
  return operation === 'write' ? defaultWriteConfig() : { ...defaultReadConfig(), ...(config?.file ? { file: config.file } : {}) }
}

/** A delimiter setting is one character, or tab. */
export const isDelimiter = (value) => value == null || value === '' || hasTemplate(value) || value === '\t' || /^tab$/i.test(value) || value === '\\t' || (value.length === 1 && !'"\r\n'.includes(value))

const inRange = (value, min, max) => {
  if (value == null || value === '' || hasTemplate(value)) return true

  const number = Number(value)

  return Number.isInteger(number) && number >= min && number <= max
}

/**
 * What is wrong with a configuration, as `{ key, values }` naming a problem of the `fileData`
 * namespace (`problems.<key>`), or null.
 */
export function fileDataProblem(config) {
  const problem = (key, values = {}) => ({ key, values })

  if (config?.operation != null && !FILE_OPERATIONS.includes(config.operation)) return problem('operation')

  const operation = fileOperationOf(config)
  const format = text(config?.format)

  if (operation === 'read') {
    if (!text(config?.file)) return problem('file')
    if (format && !hasTemplate(format) && !READ_FORMATS.includes(format)) return problem('format')
    if (!inRange(config?.maxRows, 1, MAX_READ_ROWS)) return problem('maxRows', { max: MAX_READ_ROWS })
    if (!inRange(config?.skipRows, 0, 1000000)) return problem('skipRows')
  } else {
    if (config?.rows == null || (typeof config.rows === 'string' && !config.rows.trim())) return problem('rows')
    if (format && !hasTemplate(format) && !WRITE_FORMATS.includes(format)) return problem('format')
  }

  if (!isDelimiter(config?.delimiter)) return problem('delimiter')

  return null
}

/** One line for the card of the node: `read {{ steps.download.result.ref }}` or `write report.xlsx`. */
export function fileDataSummary(config) {
  if (fileOperationOf(config) === 'write') {
    const name = text(config?.fileName) || `export.${text(config?.format) || 'csv'}`

    return config?.rows ? `write ${name}` : null
  }

  const file = text(config?.file)

  if (!file) return null

  // A ref shows its file name, which is what people recognise.
  const ref = /^milvaion:\/\/[^/]+\/[^/]+\/[^/]+\/(.+)$/i.exec(file)

  return `read ${ref ? decodeURIComponent(ref[1]) : file.length > 40 ? `${file.slice(0, 40)}…` : file}`
}

/** The expression a later step reads the result with. */
export const fileDataExpression = (key, operation) => (operation === 'write' ? `{{ steps.${key}.result.ref }}` : `{{ steps.${key}.result.rows }}`)

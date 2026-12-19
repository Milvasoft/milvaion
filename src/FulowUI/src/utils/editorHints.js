/**
 * Editor hints in job data schemas.
 *
 * A worker marks a job data property with `[CodeEditor("sql", Dialect = "postgresql")]` and the SDK writes
 * `"x-fulow-editor": { "kind": "sql", "dialect": "postgresql" }` into that property's JSON schema. These helpers read
 * the hint back so the job form can show a code editor for the field.
 */

export const EDITOR_HINT_KEYWORD = 'x-fulow-editor'

/** Editor kinds the dashboard has a language for. Anything else is edited as plain text. */
export const EDITOR_KINDS = [
  'sql', 'json', 'yaml', 'xml', 'toml', 'ini', 'markdown', 'html', 'css',
  'javascript', 'typescript', 'python', 'shell', 'powershell', 'csharp', 'java', 'go', 'dockerfile',
  'rust', 'ruby', 'php', 'perl', 'lua', 'r', 'julia', 'elixir', 'groovy', 'text',
]

// Names a worker gives a script language, by the editor kind that colours it.
const LANGUAGE_KINDS = {
  python: 'python', py: 'python', python3: 'python',
  node: 'javascript', nodejs: 'javascript', javascript: 'javascript', js: 'javascript', deno: 'typescript', bun: 'typescript',
  typescript: 'typescript', ts: 'typescript',
  powershell: 'powershell', pwsh: 'powershell',
  bash: 'shell', sh: 'shell', shell: 'shell', zsh: 'shell',
  csharp: 'csharp', 'c#': 'csharp', cs: 'csharp', dotnet: 'csharp',
  java: 'java', go: 'go', golang: 'go', sql: 'sql',
  rust: 'rust', ruby: 'ruby', php: 'php', perl: 'perl', lua: 'lua', r: 'r', julia: 'julia', elixir: 'elixir', groovy: 'groovy',
  nushell: 'shell', nu: 'shell', ansible: 'yaml',
}

// Names people know a script language by, where the worker's own name for it says less.
const LANGUAGE_LABELS = {
  Node: 'JavaScript (Node.js)', TypeScript: 'TypeScript (Bun)', Deno: 'TypeScript (Deno)', CSharp: 'C#', Php: 'PHP', Sh: 'Shell (sh)',
}

/** The name a script language is shown with. */
export const languageLabel = (language) => LANGUAGE_LABELS[language] ?? language

/** The editor kind of a language name such as `CSharp` or `Node`, or null when it names none. */
export function kindOfLanguage(language) {
  if (typeof language !== 'string') return null

  return LANGUAGE_KINDS[language.trim().toLowerCase()] ?? null
}

/**
 * The editor kind a field is shown with. A hint the worker marks selectable follows the `language` field of the same
 * job data, so a script set to CSharp is coloured as C#; otherwise, and when that names no language, the hint's own.
 * @param {{ kind: string, selectable: boolean } | null} hint normalised hint
 * @param {object} data the job data the field is in
 */
export function editorKindIn(hint, data) {
  if (!hint) return null
  if (!hint.selectable || !data || typeof data !== 'object') return hint.kind

  const key = Object.keys(data).find(k => k.toLowerCase() === 'language')

  return (key && kindOfLanguage(data[key])) || hint.kind
}

/**
 * Normalises a hint to `{ kind, dialect, selectable }`. Accepts the object form and a bare string (`"sql"`), lower-cases both parts and
 * maps unknown kinds to `text`. Returns null when there is no hint.
 */
export function normalizeEditorHint(hint) {
  if (!hint)
    return null

  const raw = typeof hint === 'string' ? { kind: hint } : hint

  if (typeof raw !== 'object')
    return null

  const kind = String(raw.kind ?? '').trim().toLowerCase()
  const dialect = raw.dialect ? String(raw.dialect).trim().toLowerCase() : ''

  return {
    kind: EDITOR_KINDS.includes(kind) ? kind : 'text',
    dialect,
    // The worker lets the user pick the language, e.g. a script whose language depends on the command it is fed to.
    selectable: raw.selectable === true,
  }
}

/**
 * Lists the top-level string properties of a job data schema that carry an editor hint, in schema order.
 * @param {string|object} schema JSON schema, as text or parsed
 * @returns {{ name: string, hint: { kind: string, dialect: string, selectable: boolean }, description?: string, required: boolean }[]}
 */
export function getEditorFields(schema) {
  let parsed = schema

  if (typeof schema === 'string') {
    try {
      parsed = JSON.parse(schema)
    } catch {
      return []
    }
  }

  const properties = parsed?.properties

  if (!properties || typeof properties !== 'object')
    return []

  const required = Array.isArray(parsed.required) ? parsed.required : []

  return Object.entries(properties)
    .filter(([, prop]) => prop && prop[EDITOR_HINT_KEYWORD] && (prop.type === undefined || prop.type === 'string'))
    .map(([name, prop]) => ({
      name,
      hint: normalizeEditorHint(prop[EDITOR_HINT_KEYWORD]),
      description: prop.description,
      required: required.includes(name) || prop.required === true,
    }))
}

/**
 * Finds the key a job data object uses for a schema property. The schema is camelCase; job data written by hand may use
 * another casing, and the existing key is the one to update.
 */
export function findDataKey(data, name) {
  if (!data || typeof data !== 'object')
    return name

  return Object.keys(data).find(k => k.toLowerCase() === name.toLowerCase()) ?? name
}

/**
 * Parses job data JSON into a plain object, or null when it is not a JSON object.
 */
export function parseJobDataObject(value) {
  try {
    const parsed = JSON.parse(value || '{}')

    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : null
  } catch {
    return null
  }
}

/**
 * Writes one field into job data JSON and returns the new JSON text (2-space indented, like the rest of the form).
 * Returns null when the job data is not a JSON object or nothing would change.
 */
export function setJobDataField(value, name, text) {
  const data = parseJobDataObject(value)

  if (!data)
    return null

  const key = findDataKey(data, name)
  const exists = Object.prototype.hasOwnProperty.call(data, key)

  if ((!exists && text === '') || (exists && data[key] === text))
    return null

  return JSON.stringify({ ...data, [key]: text }, null, 2)
}

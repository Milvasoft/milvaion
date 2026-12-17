/*
 * Pure helpers of the worker forms (SQL, command, e-mail, AI prompt). No React here, so they can be tested on their own.
 */

/** The allowed values of a property from the worker's configuration (connection names, commands...); [] means free text. */
export function enumOf(schema, name) {
  const props = schema?.properties ?? {}
  const lower = String(name).toLowerCase()
  const key = Object.keys(props).find(k => k.toLowerCase() === lower)
  const list = key ? props[key]?.enum : undefined

  return Array.isArray(list) ? list.filter(v => v !== null && v !== undefined && v !== '').map(String) : []
}

/**
 * The option a stored enum value stands for. Job data written by hand may use another casing ("storedprocedure") or the
 * enum's number (1); both are matched to the option name. Anything else comes back as it is.
 */
export function matchOption(value, options, fallback) {
  if (value === undefined || value === null || value === '') return fallback
  if (typeof value === 'number' && Number.isInteger(value) && value >= 0 && value < options.length) return options[value]

  const lower = String(value).toLowerCase()

  return options.find(o => o.toLowerCase() === lower) ?? value
}

/** Names of the `@name` / `:name` parameters a SQL text uses, in order of first use, ignoring strings and comments. */
export function sqlPlaceholders(sql) {
  const text = String(sql ?? '')
  const found = []
  const seen = new Set()
  const isWord = (c) => !!c && /[A-Za-z0-9_$#@]/.test(c)
  let i = 0

  const skipUntil = (end, from) => {
    const at = text.indexOf(end, from)
    return at === -1 ? text.length : at + end.length
  }

  while (i < text.length) {
    const c = text[i]
    const next = text[i + 1]

    if (c === '-' && next === '-') { i = skipUntil('\n', i + 2); continue }
    if (c === '/' && next === '*') { i = skipUntil('*/', i + 2); continue }
    if (c === '\'' || c === '"' || c === '`') {
      // Quoted text or identifier; a doubled quote is an escaped one.
      let j = i + 1
      while (j < text.length) {
        if (text[j] === c) {
          if (text[j + 1] === c) { j += 2; continue }
          break
        }
        j++
      }
      i = j + 1
      continue
    }
    if (c === '[') { i = skipUntil(']', i + 1); continue }
    if (c === '$') {
      // PostgreSQL dollar quoting: $$ ... $$ or $tag$ ... $tag$
      const tag = /^\$[A-Za-z_]*\$/.exec(text.slice(i))
      if (tag) { i = skipUntil(tag[0], i + tag[0].length); continue }
    }

    if ((c === '@' || c === ':') && /[A-Za-z_]/.test(next ?? '') && !isWord(text[i - 1]) && text[i - 1] !== ':') {
      const name = /^[A-Za-z_][A-Za-z0-9_]*/.exec(text.slice(i + 1))[0]
      const key = name.toLowerCase()
      if (!seen.has(key)) {
        seen.add(key)
        found.push(name)
      }
      i += 1 + name.length
      continue
    }

    i++
  }

  return found
}

const PROMPT_PLACEHOLDER = /\{\{\s*([A-Za-z0-9_.-]+)\s*\}\}/g

/** Names of the `{{name}}` placeholders in prompt texts, in order of first use. `{{secret:x}}` references are not variables. */
export function promptPlaceholders(...texts) {
  const found = []
  const seen = new Set()

  for (const text of texts) {
    for (const match of String(text ?? '').matchAll(PROMPT_PLACEHOLDER)) {
      const key = match[1].toLowerCase()
      if (!seen.has(key)) {
        seen.add(key)
        found.push(match[1])
      }
    }
  }

  return found
}

/**
 * Compares the placeholders a text uses with the keys of its value object (case-insensitive, as the workers match them).
 * missing: used but without a value; unused: a value nothing uses.
 */
export function comparePlaceholders(used, values) {
  const keys = Object.keys(values ?? {})
  const has = new Set(keys.map(k => k.toLowerCase()))
  const needs = new Set(used.map(u => u.toLowerCase()))

  return {
    missing: used.filter(u => !has.has(u.toLowerCase())),
    unused: keys.filter(k => !needs.has(k.toLowerCase())),
  }
}

/** Adds empty entries for names, keeping what is there. */
export function withKeys(values, names) {
  const out = { ...(values ?? {}) }
  for (const name of names) if (!(name in out)) out[name] = ''
  return out
}

/** A copy without one key. */
export function withoutKey(values, name) {
  const out = { ...(values ?? {}) }
  delete out[name]
  return out
}

const PLAIN_EMAIL = /^[^\s@<>(),;:"]+@[^\s@<>(),;:"]+\.[^\s@<>(),;:".]{2,}$/

/**
 * Whether a recipient is a mail address: "ada@example.com" or "Ada Lovelace <ada@example.com>". Values with a
 * {{placeholder}} pass, since a workflow mapping or a secret fills them in later.
 */
export function isEmailAddress(value) {
  const text = String(value ?? '').trim()
  if (!text) return false
  if (text.includes('{{')) return true
  if (PLAIN_EMAIL.test(text)) return true

  const named = /^[^<>]*<([^<>]+)>$/.exec(text)

  return !!named && PLAIN_EMAIL.test(named[1].trim())
}

/** Moves an item of a list to another index. */
export function moveItem(list, from, to) {
  if (from === to || from < 0 || to < 0 || from >= list.length || to >= list.length) return list
  const out = [...list]
  const [item] = out.splice(from, 1)
  out.splice(to, 0, item)
  return out
}

/** A command line as a shell would show it, for preview only: arguments with spaces or quotes are quoted. */
export function previewCommandLine(fileName, args) {
  const quote = (a) => {
    const s = String(a ?? '')
    if (s === '') return '""'
    return /[\s"'\\$`]/.test(s) ? `"${s.replace(/(["\\$`])/g, '\\$1')}"` : s
  }

  return [fileName, ...(args ?? [])].filter((p, i) => i > 0 || p).map(quote).join(' ')
}

/** The base64 part of a data URL ("data:application/pdf;base64,JVBER..."). */
export function base64OfDataUrl(dataUrl) {
  const text = String(dataUrl ?? '')
  const comma = text.indexOf(',')
  return comma === -1 ? text : text.slice(comma + 1)
}

/** Decoded size in bytes of base64 text. */
export function base64Size(base64) {
  const clean = String(base64 ?? '').replace(/\s+/g, '')
  if (!clean) return 0
  const padding = clean.endsWith('==') ? 2 : clean.endsWith('=') ? 1 : 0
  return Math.max(0, Math.floor((clean.length * 3) / 4) - padding)
}

/** Whether text is base64 (white space allowed). */
export const isBase64 = (text) => /^[A-Za-z0-9+/\s]*={0,2}\s*$/.test(String(text ?? '')) && String(text ?? '').replace(/\s+/g, '').length % 4 === 0

/** "1.4 MB" style size. */
export function formatBytes(bytes) {
  if (!bytes) return '0 B'
  const units = ['B', 'KB', 'MB', 'GB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++ }
  return `${unit === 0 ? value : value.toFixed(value < 10 ? 1 : 0)} ${units[unit]}`
}

const CONTENT_TYPES = {
  pdf: 'application/pdf', zip: 'application/zip', json: 'application/json', xml: 'application/xml',
  csv: 'text/csv', txt: 'text/plain', html: 'text/html', htm: 'text/html', md: 'text/markdown',
  png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', gif: 'image/gif', svg: 'image/svg+xml', webp: 'image/webp',
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  pptx: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
  xls: 'application/vnd.ms-excel', doc: 'application/msword', ics: 'text/calendar',
}

/** Common MIME types, offered as suggestions. */
export const COMMON_CONTENT_TYPES = [...new Set(Object.values(CONTENT_TYPES))]

/** The MIME type a file name suggests, or undefined. */
export function contentTypeOf(fileName) {
  const ext = /\.([A-Za-z0-9]+)$/.exec(String(fileName ?? ''))?.[1]?.toLowerCase()
  return ext ? CONTENT_TYPES[ext] : undefined
}

/** A content id for an inline attachment from its file name: "Logo 1.png" -> "logo-1". */
export function contentIdOf(fileName) {
  const base = String(fileName ?? '').replace(/\.[^.]*$/, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '')
  return base || 'image'
}

/** Whether an API key is a secret reference ({{secret:name}}) rather than a key written in plain text. */
export const isSecretReference = (text) => /^\s*\{\{\s*secret:[^}]+\}\}\s*$/i.test(String(text ?? ''))

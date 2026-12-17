/*
 * Turns a pasted cURL command into HTTP worker job data (url, method, headers, query parameters, body, authentication and
 * the few settings curl has flags for). Pure: no React, no i18n, so it can be tested on its own.
 *
 * The result follows what the worker does with job data:
 * - the query string of the URL becomes queryParameters, because the worker appends those itself;
 * - Content-Type is never kept as a header (the worker sets it from the body type), it picks the body type instead and
 *   becomes contentTypeOverride only when it differs from that type's default;
 * - an Authorization header becomes the Basic or Bearer authentication of the job.
 */

const DEFAULT_CONTENT_TYPES = {
  Json: 'application/json',
  Xml: 'application/xml',
  Text: 'text/plain',
  Html: 'text/html',
}

/** Options that take a value but mean nothing to the worker: their value is skipped. */
const SKIPPED_WITH_VALUE = new Set([
  '-o', '--output', '-w', '--write-out', '-c', '--cookie-jar', '--connect-timeout', '--retry', '--retry-delay',
  '--retry-max-time', '--cacert', '--capath', '-E', '--cert', '--key', '--cert-type', '--key-type', '-T', '--upload-file',
  '--limit-rate', '-r', '--range', '--resolve', '--interface', '-K', '--config', '--trace', '--trace-ascii', '-D',
  '--dump-header', '--max-redirs', '--proxy-user', '-U', '--http-version', '-z', '--time-cond',
])

/** Short flags that take no value, so "-sSL" can be split into "-s -S -L". */
const SHORT_BOOLEAN = new Set(['s', 'S', 'L', 'k', 'v', 'i', 'I', 'G', 'f', 'g', 'N', 'n', 'q', '#', '0', '1', '2', '3', '4', '6', 'j', 'l', 'O', 'R', 'J', 'p'])

/** Splits a shell command into words: quotes, backslash escapes and line continuations (\ or ^ or `) are handled. */
export function tokenizeShell(input) {
  const text = String(input ?? '').replace(/[\\^`]\r?\n/g, ' ')
  const tokens = []
  let current = ''
  let inWord = false
  let quote = null

  for (let i = 0; i < text.length; i++) {
    const ch = text[i]

    if (quote === "'") {
      if (ch === "'") quote = null
      else current += ch
      continue
    }

    if (quote === '"') {
      if (ch === '"') quote = null
      else if (ch === '\\' && i + 1 < text.length && '"\\$`'.includes(text[i + 1])) current += text[++i]
      else current += ch
      continue
    }

    if (ch === '$' && text[i + 1] === "'") {
      // $'...' (ANSI-C quoting, what browsers' "Copy as cURL" uses for bodies with newlines)
      let j = i + 2
      let value = ''
      while (j < text.length && text[j] !== "'") {
        if (text[j] === '\\' && j + 1 < text.length) {
          const next = text[j + 1]
          value += next === 'n' ? '\n' : next === 't' ? '\t' : next === 'r' ? '\r' : next
          j += 2
        } else {
          value += text[j++]
        }
      }
      current += value
      inWord = true
      i = j
      continue
    }

    if (ch === "'" || ch === '"') { quote = ch; inWord = true; continue }
    if (ch === '\\' && i + 1 < text.length) { current += text[++i]; inWord = true; continue }

    if (/\s/.test(ch)) {
      if (inWord) { tokens.push(current); current = ''; inWord = false }
      continue
    }

    current += ch
    inWord = true
  }

  if (inWord) tokens.push(current)

  return tokens
}

const safeDecode = (s) => {
  try { return decodeURIComponent(s.replace(/\+/g, ' ')) } catch { return s }
}

/** "a=1&b=2" as an object, values decoded. */
export function parseQueryString(query) {
  const out = {}

  for (const pair of String(query ?? '').split('&')) {
    if (!pair) continue
    const eq = pair.indexOf('=')
    const key = safeDecode(eq < 0 ? pair : pair.slice(0, eq))
    if (!key) continue
    out[key] = eq < 0 ? '' : safeDecode(pair.slice(eq + 1))
  }

  return out
}

/** Splits a URL into the part before "?" and its query parameters. A "#fragment" is dropped. */
export function splitUrlQuery(url) {
  const text = String(url ?? '').split('#')[0]
  const at = text.indexOf('?')
  if (at < 0) return { base: text, query: {} }

  return { base: text.slice(0, at), query: parseQueryString(text.slice(at + 1)) }
}

const looksLikeJson = (text) => {
  const t = text.trim()
  if (!(t.startsWith('{') || t.startsWith('['))) return false
  try { JSON.parse(t); return true } catch { return false }
}

const looksLikeForm = (text) => /^[^=&\s{}[\]<]+=[^&]*(&[^=&\s]+=[^&]*)*$/.test(text.trim())

const baseMime = (contentType) => String(contentType ?? '').split(';')[0].trim().toLowerCase()

const decodeBase64 = (s) => {
  try {
    const binary = atob(s)
    return new TextDecoder('utf-8', { fatal: true }).decode(Uint8Array.from(binary, c => c.charCodeAt(0)))
  } catch { /* not base64 or not text */ }
  return null
}

/** Body type and content from curl's data and the Content-Type header. */
function buildBody(rawData, contentType) {
  const mime = baseMime(contentType)

  const withOverride = (body) => {
    if (contentType && DEFAULT_CONTENT_TYPES[body.type] && mime !== DEFAULT_CONTENT_TYPES[body.type])
      body.contentTypeOverride = contentType.trim()
    return body
  }

  if (mime === 'application/x-www-form-urlencoded' || (!mime && looksLikeForm(rawData)))
    return { type: 'FormUrlEncoded', formData: parseQueryString(rawData) }

  if (mime.includes('json') || (!mime && looksLikeJson(rawData))) {
    if (looksLikeJson(rawData)) return withOverride({ type: 'Json', content: JSON.parse(rawData) })
    // Not JSON after all: sent as it is, under the type it was given.
    return { type: 'Text', content: rawData, contentTypeOverride: contentType?.trim() || 'application/json' }
  }

  if (mime.includes('xml')) return withOverride({ type: 'Xml', content: rawData })
  if (mime === 'text/html') return withOverride({ type: 'Html', content: rawData })
  if (mime === 'application/octet-stream') return { type: 'Text', content: rawData, contentTypeOverride: contentType.trim() }

  return withOverride({ type: 'Text', content: rawData })
}

/**
 * Parses a curl command.
 * @param {string} input the command, with or without the leading "curl"
 * @returns {{ data: object|null, warnings: string[], error?: string }} data holds only the keys curl set. warnings:
 *   'filesNeedContent' (a -F @file was found; the job needs its content), 'dataFromFile' (-d @file cannot be read),
 *   'cookieFile' (-b with a file). error: 'empty' or 'noUrl'.
 */
export function parseCurl(input) {
  const tokens = tokenizeShell(input)
  if (tokens.length === 0) return { data: null, warnings: [], error: 'empty' }
  if (tokens[0].toLowerCase() === 'curl' || tokens[0].toLowerCase().endsWith('/curl') || tokens[0].toLowerCase() === 'curl.exe') tokens.shift()

  const warnings = new Set()
  const headers = {}
  const dataParts = []
  const formFields = {}
  const files = []
  let url = null
  let method = null
  let getMode = false
  let head = false
  let user = null
  let bearer = null
  let jsonFlag = false
  const settings = {}

  const expanded = []
  for (const tok of tokens) {
    // "-sSL" → "-s -S -L"; "-XPOST" and "-HAccept: x" stay one token and are split below.
    if (/^-[A-Za-z#0-9]{2,}$/.test(tok) && [...tok.slice(1)].every(c => SHORT_BOOLEAN.has(c))) {
      for (const c of tok.slice(1)) expanded.push(`-${c}`)
    } else {
      expanded.push(tok)
    }
  }

  for (let i = 0; i < expanded.length; i++) {
    let tok = expanded[i]
    let attached = null

    // --opt=value and -Xvalue
    if (tok.startsWith('--') && tok.includes('=')) {
      attached = tok.slice(tok.indexOf('=') + 1)
      tok = tok.slice(0, tok.indexOf('='))
    } else if (/^-[XHdubAeFmx]./.test(tok)) {
      attached = tok.slice(2)
      tok = tok.slice(0, 2)
    }

    const value = () => (attached !== null ? attached : expanded[++i])

    switch (tok) {
      case '-X': case '--request': method = String(value() ?? '').toUpperCase(); break
      case '-H': case '--header': {
        const h = value() ?? ''
        const colon = h.indexOf(':')
        if (colon > 0) {
          const name = h.slice(0, colon).trim()
          const v = h.slice(colon + 1).trim()
          if (name) headers[name] = v
        }
        break
      }
      case '-d': case '--data': case '--data-raw': case '--data-binary': case '--data-ascii': {
        const d = value() ?? ''
        if (tok !== '--data-raw' && d.startsWith('@')) warnings.add('dataFromFile')
        else dataParts.push(d)
        break
      }
      case '--data-urlencode': {
        const d = value() ?? ''
        const eq = d.indexOf('=')
        dataParts.push(eq < 0 ? encodeURIComponent(d) : `${d.slice(0, eq)}=${encodeURIComponent(d.slice(eq + 1))}`)
        break
      }
      case '--json': {
        const d = value() ?? ''
        if (d.startsWith('@')) warnings.add('dataFromFile')
        else dataParts.push(d)
        jsonFlag = true
        break
      }
      case '-F': case '--form': case '--form-string': {
        const f = value() ?? ''
        const eq = f.indexOf('=')
        if (eq <= 0) break
        const name = f.slice(0, eq)
        const v = f.slice(eq + 1)
        if (tok !== '--form-string' && (v.startsWith('@') || v.startsWith('<'))) {
          const parts = v.slice(1).split(';')
          const path = parts[0]
          const type = parts.find(p => p.trim().startsWith('type='))?.split('=')[1]
          const fileName = parts.find(p => p.trim().startsWith('filename='))?.split('=')[1] ?? path.split(/[\\/]/).pop()
          files.push({ fieldName: name, fileName, ...(type ? { contentType: type.trim() } : {}) })
          warnings.add('filesNeedContent')
        } else {
          formFields[name] = v
        }
        break
      }
      case '-u': case '--user': user = value() ?? ''; break
      case '--oauth2-bearer': bearer = value() ?? ''; break
      case '-A': case '--user-agent': settings.userAgent = value(); break
      case '-e': case '--referer': headers.Referer = value(); break
      case '-b': case '--cookie': {
        const c = value() ?? ''
        if (!c.includes('=')) { warnings.add('cookieFile'); break }
        const cookies = {}
        for (const part of c.split(';')) {
          const eq = part.indexOf('=')
          if (eq > 0) cookies[part.slice(0, eq).trim()] = part.slice(eq + 1).trim()
        }
        if (Object.keys(cookies).length > 0) settings.cookies = cookies
        break
      }
      case '-k': case '--insecure': settings.ignoreSslErrors = true; break
      case '--compressed': settings.acceptEncoding = ['gzip', 'deflate', 'br']; break
      case '-m': case '--max-time': {
        const n = Math.ceil(Number(value()))
        if (Number.isFinite(n) && n > 0) settings.timeoutSeconds = n
        break
      }
      case '-x': case '--proxy': settings.proxy = { url: value() }; break
      case '-G': case '--get': getMode = true; break
      case '-I': case '--head': head = true; break
      case '--url': url = value(); break
      default:
        if (SKIPPED_WITH_VALUE.has(tok)) { if (attached === null) i++; break }
        if (tok.startsWith('-') && tok.length > 1) break
        if (url === null) url = tok
        break
    }
  }

  if (!url) return { data: null, warnings: [...warnings], error: 'noUrl' }

  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(url)) url = `https://${url}`

  const { base, query } = splitUrlQuery(url)
  const data = { url: base }
  const queryParameters = { ...query }

  const rawData = dataParts.join('&')

  if (getMode && rawData) Object.assign(queryParameters, parseQueryString(rawData))

  // Content-Type is the body's business; Authorization becomes the job's authentication.
  const ctName = Object.keys(headers).find(k => k.toLowerCase() === 'content-type')
  const contentType = ctName ? headers[ctName] : (jsonFlag ? 'application/json' : undefined)
  if (ctName) delete headers[ctName]
  if (jsonFlag && !Object.keys(headers).some(k => k.toLowerCase() === 'accept')) headers.Accept = 'application/json'

  let authentication = null
  const authName = Object.keys(headers).find(k => k.toLowerCase() === 'authorization')
  if (authName) {
    const auth = headers[authName]
    const space = auth.indexOf(' ')
    const scheme = space > 0 ? auth.slice(0, space) : ''
    const token = space > 0 ? auth.slice(space + 1).trim() : auth

    if (scheme.toLowerCase() === 'basic') {
      const decoded = decodeBase64(token)
      if (decoded !== null && decoded.includes(':')) {
        const colon = decoded.indexOf(':')
        authentication = { type: 'Basic', credential: decoded.slice(0, colon), secret: decoded.slice(colon + 1) }
        delete headers[authName]
      }
    } else if (scheme) {
      authentication = { type: 'Bearer', credential: token }
      if (scheme !== 'Bearer') authentication.authorizationPrefix = scheme
      delete headers[authName]
    }
  }

  if (user !== null) {
    const colon = user.indexOf(':')
    authentication = colon < 0
      ? { type: 'Basic', credential: user }
      : { type: 'Basic', credential: user.slice(0, colon), secret: user.slice(colon + 1) }
  } else if (bearer) {
    authentication = { type: 'Bearer', credential: bearer }
  }

  let body = null
  if (files.length > 0 || Object.keys(formFields).length > 0) {
    body = { type: 'Multipart' }
    if (Object.keys(formFields).length > 0) body.formData = formFields
    if (files.length > 0) body.files = files
  } else if (rawData && !getMode) {
    body = buildBody(rawData, contentType)
  }

  data.method = method || (head ? 'HEAD' : body ? 'POST' : 'GET')
  if (Object.keys(headers).length > 0) data.headers = headers
  if (Object.keys(queryParameters).length > 0) data.queryParameters = queryParameters
  if (body) data.body = body
  if (authentication) data.authentication = authentication
  Object.assign(data, settings)

  return { data, warnings: [...warnings] }
}

/** {name} placeholders of a URL, in order, without {{secret:...}} references. */
export function urlPlaceholders(url) {
  const names = []
  for (const m of String(url ?? '').matchAll(/(?<!\{)\{([^{}/?#&=\s]+)\}(?!\})/g))
    if (!names.includes(m[1])) names.push(m[1])
  return names
}

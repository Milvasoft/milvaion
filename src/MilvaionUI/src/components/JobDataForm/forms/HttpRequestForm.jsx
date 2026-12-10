import { useEffect, useId, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import { getAt, isEmptyValue, keyIn, setAt } from '../jobDataModel'
import {
  ChipInput, CodeField, Field, FieldGrid, FormTabs, JsonValueField, KeyValueEditor, NumberInput, Section,
  Segmented, SuggestInput, Switch, TextArea, TextInput,
} from '../fields'
import { ObjectList, SchemaFields } from '../SchemaForm'
import { parseCurl, splitUrlQuery, urlPlaceholders } from './httpCurl'
import './HttpRequestForm.css'

/*
 * Request builder for the HTTP worker (HttpJobData in src/Workers/HttpWorker/Jobs/RequestSenderJob.cs), laid out the way
 * API tools are: a method and URL bar, then tabs for parameters, headers, body, authentication and settings. It only
 * offers what the worker does: body and auth types it cannot send are not offered (but kept and flagged when the job data
 * already has them), and the headers the worker adds itself are listed so they are not typed twice.
 */

const METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS']
const NO_BODY_METHODS = ['GET', 'HEAD']

const BODY_TYPES = ['None', 'Json', 'Xml', 'Text', 'Html', 'FormUrlEncoded', 'Multipart', 'Binary', 'GraphQL']
const TEXT_BODY_TYPES = ['Xml', 'Text', 'Html']
const CODE_KIND = { Xml: 'xml', Text: 'text', Html: 'html' }
const BODY_CONTENT_TYPE = {
  Json: 'application/json',
  Xml: 'application/xml',
  Text: 'text/plain',
  Html: 'text/html',
  FormUrlEncoded: 'application/x-www-form-urlencoded',
  Multipart: 'multipart/form-data',
  Binary: 'application/octet-stream',
  GraphQL: 'application/json',
}
/** Body types whose Content-Type the worker lets contentTypeOverride replace, and those it encodes with body.encoding. */
const OVERRIDABLE = ['Json', 'Xml', 'Text', 'Html', 'Binary', 'GraphQL']
const ENCODED = ['Json', 'Xml', 'Text', 'Html', 'GraphQL']

const AUTH_TYPES = ['None', 'Basic', 'Bearer', 'ApiKey', 'OAuth2']
/** Fields each auth type reads; the rest are dropped when the type changes, so no stale secret stays behind. */
const AUTH_FIELDS = {
  Basic: ['credential', 'secret'],
  Bearer: ['credential', 'authorizationPrefix'],
  ApiKey: ['credential', 'keyName', 'keyLocation'],
  OAuth2: ['tokenUrl', 'clientId', 'clientSecret', 'scopes', 'grantType', 'credential', 'secret'],
}
const GRANT_TYPES = ['ClientCredentials', 'Password', 'RefreshToken']

const COMMON_HEADERS = [
  'Accept', 'Accept-Language', 'Authorization', 'Cache-Control', 'Connection', 'If-Match', 'If-Modified-Since',
  'If-None-Match', 'Origin', 'Pragma', 'Prefer', 'Referer', 'X-Api-Key', 'X-Correlation-Id', 'X-Forwarded-For',
  'X-Request-Id', 'X-Requested-With', 'Idempotency-Key',
]
const SECRET_HEADERS = ['Authorization', 'Proxy-Authorization', 'X-Api-Key', 'X-API-Key', 'Api-Key', 'Cookie', 'X-Auth-Token']
const MIME_TYPES = [
  'application/json', 'application/xml', 'text/xml', 'text/plain', 'text/html', 'text/csv', 'application/pdf',
  'application/octet-stream', 'application/zip', 'image/png', 'image/jpeg', 'image/svg+xml', 'application/vnd.api+json',
  'application/ld+json', 'application/soap+xml',
]
const ENCODINGS = ['utf-8', 'utf-16', 'utf-32', 'us-ascii', 'iso-8859-1', 'windows-1252']
const ACCEPT_ENCODINGS = ['gzip', 'deflate', 'br']
const RETRY_CODES = ['408', '425', '429', '500', '502', '503', '504']
const OK_CODES = ['200', '201', '202', '204', '301', '302', '304']
const ERROR_CODES = ['400', '401', '403', '404', '409', '422', '429', '500', '502', '503']
const DEFAULT_USER_AGENT = 'Milvaion-HttpWorker/1.0'
const SECRET_REF = '{{secret:name}}'

const SETTINGS_KEYS = [
  'timeoutSeconds', 'followRedirects', 'maxRedirects', 'ignoreSslErrors', 'retryPolicy', 'validation', 'proxy',
  'clientCertificate', 'userAgent', 'acceptEncoding', 'cookies', 'maxResponseLength', 'resultFormat', 'errorRules', 'hideUrl',
]
const KNOWN_KEYS = ['url', 'method', 'headers', 'queryParameters', 'pathParameters', 'body', 'authentication', ...SETTINGS_KEYS]

const isObject = (v) => v !== null && typeof v === 'object' && !Array.isArray(v)
const count = (obj) => (isObject(obj) ? Object.keys(obj).length : 0)
const hasValue = (v) => !isEmptyValue(v)
const normEnum = (value, list, fallback) => {
  if (value === undefined || value === null || value === '') return fallback
  return list.find(x => x.toLowerCase() === String(value).toLowerCase()) ?? String(value)
}
const isSecretRef = (v) => typeof v === 'string' && /^\s*\{\{\s*secret:[^{}]+\}\}\s*$/.test(v)

/** The body's content when it moves to another type: text types want a string, JSON wants a value. */
function convertContent(content, fromType, toType) {
  if (content === undefined) return undefined
  if ([...TEXT_BODY_TYPES, 'Binary'].includes(toType)) {
    if (typeof content === 'string') return content
    if (fromType === 'GraphQL' && isObject(content) && typeof content.query === 'string') return content.query
    return JSON.stringify(content, null, 2)
  }
  if (toType === 'Json') {
    if (typeof content !== 'string') return content
    try { return JSON.parse(content) } catch { return content }
  }
  if (toType === 'GraphQL') {
    if (isObject(content)) return content
    if (typeof content === 'string') {
      try {
        const parsed = JSON.parse(content)
        if (isObject(parsed)) return parsed
      } catch { /* a bare query */ }
      return { query: content }
    }
    return undefined
  }
  return content
}

// ---------------------------------------------------------------------------------------------------------------------
// Small building blocks
// ---------------------------------------------------------------------------------------------------------------------

/** Password-style input with a show/hide toggle. A {{secret:...}} reference is not a secret, so it is always shown. */
function SecretInput({ id, value, onChange, placeholder, disabled = false }) {
  const { t } = useTranslation('httpForm')
  const [shown, setShown] = useState(false)
  const reference = isSecretRef(value)
  const visible = shown || reference

  return (
    <div className={`http-secret${reference ? ' is-ref' : ''}`}>
      {reference && <Icon name="key" size={15} className="http-secret-ref" />}
      <input
        id={id}
        type={visible ? 'text' : 'password'}
        className="jdf-input is-mono"
        value={value ?? ''}
        placeholder={placeholder}
        disabled={disabled}
        autoComplete="new-password"
        spellCheck={false}
        onChange={(e) => onChange(e.target.value === '' ? undefined : e.target.value)}
      />
      {!reference && (
        <button
          type="button"
          className="jdf-icon-btn http-secret-toggle"
          onClick={() => setShown(v => !v)}
          aria-pressed={shown}
          aria-label={shown ? t('secret.hide') : t('secret.show')}
          title={shown ? t('secret.hide') : t('secret.show')}
        >
          <Icon name={shown ? 'visibility_off' : 'visibility'} size={16} />
        </button>
      )}
    </div>
  )
}

/** Colour-coded method picker: a button and a list, operated by mouse or keyboard. */
function MethodPicker({ value, onChange, disabled = false }) {
  const { t } = useTranslation('httpForm')
  const [open, setOpen] = useState(false)
  const wrapRef = useRef(null)
  const listRef = useRef(null)
  const listId = useId()
  const current = normEnum(value, METHODS, 'GET')

  useEffect(() => {
    if (!open) return undefined
    const onDown = (e) => { if (!wrapRef.current?.contains(e.target)) setOpen(false) }
    document.addEventListener('mousedown', onDown)
    const index = Math.max(0, METHODS.indexOf(current))
    listRef.current?.querySelectorAll('button')[index]?.focus()
    return () => document.removeEventListener('mousedown', onDown)
  }, [open, current])

  const pick = (m) => {
    onChange(m)
    setOpen(false)
    wrapRef.current?.querySelector('.http-method-btn')?.focus()
  }

  const onListKey = (e) => {
    const buttons = [...(listRef.current?.querySelectorAll('button') ?? [])]
    const at = buttons.indexOf(document.activeElement)
    if (e.key === 'ArrowDown') { e.preventDefault(); buttons[(at + 1) % buttons.length]?.focus() }
    else if (e.key === 'ArrowUp') { e.preventDefault(); buttons[(at - 1 + buttons.length) % buttons.length]?.focus() }
    else if (e.key === 'Home') { e.preventDefault(); buttons[0]?.focus() }
    else if (e.key === 'End') { e.preventDefault(); buttons[buttons.length - 1]?.focus() }
    else if (e.key === 'Escape' || e.key === 'Tab') { setOpen(false) }
  }

  return (
    <div className="http-method" ref={wrapRef}>
      <button
        type="button"
        className={`http-method-btn http-m-${current.toLowerCase()}`}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={open ? listId : undefined}
        aria-label={t('request.method', { method: current })}
        disabled={disabled}
        onClick={() => setOpen(v => !v)}
        onKeyDown={(e) => { if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); setOpen(true) } }}
      >
        <span>{current}</span>
        <Icon name="expand_more" size={16} />
      </button>
      {open && (
        <ul className="http-method-menu" role="listbox" id={listId} ref={listRef} aria-label={t('request.methods')} onKeyDown={onListKey}>
          {METHODS.map(m => (
            <li key={m} role="option" aria-selected={m === current}>
              <button type="button" className={`http-m-${m.toLowerCase()}${m === current ? ' is-on' : ''}`} onClick={() => pick(m)}>
                {m}
                {m === current && <Icon name="check" size={15} />}
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

/** A notice line inside a tab. tone: info, warning, error. */
function Note({ tone = 'info', icon, children, action }) {
  return (
    <div className={`http-note is-${tone}`} role={tone === 'info' ? undefined : 'status'}>
      <Icon name={icon ?? (tone === 'info' ? 'info' : 'warning')} size={16} />
      <div className="http-note-text">{children}</div>
      {action}
    </div>
  )
}

/** One file of a multipart body. The worker reads contentBase64 first, then contentUrl, so only one is kept. */
function FileRow({ file, onChange, disabled = false }) {
  const { t } = useTranslation('httpForm')
  const [source, setSource] = useState(() => (hasValue(getAt(file, 'contentBase64')) && !hasValue(getAt(file, 'contentUrl')) ? 'base64' : 'url'))
  const setF = (key, value) => onChange(setAt(file, [keyIn(file, key)], value))
  const missing = !hasValue(getAt(file, 'contentBase64')) && !hasValue(getAt(file, 'contentUrl'))

  const changeSource = (next) => {
    if (next === source) return
    setSource(next)
    onChange(setAt(file, [keyIn(file, next === 'url' ? 'contentBase64' : 'contentUrl')], undefined))
  }

  return (
    <div className="jdf-fields">
      <FieldGrid>
        <Field label={t('body.file.fieldName')} required>
          <TextInput value={getAt(file, 'fieldName')} onChange={(v) => setF('fieldName', v)} placeholder="file" mono disabled={disabled} />
        </Field>
        <Field label={t('body.file.fileName')} required>
          <TextInput value={getAt(file, 'fileName')} onChange={(v) => setF('fileName', v)} placeholder="report.pdf" mono disabled={disabled} />
        </Field>
        <Field label={t('body.file.contentType')}>
          <SuggestInput value={getAt(file, 'contentType')} onChange={(v) => setF('contentType', v || undefined)} suggestions={MIME_TYPES} placeholder="application/octet-stream" disabled={disabled} ariaLabel={t('body.file.contentType')} />
        </Field>
        <Field label={t('body.file.source')}>
          <Segmented
            size="sm"
            value={source}
            ariaLabel={t('body.file.source')}
            disabled={disabled}
            options={[{ value: 'url', label: t('body.file.fromUrl'), icon: 'link' }, { value: 'base64', label: t('body.file.fromBase64'), icon: 'code' }]}
            onChange={changeSource}
          />
        </Field>
      </FieldGrid>
      {source === 'url' ? (
        <Field label={t('body.file.url')} hint={t('body.file.urlHint')}>
          <TextInput value={getAt(file, 'contentUrl')} onChange={(v) => setF('contentUrl', v)} placeholder="https://…" mono disabled={disabled} />
        </Field>
      ) : (
        <Field label={t('body.file.base64')}>
          <TextArea value={getAt(file, 'contentBase64')} onChange={(v) => setF('contentBase64', v)} rows={3} disabled={disabled} />
        </Field>
      )}
      {missing && <small className="jdf-error">{t('body.file.noContent')}</small>}
    </div>
  )
}

/** Dot for a Section header that holds a value. */
const SetDot = ({ on, title }) => (on ? <span className="jdf-set-dot" title={title} /> : null)

// ---------------------------------------------------------------------------------------------------------------------
// The form
// ---------------------------------------------------------------------------------------------------------------------

function HttpRequestForm({ schema, data, onChange, disabled = false }) {
  const { t } = useTranslation('httpForm')
  const [tab, setTab] = useState('params')
  const [curlOpen, setCurlOpen] = useState(false)
  const [curlText, setCurlText] = useState('')
  const [curlResult, setCurlResult] = useState(null)
  const [bodyAnyway, setBodyAnyway] = useState(false)
  const [certSourcePick, setCertSourcePick] = useState(null)
  const ids = useId()
  const fid = (name) => `${ids}-${name}`

  const get = (path) => getAt(data, path)
  const set = (path, value) => onChange(setAt(data, path, value))
  const setMany = (pairs) => onChange(pairs.reduce((acc, [path, value]) => setAt(acc, path, value), data))

  const url = typeof get('url') === 'string' ? get('url') : ''
  const method = normEnum(get('method'), METHODS, 'GET')
  const headers = get('headers')
  const query = get('queryParameters')
  const pathParams = isObject(get('pathParameters')) ? get('pathParameters') : {}
  const body = isObject(get('body')) ? get('body') : null
  const bodyType = body ? normEnum(getAt(body, 'type'), BODY_TYPES, 'Json') : 'None'
  const auth = isObject(get('authentication')) ? get('authentication') : null
  const authType = auth ? normEnum(getAt(auth, 'type'), [...AUTH_TYPES, 'Digest', 'Ntlm'], 'None') : 'None'

  const placeholders = useMemo(() => urlPlaceholders(url), [url])
  const missingPath = placeholders.filter(name => !hasValue(getAt(pathParams, [name])))
  const unusedPath = Object.keys(pathParams).filter(k => !placeholders.some(p => p.toLowerCase() === k.toLowerCase()))
  const urlHasQuery = url.includes('?')

  const settingsSet = SETTINGS_KEYS.filter(k => hasValue(get(k)))
  const extraSchema = useMemo(() => {
    const props = schema?.properties ?? {}
    return Object.keys(props).some(k => !KNOWN_KEYS.includes(k.charAt(0).toLowerCase() + k.slice(1))) ? schema : null
  }, [schema])

  const tabs = [
    { id: 'params', label: t('tabs.params'), icon: 'tune', count: count(query) + Object.keys(pathParams).length, dot: missingPath.length > 0 },
    { id: 'headers', label: t('tabs.headers'), icon: 'list_alt', count: count(headers) },
    { id: 'body', label: t('tabs.body'), icon: 'data_object', dot: bodyType !== 'None' },
    { id: 'auth', label: t('tabs.auth'), icon: 'lock', dot: authType !== 'None' },
    { id: 'settings', label: t('tabs.settings'), icon: 'settings', count: settingsSet.length },
  ]

  // ---- request bar ------------------------------------------------------------------------------------------------

  const moveQueryToParams = () => {
    const { base, query: fromUrl } = splitUrlQuery(url)
    setMany([['url', base || undefined], ['queryParameters', { ...(isObject(query) ? query : {}), ...fromUrl }]])
  }

  const importCurl = () => {
    const result = parseCurl(curlText)
    if (!result.data) { setCurlResult({ error: result.error }); return }

    // The request itself is replaced; settings curl did not mention are kept.
    let next = data
    for (const key of ['url', 'method', 'headers', 'queryParameters', 'pathParameters', 'body', 'authentication'])
      next = setAt(next, [keyIn(next, key)], result.data[key])
    for (const [key, value] of Object.entries(result.data))
      if (!['url', 'method', 'headers', 'queryParameters', 'body', 'authentication'].includes(key)) next = setAt(next, [keyIn(next, key)], value)

    onChange(next)
    setCurlResult({ warnings: result.warnings })
    setCurlText('')
    setCurlOpen(false)
    setTab(result.data.body ? 'body' : 'params')
  }

  const requestBar = (
    <div className="http-request">
      <div className="http-bar">
        <MethodPicker value={method} onChange={(m) => set('method', m)} disabled={disabled} />
        <label className="http-sr" htmlFor={fid('url')}>{t('request.url')}</label>
        <input
          id={fid('url')}
          className={`http-url${!url ? ' is-empty' : ''}`}
          value={url}
          placeholder={t('request.urlPlaceholder')}
          disabled={disabled}
          spellCheck={false}
          autoComplete="off"
          aria-required="true"
          aria-invalid={!url}
          onChange={(e) => set('url', e.target.value === '' ? undefined : e.target.value)}
          onPaste={(e) => {
            // A pasted curl command lands in the importer instead of the URL box.
            const pasted = e.clipboardData.getData('text')
            if (/^\s*curl(\.exe)?\s/i.test(pasted) && !disabled) {
              e.preventDefault()
              setCurlText(pasted)
              setCurlResult(null)
              setCurlOpen(true)
            }
          }}
        />
        {!disabled && (
          <button type="button" className={`http-curl-btn${curlOpen ? ' is-on' : ''}`} onClick={() => { setCurlOpen(v => !v); setCurlResult(null) }} aria-expanded={curlOpen}>
            <Icon name="terminal" size={16} />
            <span>{t('curl.button')}</span>
          </button>
        )}
      </div>

      {!url && <small className="jdf-error">{t('request.urlRequired')}</small>}

      {(placeholders.length > 0 || urlHasQuery) && (
        <div className="http-url-info">
          {placeholders.length > 0 && (
            <div className="http-placeholders">
              <span className="http-muted">{t('request.placeholders')}</span>
              {placeholders.map(name => {
                const missing = missingPath.includes(name)
                return (
                  <button
                    type="button"
                    key={name}
                    className={`http-ph${missing ? ' is-missing' : ''}`}
                    onClick={() => setTab('params')}
                    title={missing ? t('params.missingValue') : t('params.hasValue')}
                  >
                    <Icon name={missing ? 'error' : 'check_circle'} size={13} />
                    {`{${name}}`}
                  </button>
                )
              })}
            </div>
          )}
          {urlHasQuery && !disabled && (
            <button type="button" className="http-link-btn" onClick={moveQueryToParams}>
              <Icon name="move_down" size={15} />
              {t('request.moveQuery')}
            </button>
          )}
        </div>
      )}

      {curlOpen && (
        <div className="http-curl">
          <Field label={t('curl.label')} hint={t('curl.hint')} htmlFor={fid('curl')}>
            <textarea
              id={fid('curl')}
              className="jdf-input jdf-textarea is-mono http-curl-text"
              rows={5}
              value={curlText}
              placeholder={"curl -X POST 'https://api.example.com/items' \\\n  -H 'Authorization: Bearer …' \\\n  -d '{\"name\": \"value\"}'"}
              spellCheck={false}
              onChange={(e) => { setCurlText(e.target.value); setCurlResult(null) }}
            />
          </Field>
          {curlResult?.error && <small className="jdf-error">{t(`curl.error.${curlResult.error}`)}</small>}
          <div className="http-curl-actions">
            <button type="button" className="btn btn-secondary btn-sm" onClick={() => { setCurlOpen(false); setCurlText('') }}>{t('curl.cancel')}</button>
            <button type="button" className="btn btn-primary btn-sm" onClick={importCurl} disabled={!curlText.trim()}>
              <Icon name="download" size={16} />{t('curl.import')}
            </button>
          </div>
        </div>
      )}

      {!curlOpen && curlResult?.warnings && (
        <Note
          tone={curlResult.warnings.length > 0 ? 'warning' : 'info'}
          icon={curlResult.warnings.length > 0 ? 'warning' : 'check_circle'}
          action={<button type="button" className="jdf-icon-btn" onClick={() => setCurlResult(null)} aria-label={t('curl.dismiss')}><Icon name="close" size={15} /></button>}
        >
          <span>{t('curl.done')}</span>
          {curlResult.warnings.map(w => <span key={w} className="http-note-line">{t(`curl.warn.${w}`)}</span>)}
        </Note>
      )}
    </div>
  )

  // ---- params -----------------------------------------------------------------------------------------------------

  const setPathParam = (name, value) => {
    const key = keyIn(pathParams, name)
    set('pathParameters', setAt(pathParams, [key], value))
  }

  const paramsTab = (
    <div className="jdf-fields">
      <Field label={t('params.query')} hint={t('params.queryHint')}>
        <KeyValueEditor
          value={isObject(query) ? query : undefined}
          onChange={(v) => set('queryParameters', v)}
          keyPlaceholder={t('params.name')}
          valuePlaceholder={t('params.value')}
          disabled={disabled}
        />
      </Field>

      <Field label={t('params.path')} hint={t('params.pathHint')}>
        {placeholders.length === 0 && unusedPath.length === 0 ? (
          <p className="http-empty">{t('params.noPlaceholders', { example: '{id}' })}</p>
        ) : (
          <div className="jdf-kv is-mono http-path">
            <div className="jdf-kv-head" aria-hidden="true">
              <span>{t('params.name')}</span><span>{t('params.value')}</span><span />
            </div>
            {placeholders.map(name => {
              const missing = missingPath.includes(name)
              const value = getAt(pathParams, [name])
              return (
                <div className={`jdf-kv-row${missing ? ' is-missing' : ''}`} key={name}>
                  <span className="http-path-name">
                    {`{${name}}`}<span className="required" aria-hidden="true"> *</span>
                  </span>
                  <input
                    className="jdf-input"
                    value={value === undefined || value === null ? '' : String(value)}
                    placeholder={t('params.required')}
                    disabled={disabled}
                    spellCheck={false}
                    aria-label={t('params.valueFor', { name })}
                    aria-required="true"
                    aria-invalid={missing}
                    onChange={(e) => setPathParam(name, e.target.value === '' ? undefined : e.target.value)}
                  />
                  <span className="http-path-state" title={missing ? t('params.missingValue') : t('params.hasValue')}>
                    <Icon name={missing ? 'error' : 'check_circle'} size={16} />
                  </span>
                </div>
              )
            })}
            {unusedPath.map(name => (
              <div className="jdf-kv-row is-unused" key={`x-${name}`}>
                <span className="http-path-name" title={t('params.unused')}>
                  {`{${name}}`}
                  <span className="http-tag">{t('params.unusedTag')}</span>
                </span>
                <span className="http-path-value">{String(pathParams[name] ?? '')}</span>
                {!disabled ? (
                  <button type="button" className="jdf-icon-btn" onClick={() => setPathParam(name, undefined)} aria-label={t('params.removeUnused', { name })} title={t('params.removeUnused', { name })}>
                    <Icon name="close" size={16} />
                  </button>
                ) : <span />}
              </div>
            ))}
          </div>
        )}
        {missingPath.length > 0 && <small className="jdf-error">{t('params.missing', { count: missingPath.length })}</small>}
      </Field>
    </div>
  )

  // ---- headers ----------------------------------------------------------------------------------------------------

  const headerKey = (name) => (isObject(headers) ? Object.keys(headers).find(k => k.toLowerCase() === name.toLowerCase()) : undefined)
  const contentTypeHeader = headerKey('Content-Type')
  const authorizationHeader = headerKey('Authorization')

  const moveContentType = () => {
    const value = headers[contentTypeHeader]
    const nextHeaders = { ...headers }
    delete nextHeaders[contentTypeHeader]
    setMany([
      ['headers', nextHeaders],
      ['body', setAt(body, 'contentTypeOverride', value)],
    ])
  }

  const masked = '••••••'
  const workerHeaders = []
  if (bodyType !== 'None') {
    const override = OVERRIDABLE.includes(bodyType) ? getAt(body, 'contentTypeOverride') : undefined
    workerHeaders.push({ name: 'Content-Type', value: override || BODY_CONTENT_TYPE[bodyType] || '', from: t('headers.fromBody') })
  }
  if (authType === 'Basic') workerHeaders.push({ name: 'Authorization', value: `Basic ${masked}`, from: t('headers.fromAuth') })
  if (authType === 'Bearer') workerHeaders.push({ name: 'Authorization', value: `${getAt(auth, 'authorizationPrefix') || 'Bearer'} ${masked}`, from: t('headers.fromAuth') })
  if (authType === 'OAuth2') workerHeaders.push({ name: 'Authorization', value: t('headers.oauthValue'), from: t('headers.fromAuth') })
  if (authType === 'ApiKey') {
    const loc = normEnum(getAt(auth, 'keyLocation'), ['Header', 'Query', 'Cookie'], 'Header')
    const name = getAt(auth, 'keyName') || 'X-API-Key'
    if (loc === 'Header') workerHeaders.push({ name, value: masked, from: t('headers.fromAuth') })
    if (loc === 'Cookie') workerHeaders.push({ name: 'Cookie', value: `${name}=${masked}`, from: t('headers.fromAuth') })
  }
  workerHeaders.push({ name: 'User-Agent', value: get('userAgent') || DEFAULT_USER_AGENT, from: t('headers.fromSettings') })
  if (Array.isArray(get('acceptEncoding')) && get('acceptEncoding').length > 0)
    workerHeaders.push({ name: 'Accept-Encoding', value: get('acceptEncoding').join(', '), from: t('headers.fromSettings') })
  if (count(get('cookies')) > 0)
    workerHeaders.push({ name: 'Cookie', value: Object.keys(get('cookies')).map(k => `${k}=…`).join('; '), from: t('headers.fromSettings') })

  const headersTab = (
    <div className="jdf-fields">
      <KeyValueEditor
        value={isObject(headers) ? headers : undefined}
        onChange={(v) => set('headers', v)}
        keyPlaceholder={t('headers.name')}
        valuePlaceholder={t('headers.value')}
        suggestions={COMMON_HEADERS}
        secretKeys={SECRET_HEADERS}
        disabled={disabled}
      />
      <small className="jdf-hint">{t('headers.hint', { secretRef: SECRET_REF })}</small>

      {contentTypeHeader && (
        <Note
          tone="warning"
          action={!disabled && bodyType !== 'None' && OVERRIDABLE.includes(bodyType) && (
            <button type="button" className="http-link-btn" onClick={moveContentType}>{t('headers.moveContentType')}</button>
          )}
        >
          {t('headers.contentTypeIgnored')}
        </Note>
      )}
      {authorizationHeader && ['Basic', 'Bearer', 'OAuth2'].includes(authType) && (
        <Note tone="warning">{t('headers.authorizationReplaced')}</Note>
      )}

      <div className="http-auto">
        <div className="http-auto-title"><Icon name="auto_awesome" size={15} />{t('headers.auto')}</div>
        <div className="http-auto-rows">
          {workerHeaders.map((h, i) => (
            <div className="http-auto-row" key={`${h.name}-${i}`}>
              <span className="http-auto-name">{h.name}</span>
              <span className="http-auto-value">{h.value}</span>
              <span className="http-auto-from">{h.from}</span>
            </div>
          ))}
        </div>
      </div>
    </div>
  )

  // ---- body -------------------------------------------------------------------------------------------------------

  const setBody = (path, value) => set(['body', ...(Array.isArray(path) ? path : [path])], value)

  const changeBodyType = (next) => {
    if (next === bodyType) return
    if (next === 'None') {
      // Kept when there is content to come back to; the worker sends nothing for None.
      const rest = body ? setAt(setAt(body, 'type', undefined), 'encoding', undefined) : null
      set('body', rest && !isEmptyValue(rest) ? setAt(body, 'type', 'None') : undefined)
      return
    }
    let nextBody = setAt(body ?? {}, 'type', next)
    const content = body ? getAt(body, 'content') : undefined
    nextBody = setAt(nextBody, 'content', convertContent(content, bodyType, next))
    set('body', nextBody)
  }

  const bodyOptions = BODY_TYPES.map(type => ({ value: type, label: t(`body.types.${type}`) }))
  if (!BODY_TYPES.includes(bodyType)) bodyOptions.push({ value: bodyType, label: bodyType })

  const content = body ? getAt(body, 'content') : undefined
  const files = body && Array.isArray(getAt(body, 'files')) ? getAt(body, 'files') : []
  const gql = bodyType === 'GraphQL' ? (convertContent(content, 'GraphQL', 'GraphQL') ?? {}) : null
  const setGql = (key, value) => {
    const next = setAt(isObject(gql) ? gql : {}, [key], value)
    setBody('content', isEmptyValue(next) ? undefined : next)
  }

  const bodyHidden = NO_BODY_METHODS.includes(method) && bodyType === 'None' && !bodyAnyway

  const fileRow = (file, change) => <FileRow file={file} onChange={change} disabled={disabled} />

  const bodyTab = bodyHidden ? (
    <div className="http-nobody">
      <Icon name="block" size={22} />
      <p>{t('body.noBodyFor', { method })}</p>
      {!disabled && <button type="button" className="http-link-btn" onClick={() => setBodyAnyway(true)}>{t('body.addAnyway')}</button>}
    </div>
  ) : (
    <div className="jdf-fields">
      <div className="http-body-types">
        <Segmented value={bodyType} onChange={changeBodyType} options={bodyOptions} disabled={disabled} ariaLabel={t('body.type')} size="sm" />
      </div>

      {NO_BODY_METHODS.includes(method) && bodyType !== 'None' && <Note tone="warning">{t('body.bodyWithMethod', { method })}</Note>}
      {!BODY_TYPES.includes(bodyType) && <Note tone="warning">{t('body.unknownType', { type: bodyType })}</Note>}

      {bodyType === 'None' && (
        <p className="http-empty">
          {t('body.none')}
          {body && hasValue(content) && !disabled && (
            <> <button type="button" className="http-link-btn" onClick={() => set('body', undefined)}>{t('body.clearKept')}</button></>
          )}
        </p>
      )}

      {bodyType === 'Json' && (
        <Field label={t('body.content')} hint={t('body.jsonHint', { secretRef: SECRET_REF })} htmlFor={fid('json')}>
          <JsonValueField id={fid('json')} value={content} onChange={(v) => setBody('content', v)} disabled={disabled} ariaLabel={t('body.content')} minHeight={200} />
        </Field>
      )}

      {TEXT_BODY_TYPES.includes(bodyType) && (
        <Field label={t('body.content')} htmlFor={fid('text')} aside={<span className="jdf-kind">{t(`body.types.${bodyType}`)}</span>}>
          <CodeField id={fid('text')} value={typeof content === 'string' ? content : content === undefined ? undefined : JSON.stringify(content, null, 2)} onChange={(v) => setBody('content', v)} kind={CODE_KIND[bodyType]} disabled={disabled} ariaLabel={t('body.content')} minHeight={200} />
        </Field>
      )}

      {bodyType === 'GraphQL' && (
        <>
          <Field label={t('body.gql.query')} htmlFor={fid('gql')} hint={t('body.gql.hint')}>
            <CodeField id={fid('gql')} value={typeof gql?.query === 'string' ? gql.query : undefined} onChange={(v) => setGql('query', v)} kind="text" disabled={disabled} ariaLabel={t('body.gql.query')} minHeight={180} />
          </Field>
          <FieldGrid>
            <Field label={t('body.gql.operationName')} htmlFor={fid('gqlop')}>
              <TextInput id={fid('gqlop')} value={typeof gql?.operationName === 'string' ? gql.operationName : undefined} onChange={(v) => setGql('operationName', v)} mono disabled={disabled} />
            </Field>
          </FieldGrid>
          <Field label={t('body.gql.variables')} htmlFor={fid('gqlvars')}>
            <JsonValueField id={fid('gqlvars')} value={gql?.variables} onChange={(v) => setGql('variables', v)} disabled={disabled} ariaLabel={t('body.gql.variables')} minHeight={100} />
          </Field>
        </>
      )}

      {(bodyType === 'FormUrlEncoded' || bodyType === 'Multipart') && (
        <Field label={t('body.formData')} hint={bodyType === 'FormUrlEncoded' ? t('body.formHint') : undefined}>
          <KeyValueEditor value={isObject(getAt(body, 'formData')) ? getAt(body, 'formData') : undefined} onChange={(v) => setBody('formData', v)} keyPlaceholder={t('body.field')} valuePlaceholder={t('params.value')} disabled={disabled} />
        </Field>
      )}
      {bodyType === 'FormUrlEncoded' && !hasValue(getAt(body, 'formData')) && <Note tone="warning">{t('body.formRequired')}</Note>}

      {bodyType === 'Multipart' && (
        <Field label={t('body.files')} hint={t('body.filesHint')}>
          <ObjectList value={files.length > 0 ? files : undefined} onChange={(v) => setBody('files', v)} disabled={disabled} itemLabel={t('body.file.item')} renderItem={fileRow} />
        </Field>
      )}

      {bodyType === 'Binary' && (
        <Field label={t('body.binary')} hint={t('body.binaryHint')} htmlFor={fid('bin')}>
          <TextArea id={fid('bin')} value={typeof content === 'string' ? content : undefined} onChange={(v) => setBody('content', v)} rows={5} disabled={disabled} />
        </Field>
      )}

      {bodyType !== 'None' && (OVERRIDABLE.includes(bodyType) || ENCODED.includes(bodyType)) && (
        <Section
          title={t('body.advanced')}
          icon="tune"
          defaultOpen={hasValue(getAt(body, 'contentTypeOverride')) || hasValue(getAt(body, 'encoding'))}
          badge={<SetDot on={hasValue(getAt(body, 'contentTypeOverride')) || hasValue(getAt(body, 'encoding'))} title={t('isSet')} />}
        >
          <FieldGrid>
            {OVERRIDABLE.includes(bodyType) && (
              <Field label={t('body.contentTypeOverride')} hint={t('body.contentTypeHint', { type: BODY_CONTENT_TYPE[bodyType] })}>
                <SuggestInput value={getAt(body, 'contentTypeOverride')} onChange={(v) => setBody('contentTypeOverride', v || undefined)} suggestions={MIME_TYPES} placeholder={BODY_CONTENT_TYPE[bodyType]} disabled={disabled} ariaLabel={t('body.contentTypeOverride')} />
              </Field>
            )}
            {ENCODED.includes(bodyType) && (
              <Field label={t('body.encoding')}>
                <SuggestInput value={getAt(body, 'encoding')} onChange={(v) => setBody('encoding', v || undefined)} suggestions={ENCODINGS} placeholder="utf-8" disabled={disabled} ariaLabel={t('body.encoding')} />
              </Field>
            )}
          </FieldGrid>
        </Section>
      )}
    </div>
  )

  // ---- auth -------------------------------------------------------------------------------------------------------

  const setAuth = (key, value) => set(['authentication', key], value)

  const changeAuthType = (next) => {
    if (next === authType) return
    if (next === 'None') { set('authentication', undefined); return }
    const keep = AUTH_FIELDS[next] ?? []
    let nextAuth = {}
    for (const [k, v] of Object.entries(auth ?? {}))
      if (keep.some(f => f.toLowerCase() === k.toLowerCase())) nextAuth[k] = v
    nextAuth = setAt(nextAuth, 'type', next)
    set('authentication', nextAuth)
  }

  const authOptions = AUTH_TYPES.map(type => ({ value: type, label: t(`auth.types.${type}`) }))
  if (!AUTH_TYPES.includes(authType)) authOptions.push({ value: authType, label: authType })
  const grant = normEnum(getAt(auth, 'grantType'), [...GRANT_TYPES, 'AuthorizationCode'], 'ClientCredentials')
  const grantOptions = GRANT_TYPES.map(g => ({ value: g, label: t(`auth.grants.${g}`) }))
  if (!GRANT_TYPES.includes(grant)) grantOptions.push({ value: grant, label: grant })
  const keyLocation = normEnum(getAt(auth, 'keyLocation'), ['Header', 'Query', 'Cookie'], 'Header')
  const secretHint = t('auth.secretHint', { secretRef: SECRET_REF })

  const secretField = (key, label, hint = secretHint) => (
    <Field label={label} hint={hint} htmlFor={fid(`auth-${key}`)}>
      <SecretInput id={fid(`auth-${key}`)} value={getAt(auth, key)} onChange={(v) => setAuth(key, v)} disabled={disabled} />
    </Field>
  )
  const textField = (key, label, placeholder, hint) => (
    <Field label={label} hint={hint} htmlFor={fid(`auth-${key}`)}>
      <TextInput id={fid(`auth-${key}`)} value={getAt(auth, key)} onChange={(v) => setAuth(key, v)} placeholder={placeholder} mono disabled={disabled} />
    </Field>
  )

  const authTab = (
    <div className="jdf-fields">
      <Segmented value={authType} onChange={changeAuthType} options={authOptions} disabled={disabled} ariaLabel={t('auth.type')} size="sm" />

      {authType === 'None' && <p className="http-empty">{t('auth.none')}</p>}
      {(authType === 'Digest' || authType === 'Ntlm') && <Note tone="warning">{t('auth.unsupported', { type: authType })}</Note>}

      {authType === 'Basic' && (
        <FieldGrid>
          {textField('credential', t('auth.username'), undefined, t('auth.secretRefOk', { secretRef: SECRET_REF }))}
          {secretField('secret', t('auth.password'))}
        </FieldGrid>
      )}

      {authType === 'Bearer' && (
        <>
          {secretField('credential', t('auth.token'))}
          <FieldGrid>
            {textField('authorizationPrefix', t('auth.prefix'), 'Bearer', t('auth.prefixHint'))}
          </FieldGrid>
        </>
      )}

      {authType === 'ApiKey' && (
        <>
          <FieldGrid>
            {textField('keyName', t('auth.keyName'), 'X-API-Key')}
            <Field label={t('auth.keyLocation')}>
              <Segmented
                size="sm"
                value={keyLocation}
                onChange={(v) => setAuth('keyLocation', v)}
                disabled={disabled}
                ariaLabel={t('auth.keyLocation')}
                options={[
                  { value: 'Header', label: t('auth.locations.Header'), icon: 'list_alt' },
                  { value: 'Query', label: t('auth.locations.Query'), icon: 'link' },
                  { value: 'Cookie', label: t('auth.locations.Cookie'), icon: 'cookie' },
                ]}
              />
            </Field>
          </FieldGrid>
          {secretField('credential', t('auth.keyValue'))}
          <small className="jdf-hint">{t(`auth.keyPreview.${keyLocation}`, { name: getAt(auth, 'keyName') || 'X-API-Key' })}</small>
        </>
      )}

      {authType === 'OAuth2' && (
        <>
          <Note>{t('auth.oauthNote')}</Note>
          <Field label={t('auth.grantType')}>
            <Segmented size="sm" value={grant} onChange={(v) => setAuth('grantType', v)} options={grantOptions} disabled={disabled} ariaLabel={t('auth.grantType')} />
          </Field>
          {grant === 'AuthorizationCode' && <Note tone="warning">{t('auth.authCodeUnsupported')}</Note>}
          {textField('tokenUrl', t('auth.tokenUrl'), 'https://auth.example.com/oauth/token')}
          <FieldGrid>
            {textField('clientId', t('auth.clientId'))}
            {secretField('clientSecret', t('auth.clientSecret'))}
          </FieldGrid>
          {grant === 'Password' && (
            <FieldGrid>
              {textField('credential', t('auth.username'))}
              {secretField('secret', t('auth.password'))}
            </FieldGrid>
          )}
          {grant === 'RefreshToken' && secretField('credential', t('auth.refreshToken'))}
          <Field label={t('auth.scopes')} hint={t('auth.scopesHint')} htmlFor={fid('auth-scopes')}>
            <ChipInput id={fid('auth-scopes')} value={getAt(auth, 'scopes')} onChange={(v) => setAuth('scopes', v)} placeholder={t('chipsPlaceholder')} disabled={disabled} />
          </Field>
        </>
      )}
    </div>
  )

  // ---- settings ---------------------------------------------------------------------------------------------------

  const followRedirects = get('followRedirects') !== false
  const ignoreSsl = get('ignoreSslErrors') === true
  const retry = isObject(get('retryPolicy')) ? get('retryPolicy') : null
  const validation = isObject(get('validation')) ? get('validation') : null
  const proxy = isObject(get('proxy')) ? get('proxy') : null
  const cert = isObject(get('clientCertificate')) ? get('clientCertificate') : null
  const certSource = certSourcePick ?? (cert && hasValue(getAt(cert, 'thumbprint')) && !hasValue(getAt(cert, 'certificateBase64')) ? 'store' : 'pfx')

  const requestSet = ['timeoutSeconds', 'followRedirects', 'maxRedirects', 'ignoreSslErrors', 'userAgent', 'acceptEncoding', 'cookies'].some(k => hasValue(get(k)))
  const resultSet = ['maxResponseLength', 'resultFormat', 'hideUrl'].some(k => hasValue(get(k)))
  const checksSet = hasValue(validation) || hasValue(get('errorRules'))

  const retryDelays = (() => {
    if (!retry) return null
    const max = getAt(retry, 'maxRetries') ?? 3
    if (!(max > 0)) return null
    const initial = getAt(retry, 'initialDelayMs') ?? 1000
    const cap = getAt(retry, 'maxDelayMs') ?? 30000
    const factor = getAt(retry, 'backoffMultiplier') ?? 2
    const list = []
    for (let a = 1; a <= Math.min(max, 6); a++) list.push(Math.min(Math.round(initial * Math.pow(factor, a - 1)), cap))
    const fmt = (ms) => (ms >= 1000 ? `${+(ms / 1000).toFixed(1)}s` : `${ms}ms`)
    return list.map(fmt).join(' → ') + (max > 6 ? ' → …' : '')
  })()

  const num = (path, opts = {}) => (
    <NumberInput
      id={opts.id}
      value={typeof get(path) === 'number' ? get(path) : undefined}
      onChange={(v) => set(path, v)}
      placeholder={opts.placeholder}
      suffix={opts.suffix}
      integer={opts.integer !== false}
      min={opts.min}
      disabled={disabled}
    />
  )

  const errorRuleRow = (rule, change) => {
    const setR = (key, value) => change(setAt(rule, [keyIn(rule, key)], value))
    return (
      <div className="jdf-fields">
        <Field label={t('checks.rule.statusCodes')} hint={t('checks.rule.statusCodesHint')}>
          <ChipInput value={getAt(rule, 'statusCodes')} onChange={(v) => setR('statusCodes', v)} itemType="integer" suggestions={ERROR_CODES} placeholder={t('chipsPlaceholder')} disabled={disabled} />
        </Field>
        <FieldGrid>
          <Field label={t('checks.rule.jsonPath')}>
            <TextInput value={getAt(rule, 'jsonPath')} onChange={(v) => setR('jsonPath', v)} placeholder="$.ok" mono disabled={disabled} />
          </Field>
          <Field label={t('checks.rule.value')}>
            <TextInput value={getAt(rule, 'value')} onChange={(v) => setR('value', v)} placeholder="false" mono disabled={disabled} />
          </Field>
          <Field label={t('checks.rule.messagePath')}>
            <TextInput value={getAt(rule, 'messagePath')} onChange={(v) => setR('messagePath', v)} placeholder="$.error.message" mono disabled={disabled} />
          </Field>
          <div className="jdf-field">
            <Switch checked={getAt(rule, 'permanent') === true} onChange={(v) => setR('permanent', v || undefined)} label={t('checks.rule.permanent')} hint={t('checks.rule.permanentHint')} disabled={disabled} />
          </div>
        </FieldGrid>
      </div>
    )
  }

  const settingsTab = (
    <div className="jdf-fields">
      <Section title={t('settings.request')} icon="send" defaultOpen={requestSet} badge={<SetDot on={requestSet} title={t('isSet')} />} hint={t('settings.requestHint')}>
        <FieldGrid>
          <Field label={t('settings.timeout')} htmlFor={fid('timeout')}>
            {num('timeoutSeconds', { id: fid('timeout'), placeholder: '30', suffix: 's', min: 1 })}
          </Field>
          <Field label={t('settings.userAgent')} htmlFor={fid('ua')}>
            <TextInput id={fid('ua')} value={get('userAgent')} onChange={(v) => set('userAgent', v)} placeholder={DEFAULT_USER_AGENT} mono disabled={disabled} />
          </Field>
          <div className="jdf-field">
            <Switch checked={followRedirects} onChange={(v) => setMany([['followRedirects', v ? undefined : false], ...(v ? [] : [['maxRedirects', undefined]])])} label={t('settings.followRedirects')} disabled={disabled} />
          </div>
          {followRedirects ? (
            <Field label={t('settings.maxRedirects')} htmlFor={fid('maxred')}>
              {num('maxRedirects', { id: fid('maxred'), placeholder: '5', min: 0 })}
            </Field>
          ) : <div />}
          <div className={`jdf-field is-span${ignoreSsl ? ' http-danger' : ''}`}>
            <Switch checked={ignoreSsl} onChange={(v) => set('ignoreSslErrors', v || undefined)} label={t('settings.ignoreSsl')} hint={t('settings.ignoreSslHint')} disabled={disabled} />
          </div>
          <Field label={t('settings.acceptEncoding')} span htmlFor={fid('ae')}>
            <ChipInput id={fid('ae')} value={get('acceptEncoding')} onChange={(v) => set('acceptEncoding', v)} suggestions={ACCEPT_ENCODINGS} placeholder="gzip, deflate, br" disabled={disabled} />
          </Field>
        </FieldGrid>
        <Field label={t('settings.cookies')} hint={t('settings.cookiesHint')}>
          <KeyValueEditor value={isObject(get('cookies')) ? get('cookies') : undefined} onChange={(v) => set('cookies', v)} keyPlaceholder={t('params.name')} valuePlaceholder={t('params.value')} disabled={disabled} />
        </Field>
      </Section>

      <Section title={t('settings.retry')} icon="replay" defaultOpen={!!retry} badge={<SetDot on={!!retry} title={t('isSet')} />} hint={t('settings.retryHint')}>
        <Switch
          checked={!!retry}
          onChange={(v) => set('retryPolicy', v ? { maxRetries: 3 } : undefined)}
          label={t('settings.retryEnabled')}
          hint={retry ? t('settings.retryOn') : t('settings.retryOff')}
          disabled={disabled}
        />
        {retry && (
          <>
            <FieldGrid>
              <Field label={t('settings.maxRetries')} htmlFor={fid('maxretries')}>
                {num(['retryPolicy', 'maxRetries'], { id: fid('maxretries'), placeholder: '3', min: 0 })}
              </Field>
              <Field label={t('settings.backoff')} htmlFor={fid('backoff')}>
                {num(['retryPolicy', 'backoffMultiplier'], { id: fid('backoff'), placeholder: '2', integer: false, suffix: '×' })}
              </Field>
              <Field label={t('settings.initialDelay')} htmlFor={fid('initdelay')}>
                {num(['retryPolicy', 'initialDelayMs'], { id: fid('initdelay'), placeholder: '1000', suffix: 'ms', min: 0 })}
              </Field>
              <Field label={t('settings.maxDelay')} htmlFor={fid('maxdelay')}>
                {num(['retryPolicy', 'maxDelayMs'], { id: fid('maxdelay'), placeholder: '30000', suffix: 'ms', min: 0 })}
              </Field>
              <Field label={t('settings.retryCodes')} span hint={t('settings.retryCodesHint')} htmlFor={fid('retrycodes')}>
                <ChipInput id={fid('retrycodes')} value={retry ? getAt(retry, 'retryOnStatusCodes') : undefined} onChange={(v) => set(['retryPolicy', 'retryOnStatusCodes'], v)} itemType="integer" suggestions={RETRY_CODES} placeholder="408, 429, 500, 502, 503, 504" disabled={disabled} />
              </Field>
              <div className="jdf-field">
                <Switch checked={retry ? getAt(retry, 'retryOnTimeout') !== false : true} onChange={(v) => set(['retryPolicy', 'retryOnTimeout'], v ? undefined : false)} label={t('settings.retryOnTimeout')} disabled={disabled} />
              </div>
              <div className="jdf-field">
                <Switch checked={retry ? getAt(retry, 'retryOnConnectionError') !== false : true} onChange={(v) => set(['retryPolicy', 'retryOnConnectionError'], v ? undefined : false)} label={t('settings.retryOnConnectionError')} disabled={disabled} />
              </div>
            </FieldGrid>
          </>
        )}
        {retryDelays && <small className="jdf-hint http-delays"><Icon name="schedule" size={14} />{t('settings.delays', { delays: retryDelays })}</small>}
      </Section>

      <Section title={t('settings.checks')} icon="rule" defaultOpen={checksSet} badge={<SetDot on={checksSet} title={t('isSet')} />} hint={t('settings.checksHint')}>
        <FieldGrid>
          <Field label={t('checks.expectedStatus')} span hint={t('checks.expectedStatusHint')} htmlFor={fid('expected')}>
            <ChipInput id={fid('expected')} value={validation ? getAt(validation, 'expectedStatusCodes') : undefined} onChange={(v) => set(['validation', 'expectedStatusCodes'], v)} itemType="integer" suggestions={OK_CODES} placeholder="200, 201, 204" disabled={disabled} />
          </Field>
          <Field label={t('checks.bodyContains')} htmlFor={fid('contains')}>
            <TextInput id={fid('contains')} value={validation ? getAt(validation, 'bodyContains') : undefined} onChange={(v) => set(['validation', 'bodyContains'], v)} disabled={disabled} />
          </Field>
          <Field label={t('checks.bodyNotContains')} htmlFor={fid('notcontains')}>
            <TextInput id={fid('notcontains')} value={validation ? getAt(validation, 'bodyNotContains') : undefined} onChange={(v) => set(['validation', 'bodyNotContains'], v)} disabled={disabled} />
          </Field>
          <Field label={t('checks.jsonPath')} htmlFor={fid('jp')}>
            <TextInput id={fid('jp')} value={validation ? getAt(validation, 'jsonPathExpression') : undefined} onChange={(v) => set(['validation', 'jsonPathExpression'], v)} placeholder="$.data.status" mono disabled={disabled} />
          </Field>
          <Field label={t('checks.jsonPathValue')} htmlFor={fid('jpv')} hint={t('checks.jsonPathValueHint')}>
            <TextInput id={fid('jpv')} value={validation ? getAt(validation, 'jsonPathExpectedValue') : undefined} onChange={(v) => set(['validation', 'jsonPathExpectedValue'], v)} placeholder="ok" mono disabled={disabled} />
          </Field>
          {validation && hasValue(getAt(validation, 'maxResponseTimeMs')) && (
            <Field label={t('checks.maxTime')} htmlFor={fid('maxtime')} hint={t('checks.maxTimeUnused')}>
              {num(['validation', 'maxResponseTimeMs'], { id: fid('maxtime'), suffix: 'ms', min: 0 })}
            </Field>
          )}
          <Field label={t('checks.maxSize')} htmlFor={fid('maxsize')}>
            {num(['validation', 'maxResponseSizeBytes'], { id: fid('maxsize'), suffix: 'B', min: 0 })}
          </Field>
        </FieldGrid>
        {validation && !hasValue(getAt(validation, 'expectedStatusCodes')) && <Note tone="warning">{t('checks.noStatusWarning')}</Note>}
        <Field label={t('checks.requiredHeaders')} hint={t('checks.requiredHeadersHint')}>
          <KeyValueEditor value={validation && isObject(getAt(validation, 'requiredHeaders')) ? getAt(validation, 'requiredHeaders') : undefined} onChange={(v) => set(['validation', 'requiredHeaders'], v)} keyPlaceholder={t('headers.name')} valuePlaceholder={t('headers.value')} suggestions={['Content-Type', 'ETag', 'Cache-Control', 'Location', 'X-Request-Id']} disabled={disabled} />
        </Field>
        <Field label={t('checks.errorRules')} hint={t('checks.errorRulesHint')}>
          <ObjectList value={Array.isArray(get('errorRules')) ? get('errorRules') : undefined} onChange={(v) => set('errorRules', v)} disabled={disabled} itemLabel={t('checks.rule.item')} renderItem={errorRuleRow} />
        </Field>
      </Section>

      <Section title={t('settings.result')} icon="output" defaultOpen={resultSet} badge={<SetDot on={resultSet} title={t('isSet')} />} hint={t('settings.resultHint')}>
        <FieldGrid>
          <Field label={t('settings.resultFormat')} hint={t(`settings.resultFormats.${normEnum(get('resultFormat'), ['Envelope', 'Body'], 'Envelope')}Hint`)}>
            <Segmented
              size="sm"
              value={normEnum(get('resultFormat'), ['Envelope', 'Body'], 'Envelope')}
              onChange={(v) => set('resultFormat', v === 'Envelope' ? undefined : v)}
              disabled={disabled}
              ariaLabel={t('settings.resultFormat')}
              options={[{ value: 'Envelope', label: t('settings.resultFormats.Envelope') }, { value: 'Body', label: t('settings.resultFormats.Body') }]}
            />
          </Field>
          <Field label={t('settings.maxResponseLength')} htmlFor={fid('maxlen')} hint={t('settings.maxResponseLengthHint')}>
            {num('maxResponseLength', { id: fid('maxlen'), placeholder: '10000', suffix: t('settings.chars'), min: 0 })}
          </Field>
          <div className="jdf-field is-span">
            <Switch checked={get('hideUrl') === true} onChange={(v) => set('hideUrl', v || undefined)} label={t('settings.hideUrl')} hint={t('settings.hideUrlHint')} disabled={disabled} />
          </div>
        </FieldGrid>
      </Section>

      <Section title={t('settings.proxy')} icon="lan" defaultOpen={!!proxy} badge={<SetDot on={!!proxy} title={t('isSet')} />} hint={t('settings.proxyHint')}>
        <FieldGrid>
          <Field label={t('settings.proxyUrl')} span htmlFor={fid('proxyurl')} required={!!proxy}>
            <TextInput id={fid('proxyurl')} value={proxy ? getAt(proxy, 'url') : undefined} onChange={(v) => set(['proxy', 'url'], v)} placeholder="http://proxy.company.com:8080" mono disabled={disabled} />
          </Field>
          <Field label={t('settings.proxyUser')} htmlFor={fid('proxyuser')}>
            <TextInput id={fid('proxyuser')} value={proxy ? getAt(proxy, 'username') : undefined} onChange={(v) => set(['proxy', 'username'], v)} mono disabled={disabled} />
          </Field>
          <Field label={t('settings.proxyPassword')} htmlFor={fid('proxypw')} hint={secretHint}>
            <SecretInput id={fid('proxypw')} value={proxy ? getAt(proxy, 'password') : undefined} onChange={(v) => set(['proxy', 'password'], v)} disabled={disabled} />
          </Field>
          <Field label={t('settings.bypass')} span htmlFor={fid('bypass')}>
            <ChipInput id={fid('bypass')} value={proxy ? getAt(proxy, 'bypassList') : undefined} onChange={(v) => set(['proxy', 'bypassList'], v)} placeholder="localhost, *.internal.com" disabled={disabled} />
          </Field>
        </FieldGrid>
        {proxy && !hasValue(getAt(proxy, 'url')) && <small className="jdf-error">{t('settings.proxyUrlRequired')}</small>}
      </Section>

      <Section title={t('settings.cert')} icon="verified_user" defaultOpen={!!cert} badge={<SetDot on={!!cert} title={t('isSet')} />} hint={t('settings.certHint')}>
        <Segmented
          size="sm"
          value={certSource}
          disabled={disabled}
          ariaLabel={t('settings.certSource')}
          options={[{ value: 'pfx', label: t('settings.certPfx'), icon: 'upload_file' }, { value: 'store', label: t('settings.certStore'), icon: 'inventory_2' }]}
          onChange={(v) => {
            if (v === certSource) return
            setCertSourcePick(v)
            if (!cert) return
            // The worker reads the PFX first; switching clears the other source so the choice is what runs.
            set('clientCertificate', v === 'store'
              ? setAt(setAt(cert, 'certificateBase64', undefined), 'password', undefined)
              : setAt(setAt(cert, 'thumbprint', undefined), 'storeLocation', undefined))
          }}
        />
        {certSource === 'pfx' ? (
          <>
            <Field label={t('settings.certBase64')} htmlFor={fid('pfx')}>
              <TextArea id={fid('pfx')} value={cert ? getAt(cert, 'certificateBase64') : undefined} onChange={(v) => set(['clientCertificate', 'certificateBase64'], v)} rows={3} disabled={disabled} />
            </Field>
            <FieldGrid>
              <Field label={t('settings.certPassword')} htmlFor={fid('pfxpw')} hint={secretHint}>
                <SecretInput id={fid('pfxpw')} value={cert ? getAt(cert, 'password') : undefined} onChange={(v) => set(['clientCertificate', 'password'], v)} disabled={disabled} />
              </Field>
            </FieldGrid>
          </>
        ) : (
          <FieldGrid>
            <Field label={t('settings.thumbprint')} htmlFor={fid('thumb')}>
              <TextInput id={fid('thumb')} value={cert ? getAt(cert, 'thumbprint') : undefined} onChange={(v) => set(['clientCertificate', 'thumbprint'], v)} mono disabled={disabled} />
            </Field>
            <Field label={t('settings.storeLocation')}>
              <Segmented
                size="sm"
                value={normEnum(cert ? getAt(cert, 'storeLocation') : undefined, ['CurrentUser', 'LocalMachine'], 'CurrentUser')}
                onChange={(v) => set(['clientCertificate', 'storeLocation'], v === 'CurrentUser' ? undefined : v)}
                disabled={disabled}
                ariaLabel={t('settings.storeLocation')}
                options={[{ value: 'CurrentUser', label: t('settings.currentUser') }, { value: 'LocalMachine', label: t('settings.localMachine') }]}
              />
            </Field>
          </FieldGrid>
        )}
      </Section>

      {extraSchema && (
        <Section title={t('settings.other')} icon="more_horiz" defaultOpen={false}>
          <SchemaFields schema={extraSchema} data={data} onChange={onChange} disabled={disabled} exclude={Object.keys(extraSchema.properties).filter(k => KNOWN_KEYS.includes(k.charAt(0).toLowerCase() + k.slice(1)))} />
        </Section>
      )}
    </div>
  )

  const bodies = { params: paramsTab, headers: headersTab, body: bodyTab, auth: authTab, settings: settingsTab }

  return (
    <div className="http-form">
      {requestBar}
      <FormTabs tabs={tabs} active={tab} onChange={setTab}>
        {bodies[tab]}
      </FormTabs>
    </div>
  )
}

HttpRequestForm.propTypes = {
  schema: PropTypes.object.isRequired,
  data: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default HttpRequestForm

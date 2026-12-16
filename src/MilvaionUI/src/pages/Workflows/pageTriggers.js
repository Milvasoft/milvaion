/** Helpers for the page triggers of a workflow: a public form and a public chat. */

import { t } from '../../i18n'
import { basePath, configuredApiUrl } from '../../services/runtimeConfig'
import { CONDITION_OPS, cleanLayout } from './formLayout'

export const PAGE_KINDS = ['Form', 'Chat']

/** Whether a kind is a public page (opened with a token, like a webhook). */
export const isPageKind = (kind) => PAGE_KINDS.includes(kind)

/** The texts of the settings of each kind, with their longest lengths as the API allows them. */
export const PAGE_TEXTS = {
  Form: { title: 200, description: 2000, submitLabel: 50, successMessage: 1000 },
  Chat: { title: 200, description: 2000, welcome: 1000, placeholder: 200 },
}

/** The input fields of a chat, with the names the API uses when they are left empty. */
export const CHAT_FIELDS = { messageField: 'message', sessionField: 'session', replyField: 'text' }

const FIELD_PATTERN = /^[A-Za-z0-9_-]{1,64}$/
const RESULT_PATH_PATTERN = /^[A-Za-z0-9_-]{1,64}(\.[A-Za-z0-9_-]{1,64}){0,9}$/
const ORIGIN_PATTERN = /^https?:\/\/[a-z0-9.-]+(:\d{1,5})?$/
const MAX_ORIGINS = 20

/** The empty form of a page trigger. */
export function defaultPageForm(kind) {
  return {
    name: '',
    kind,
    isEnabled: true,
    rateLimitPerMinute: '60',
    // A chat waits for its reply; the API's default is a minute.
    responseTimeoutSeconds: kind === 'Chat' ? '60' : '',
    title: '',
    description: '',
    submitLabel: '',
    successMessage: '',
    welcome: '',
    placeholder: '',
    messageField: '',
    sessionField: '',
    replyField: '',
    allowedOrigins: '',
    // Form: steps, sections and columns; null shows one field a row.
    layout: null,
    waitForResult: false,
    resultPath: '',
  }
}

/** The layout as it was saved, with the comparisons named as the designer names them. */
function layoutFromConfig(layout) {
  if (!layout?.steps?.length) return null

  const copy = JSON.parse(JSON.stringify(layout))

  for (const step of copy.steps) {
    step.sections = step.sections ?? []

    for (const section of step.sections) {
      section.fields = section.fields ?? []

      for (const field of section.fields) {
        if (field.showWhen) field.showWhen.op = CONDITION_OPS.find(op => op.toLowerCase() === String(field.showWhen.op ?? '').toLowerCase()) ?? 'equals'
        if (field.showWhen && field.showWhen.value !== undefined && field.showWhen.value !== null && typeof field.showWhen.value !== 'string') field.showWhen.value = JSON.stringify(field.showWhen.value)
      }
    }
  }

  return copy
}

const toText = (value) => (value === null || value === undefined ? '' : String(value))

/** The form of a saved page trigger. */
export function pageFormFromTrigger(trigger) {
  const form = defaultPageForm(trigger.kind)
  const config = trigger.config ?? {}

  form.name = trigger.name ?? ''
  form.isEnabled = trigger.isEnabled !== false
  form.rateLimitPerMinute = toText(trigger.rateLimitPerMinute ?? 60)
  form.responseTimeoutSeconds = toText(trigger.responseTimeoutSeconds)

  for (const key of [...Object.keys(PAGE_TEXTS[trigger.kind] ?? {}), ...(trigger.kind === 'Chat' ? Object.keys(CHAT_FIELDS) : [])]) {
    form[key] = toText(config[key])
  }

  form.allowedOrigins = (config.allowedOrigins ?? []).join('\n')

  if (trigger.kind === 'Form') {
    form.layout = layoutFromConfig(config.layout)
    form.waitForResult = config.waitForResult === true
    form.resultPath = toText(config.resultPath)
  }

  return form
}

/** The origins of a text, one a line (or separated by commas or spaces), as the API keeps them. */
export function parseOrigins(text) {
  return [...new Set((text ?? '').split(/[\s,]+/).map(o => o.trim().replace(/\/+$/, '').toLowerCase()).filter(Boolean))]
}

const fail = (key, values) => ({ error: t(`workflows:triggers.errors.${key}`, values) })
const designerFail = (key, values) => ({ error: t(`formDesigner:errors.${key}`, values) })

/**
 * The trigger as the API takes it, or `{ error }`:
 * `{ name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, config }`.
 */
export function pageTriggerPayload(form) {
  const name = form.name?.trim() ?? ''

  if (!name) return fail('nameRequired')
  if (name.length > 100) return fail('nameTooLong')

  const rate = Number(form.rateLimitPerMinute)

  if (!(Number.isInteger(rate) && rate >= 1 && rate <= 10000)) return fail('rate')

  // A chat waits for its run, and a form that shows its result; other forms answer once the run has started.
  const waits = form.kind === 'Chat' || (form.kind === 'Form' && form.waitForResult === true)
  const waitText = waits ? toText(form.responseTimeoutSeconds).trim() : ''
  const wait = waitText === '' ? null : Number(waitText)

  if (wait !== null && !(Number.isInteger(wait) && wait >= 1 && wait <= 60)) return fail('wait')

  const config = pageConfigFromForm(form)

  if (config.error) return config

  return {
    value: { name, kind: form.kind, isEnabled: form.isEnabled !== false, rateLimitPerMinute: rate, responseTimeoutSeconds: wait, config: config.value },
  }
}

/** The settings of a page trigger, or `{ error }`. Empty texts are left out, so the page uses its defaults. */
export function pageConfigFromForm(form) {
  const texts = PAGE_TEXTS[form.kind]

  if (!texts) return fail('kind')

  const config = {}

  for (const [key, max] of Object.entries(texts)) {
    const value = toText(form[key]).trim()

    if (value.length > max) return fail('pageText', { field: t(`workflows:triggers.page.${key}`), max })
    if (value) config[key] = value
  }

  if (form.kind === 'Chat') {
    for (const key of Object.keys(CHAT_FIELDS)) {
      const value = toText(form[key]).trim()

      if (value && !FIELD_PATTERN.test(value)) return fail('pageField', { field: t(`workflows:triggers.page.${key}`) })
      if (value) config[key] = value
    }

    if ((config.messageField ?? CHAT_FIELDS.messageField) === (config.sessionField ?? CHAT_FIELDS.sessionField)) return fail('sameFields')
  }

  if (form.kind === 'Form') {
    const layout = cleanLayout(form.layout)

    if (layout.error) return designerFail(layout.error, layout.values)
    if (layout.value) config.layout = layout.value

    if (form.waitForResult === true) {
      config.waitForResult = true

      const path = toText(form.resultPath).trim()

      if (path && !RESULT_PATH_PATTERN.test(path)) return designerFail('resultPath')
      if (path) config.resultPath = path
    }
  }

  const origins = parseOrigins(form.allowedOrigins)

  if (origins.length > MAX_ORIGINS) return fail('originCount', { max: MAX_ORIGINS })

  const wrong = origins.find(o => !ORIGIN_PATTERN.test(o))

  if (wrong) return fail('origin', { origin: wrong })

  config.allowedOrigins = origins

  return { value: config }
}

/**
 * The address of a page: on this dashboard (the API answers its path, /f/{token} or /c/{token}, as a route of the
 * dashboard). An absolute address is used as it is.
 */
export function pageUrl(path, origin = window.location.origin, base = basePath()) {
  if (!path) return ''
  if (/^https?:\/\//i.test(path)) return path

  const relative = path.startsWith('/') ? path : `/${path}`

  return `${origin}${relative.startsWith(`${base}/`) ? '' : base}${relative}`
}

const attribute = (value) => String(value).replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;')

/**
 * The tag a site puts in its pages to show the chat as a floating button. The script lives next to the dashboard;
 * when the API is on another address than the dashboard, the tag says where it is.
 */
export function embedSnippet({ token, title, origin = window.location.origin, base = basePath(), apiUrl = configuredApiUrl() }) {
  const attributes = [`src="${attribute(`${origin}${base}/milvaion-chat.js`)}"`, `data-token="${attribute(token)}"`]

  if (title) attributes.push(`data-title="${attribute(title)}"`)
  if (apiUrl) attributes.push(`data-api="${attribute(apiUrl)}"`)

  return `<script ${attributes.join(' ')} async></script>`
}

/** A few words on a page trigger for the list: its title and the sites it may be used from. */
export function pageSource(trigger) {
  const config = trigger.config ?? {}
  const origins = config.allowedOrigins ?? []
  const where = origins.length ? origins.join(', ') : t('workflows:triggers.page.anySite')

  return config.title ? `${config.title} · ${where}` : where
}

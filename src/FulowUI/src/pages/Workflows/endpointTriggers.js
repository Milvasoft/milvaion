/** Helpers for the endpoint triggers of a workflow: the workflow served as an HTTP endpoint of its project. */

import { t } from '../../i18n'
import { apiPublicUrl } from '../../services/runtimeConfig'
import { getProjectState, currentProjectSlug } from '../../services/projectState'

export const ENDPOINT_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE']

/** Methods whose request carries a JSON body. */
export const BODY_METHODS = ['POST', 'PUT', 'PATCH']

/** Where the endpoints of a project are served, under the API's address. */
export const ENDPOINTS_PATH = '/api/v1/endpoints'

const SEGMENT_PATTERN = /^([A-Za-z0-9._-]{1,64}|\{[A-Za-z_][A-Za-z0-9_]{0,63}\})$/
const FIELD_PATTERN = /^[A-Za-z0-9_-]{1,64}$/
const MAX_SEGMENTS = 10

/** The empty form of an endpoint trigger. */
export function defaultEndpointForm() {
  return {
    name: '',
    kind: 'Endpoint',
    isEnabled: true,
    rateLimitPerMinute: '60',
    responseTimeoutSeconds: '30',
    secretName: '',
    method: 'POST',
    path: '',
    summary: '',
    responseField: '',
  }
}

const toText = (value) => (value === null || value === undefined ? '' : String(value))

/** The form of a saved endpoint trigger. */
export function endpointFormFromTrigger(trigger) {
  const config = trigger.config ?? {}

  return {
    ...defaultEndpointForm(),
    name: trigger.name ?? '',
    isEnabled: trigger.isEnabled !== false,
    rateLimitPerMinute: toText(trigger.rateLimitPerMinute ?? 60),
    responseTimeoutSeconds: toText(trigger.responseTimeoutSeconds),
    secretName: trigger.secretName ?? '',
    method: config.method ?? 'POST',
    path: config.path ?? '',
    summary: config.summary ?? '',
    responseField: config.responseField ?? '',
  }
}

/** The path as the API keeps it: trimmed, without slashes around it. */
export const normalizePath = (path) => toText(path).trim().replace(/^\/+|\/+$/g, '')

/** The parameters of a path, such as ["id"] for orders/{id}. */
export const pathParameters = (path) => normalizePath(path).split('/').filter(s => s.startsWith('{')).map(s => s.slice(1, -1))

/**
 * What is wrong with a path, as an error key of workflows:triggers.errors, or null. The same rules as the API:
 * at most 200 characters and 10 segments, each fixed text or a {parameter} used once, starting with fixed text.
 */
export function endpointPathError(path) {
  const value = normalizePath(path)

  if (!value || value.length > 200) return 'endpointPath'

  const segments = value.split('/').filter(Boolean)

  if (segments.length > MAX_SEGMENTS || segments.some(s => !SEGMENT_PATTERN.test(s))) return 'endpointSegments'

  const parameters = segments.filter(s => s.startsWith('{'))

  if (new Set(parameters).size !== parameters.length) return 'endpointParameterTwice'
  if (segments[0].startsWith('{')) return 'endpointFixedStart'

  return null
}

const fail = (key, values) => ({ error: t(`workflows:triggers.errors.${key}`, values) })

/**
 * The trigger as the API takes it, or `{ error }`:
 * `{ name, kind, isEnabled, rateLimitPerMinute, responseTimeoutSeconds, secretName, config }`.
 */
export function endpointTriggerPayload(form) {
  const name = form.name?.trim() ?? ''

  if (!name) return fail('nameRequired')
  if (name.length > 100) return fail('nameTooLong')

  const rate = Number(form.rateLimitPerMinute)

  if (!(Number.isInteger(rate) && rate >= 1 && rate <= 10000)) return fail('rate')

  const waitText = toText(form.responseTimeoutSeconds).trim()
  const wait = waitText === '' ? null : Number(waitText)

  if (wait !== null && !(Number.isInteger(wait) && wait >= 1 && wait <= 60)) return fail('wait')

  const method = toText(form.method).trim().toUpperCase()

  if (!ENDPOINT_METHODS.includes(method)) return fail('endpointMethod')

  const pathError = endpointPathError(form.path)

  if (pathError) return fail(pathError)

  const summary = toText(form.summary).trim()

  if (summary.length > 200) return fail('pageText', { field: t('workflows:triggers.endpoint.summary'), max: 200 })

  const responseField = toText(form.responseField).trim()

  if (responseField && !FIELD_PATTERN.test(responseField)) return fail('pageField', { field: t('workflows:triggers.endpoint.responseField') })

  const config = { method, path: normalizePath(form.path) }

  if (summary) config.summary = summary
  if (responseField) config.responseField = responseField

  return {
    value: {
      name,
      kind: 'Endpoint',
      isEnabled: form.isEnabled !== false,
      rateLimitPerMinute: rate,
      responseTimeoutSeconds: wait,
      secretName: toText(form.secretName).trim() || null,
      config,
    },
  }
}

/** The slug of the project the dashboard works in; "default" while projects are off. */
export function projectSlug(state = getProjectState()) {
  return state.current?.slug || currentProjectSlug() || 'default'
}

/** The address an endpoint answers on. Parameters keep their braces, for the caller to fill in. */
export function endpointUrl(path, slug = projectSlug(), toPublic = apiPublicUrl) {
  return toPublic(`${ENDPOINTS_PATH}/${encodeURIComponent(slug)}/${normalizePath(path)}`)
}

/** The address of the OpenAPI document of the project's endpoints, read with the dashboard's own sign-in. */
export const openApiUrl = (toPublic = apiPublicUrl) => toPublic(`${ENDPOINTS_PATH}/openapi.json`)

/** The file name the OpenAPI document is saved as. */
export const openApiFileName = (slug = projectSlug()) => `${slug}-endpoints.openapi.json`

/** A curl command that calls the endpoint, with the key when the trigger has a secret. */
export function endpointCurl({ url, method, secured }) {
  const verb = ENDPOINT_METHODS.includes(method) ? method : 'POST'
  const parts = [`curl -X ${verb} '${url}'`]

  if (secured) parts.push(`-H "Authorization: Bearer $KEY"`)
  if (BODY_METHODS.includes(verb)) parts.push(`-H 'Content-Type: application/json'`, `-d '{}'`)

  return parts.join(' \\\n  ')
}

/** Method and path, for the list. */
export function endpointSource(trigger) {
  const config = trigger.config ?? {}

  return `${config.method ?? 'POST'} /${normalizePath(config.path)}`
}

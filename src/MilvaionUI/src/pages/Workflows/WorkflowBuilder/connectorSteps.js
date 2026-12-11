import { t } from '../../../i18n'
import { jobDataFor, sampleInput } from '../../Connectors/connectorModel'
import { inlineConfig, inlineTaskOf } from './inlineTasks'

/**
 * App steps: an inline Task on the HTTP worker whose job data calls a connector action,
 * `{ connector: { connection, action, version }, input }`. The API turns that into the request when it
 * dispatches the job (docs/v2/connectors.md). The palette lists every connector of the catalog as an app;
 * picking one makes such a step with the connector's first action. No React in here.
 */

/** The job of the HTTP worker that runs connector actions. */
export const HTTP_JOB_TYPE = 'HttpRequestSenderJob'

const APP_PREFIX = 'app:'

/** The id of an app in the palette. */
export const appTypeId = (key) => `${APP_PREFIX}${key}`

/** Whether a palette id names an app. */
export const isAppTypeId = (id) => typeof id === 'string' && id.startsWith(APP_PREFIX)

/**
 * The worker that runs connector actions: the first one, not external, whose jobs include the HTTP job.
 * Empty when none is online; the step panel then asks for one.
 */
export function httpWorkerOf(workers) {
  const worker = (workers ?? []).find(w => !w?.metadata?.isExternal && (w?.jobNames ?? []).includes(HTTP_JOB_TYPE))

  return worker?.workerId ?? ''
}

/**
 * A palette entry for each connector of the catalog (`GET /connectors`), by name. The texts are the
 * connector's own; only the category follows the language in use.
 */
export function appTypes(catalog) {
  return (catalog ?? [])
    .map(entry => entry?.definition)
    .filter(definition => definition?.key && (definition.actions ?? []).length > 0)
    .sort((a, b) => (a.name || a.key).localeCompare(b.name || b.key))
    .map(definition => ({
      id: appTypeId(definition.key),
      value: 0,
      categoryId: 'apps',
      className: 'step',
      icon: definition.icon || 'extension',
      service: definition.key,
      keywords: [definition.key, ...(definition.actions ?? []).flatMap(a => [a.name, a.title])].filter(Boolean).join(' '),
      keyBase: definition.name || definition.key,
      label: definition.name || definition.key,
      description: definition.description || '',
      defaultName: definition.name || definition.key,
      app: definition,
      get category() { return t('builder:catalog.categories.apps') },
    }))
}

/** The job data of an app step that calls `action` of the connector, with the action's required inputs empty. */
export function appJobData(definition, actionName, connection = '') {
  const action = (definition?.actions ?? []).find(a => a.name === actionName) ?? definition?.actions?.[0]

  return jobDataFor(connection, action?.name ?? '', definition?.version ?? 1, sampleInput(action?.inputSchema))
}

/** What a new app step starts with: the HTTP worker, and job data that calls the connector's first action. */
export function appStepFields(definition, workers) {
  return {
    config: inlineConfig(httpWorkerOf(workers), HTTP_JOB_TYPE),
    inputText: JSON.stringify(appJobData(definition), null, 2),
  }
}

function parseObject(text) {
  if (typeof text !== 'string' || !text.trim()) return null

  try {
    const value = JSON.parse(text)

    return value && typeof value === 'object' && !Array.isArray(value) ? value : null
  } catch {
    return null
  }
}

/**
 * The connector call of a step, `{ connection, action, version, input, data }`, or null when the step
 * is not an inline HTTP Task with a `connector` object in its job data.
 */
export function connectorCallOf(step) {
  if (inlineTaskOf(step)?.jobType !== HTTP_JOB_TYPE) return null

  const data = parseObject(step.inputText)
  const connector = data?.connector

  if (!connector || typeof connector !== 'object' || Array.isArray(connector)) return null

  return {
    connection: typeof connector.connection === 'string' ? connector.connection : '',
    action: typeof connector.action === 'string' ? connector.action : '',
    version: Number.isInteger(connector.version) ? connector.version : null,
    input: data.input && typeof data.input === 'object' && !Array.isArray(data.input) ? data.input : {},
    data,
  }
}

/**
 * The step with another connection or action. Another action starts from its own required inputs, since
 * the inputs of one action mean nothing to another; another connection keeps the input.
 */
export function withConnectorCall(step, { connection, action }, definition) {
  const call = connectorCallOf(step)

  if (!call) return step

  const data = { ...call.data, connector: { ...call.data.connector } }

  if (connection != null) data.connector.connection = connection

  if (action != null && action !== call.action) {
    const fresh = appJobData(definition, action)

    data.connector.action = fresh.connector.action
    data.connector.version = fresh.connector.version
    data.input = fresh.input
  }

  return { ...step, inputText: JSON.stringify(data, null, 2) }
}

/** The step with another input for its connector action; the connection and the action stay. */
export function withConnectorInput(step, input) {
  const call = connectorCallOf(step)

  if (!call) return step

  return { ...step, inputText: JSON.stringify({ ...call.data, input: input ?? {} }, null, 2) }
}

/** The connector key of a connection by name, from the project's connections. */
export const connectorKeyOf = (connections, name) => (connections ?? []).find(c => c.name === name)?.connectorKey ?? null

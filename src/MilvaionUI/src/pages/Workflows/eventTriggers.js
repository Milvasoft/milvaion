/** Helpers for the event triggers of a workflow: flow, polling, mail, queue, file, database changes and WebSockets. */

import { t } from '../../i18n'

export const TRIGGER_KINDS = ['Webhook', 'Endpoint', 'Form', 'Chat', 'Flow', 'Polling', 'Email', 'Queue', 'File', 'Database', 'WebSocket']
/** Kinds that are called (a webhook, an endpoint, a form, a chat) rather than watching for events themselves. */
export const CALLED_KINDS = ['Webhook', 'Endpoint', 'Form', 'Chat']
/** Kinds that start runs on events they watch for. */
export const EVENT_KINDS = TRIGGER_KINDS.filter(k => !CALLED_KINDS.includes(k))
export const FLOW_STATES = ['success', 'failure', 'timeout', 'cancelled', 'partial']
export const HTTP_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD']
export const BROKERS = ['rabbitmq', 'kafka', 'sqs', 'serviceBus', 'mqtt', 'nats', 'redisStreams', 'pubsub']
export const FILE_PROTOCOLS = ['sftp', 's3', 'azureBlob', 'gcs']
export const DB_OPERATIONS = ['insert', 'update', 'delete', 'truncate']
/** Kinds that hold a connection open and hand on what arrives: they share the batch and concurrency settings. */
export const STREAM_KINDS = ['Queue', 'Database', 'WebSocket']

/** Icon of a kind, for its badge. */
export const kindIcon = (kind) => ({
  Webhook: 'webhook',
  Endpoint: 'api',
  Form: 'assignment',
  Chat: 'chat',
  Flow: 'account_tree',
  Polling: 'sync',
  Email: 'mail',
  Queue: 'inbox',
  File: 'folder',
  Database: 'database',
  WebSocket: 'cable',
}[kind] ?? 'bolt')

/** The fields of the form of each kind, with their defaults as the form keeps them (texts, booleans, lists). */
const DEFAULTS = {
  Flow: { sourceType: 'job', sourceId: '', states: [] },
  Polling: {
    intervalSeconds: '60', source: 'http', url: '', method: 'GET', headers: [], secretHeaders: [], body: '', timeoutSeconds: '30',
    jobId: '', dedupeKey: '',
    connection: '', connectorTrigger: '', connectorAction: '', connectorInput: '', itemsPath: '', idPath: '',
  },
  Email: {
    host: '', port: '993', security: 'ssl', username: '', passwordSecret: '', folder: 'INBOX', fromContains: '', subjectContains: '',
    unseenOnly: true, afterProcessing: 'markRead', moveToFolder: '', intervalSeconds: '60', maxMessagesPerCheck: '20', includeHtml: true,
  },
  Queue: {
    broker: 'rabbitmq', connectionSecret: '', queue: '', subscription: '', bootstrapServers: '', groupId: '', username: '', saslMechanism: '',
    region: '', serviceUrl: '', url: '', stream: '', qos: '1', projectId: '',
    mode: 'perMessage', batchSize: '10', maxConcurrentRuns: '5', bodyFormat: 'json',
  },
  File: {
    protocol: 'sftp', host: '', port: '22', username: '', passwordSecret: '', privateKeySecret: '', connectionSecret: '', path: '', bucket: '', prefix: '',
    region: '', serviceUrl: '', accessKeyId: '', secretKeySecret: '', forcePathStyle: true, pattern: '*', recursive: false,
    intervalSeconds: '60', maxFilesPerCheck: '50', afterProcessing: 'none', moveTo: '',
  },
  Database: {
    engine: 'postgres', connectionSecret: '', tables: [], operations: [], publication: '', slot: '',
    mode: 'perMessage', batchSize: '10', maxConcurrentRuns: '5',
  },
  WebSocket: {
    url: '', headers: [], secretHeaders: [], initialMessages: [], subprotocol: '', reconnectMinSeconds: '1', reconnectMaxSeconds: '60',
    mode: 'perMessage', batchSize: '10', maxConcurrentRuns: '5', bodyFormat: 'json',
  },
}

const COMMON = { condition: '', inputTemplate: '' }

/** The empty form of a trigger of a kind. */
export function defaultEventForm(kind) {
  return { name: '', kind, isEnabled: true, rateLimitPerMinute: '60', ...COMMON, ...structuredClone(DEFAULTS[kind] ?? {}) }
}

const toRows = (object) => Object.entries(object ?? {}).map(([key, value]) => ({ key, value: value ?? '' }))

const toText = (value) => (value === null || value === undefined ? '' : String(value))

/** The form of a saved trigger. */
export function eventFormFromTrigger(trigger) {
  const form = defaultEventForm(trigger.kind)
  const config = trigger.config ?? {}

  form.name = trigger.name ?? ''
  form.isEnabled = trigger.isEnabled !== false
  form.rateLimitPerMinute = toText(trigger.rateLimitPerMinute ?? 60)
  form.condition = config.condition ?? ''
  form.inputTemplate = config.inputTemplate ? JSON.stringify(config.inputTemplate, null, 2) : ''

  if (trigger.kind === 'Polling') {
    const http = config.http ?? {}
    const connector = config.connector ?? {}

    Object.assign(form, {
      intervalSeconds: toText(config.intervalSeconds ?? 60),
      source: config.source ?? 'http',
      url: http.url ?? '',
      method: http.method ?? 'GET',
      headers: toRows(http.headers),
      secretHeaders: toRows(http.secretHeaders),
      body: http.body ?? '',
      timeoutSeconds: toText(http.timeoutSeconds ?? 30),
      jobId: config.jobId ?? '',
      dedupeKey: config.dedupeKey ?? '',
      connection: connector.connection ?? '',
      connectorTrigger: connector.trigger ?? '',
      connectorAction: connector.action ?? '',
      connectorInput: connector.input ? JSON.stringify(connector.input, null, 2) : '',
      itemsPath: connector.itemsPath ?? '',
      idPath: connector.idPath ?? '',
    })

    if (config.source === 'connector') form.timeoutSeconds = toText(connector.timeoutSeconds ?? 30)

    return form
  }

  if (trigger.kind === 'WebSocket') {
    form.headers = toRows(config.headers)
    form.secretHeaders = toRows(config.secretHeaders)
  }

  for (const key of Object.keys(DEFAULTS[trigger.kind] ?? {})) {
    if (config[key] === undefined || config[key] === null) continue
    if (trigger.kind === 'WebSocket' && (key === 'headers' || key === 'secretHeaders')) continue

    const fallback = DEFAULTS[trigger.kind][key]

    form[key] = typeof fallback === 'string' ? toText(config[key]) : Array.isArray(fallback) ? [...config[key]] : config[key]
  }

  return form
}

const fail = (key, values) => ({ error: t(`workflows:triggers.errors.${key}`, values) })

/** A whole number in a range, or undefined. */
function readInt(text, min, max) {
  const value = Number(text)

  return Number.isInteger(value) && value >= min && value <= max ? value : undefined
}

const blankToNull = (text) => (text?.trim() ? text.trim() : null)

function rowsToObject(rows) {
  const object = {}

  for (const row of rows ?? []) {
    const key = row.key?.trim()

    if (key) object[key] = row.value ?? ''
  }

  return object
}

/** Drops null and empty texts, so the API fills its defaults. */
function compact(object) {
  return Object.fromEntries(Object.entries(object).filter(([, value]) => value !== null && value !== undefined && value !== ''))
}

/**
 * The trigger as the API takes it, or `{ error }`: `{ name, kind, isEnabled, rateLimitPerMinute, config }`.
 * Only what the server needs to answer quickly is checked here; it checks everything again.
 */
export function eventTriggerPayload(form) {
  const name = form.name?.trim() ?? ''

  if (!name) return fail('nameRequired')
  if (name.length > 100) return fail('nameTooLong')

  const rate = readInt(form.rateLimitPerMinute, 1, 10000)

  if (rate === undefined) return fail('runRate')

  const config = eventConfigFromForm(form)

  if (config.error) return config

  return { value: { name, kind: form.kind, isEnabled: form.isEnabled !== false, rateLimitPerMinute: rate, config: config.value } }
}

const PATH_PATTERN = /^(\$\.)?[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*$/

/** The settings of a polling trigger that watches a connector action, or `{ error }`. */
function connectorPollingConfig(form, common, intervalSeconds) {
  if (!form.connection?.trim()) return fail('connection')

  const trigger = blankToNull(form.connectorTrigger)
  const action = trigger ? null : blankToNull(form.connectorAction)
  const itemsPath = blankToNull(form.itemsPath)
  const idPath = blankToNull(form.idPath)

  if (!trigger && !action) return fail('connectorAction')
  if (!trigger && !idPath) return fail('idPath')
  if ([itemsPath, idPath].some(p => p && !PATH_PATTERN.test(p))) return fail('path')

  let input = null

  if (form.connectorInput?.trim()) {
    try {
      input = JSON.parse(form.connectorInput)
    } catch {
      return fail('connectorInput')
    }

    if (!input || typeof input !== 'object' || Array.isArray(input)) return fail('connectorInput')
  }

  const timeoutSeconds = readInt(form.timeoutSeconds, 1, 120)

  if (timeoutSeconds === undefined) return fail('timeout')

  const connector = compact({ connection: form.connection.trim(), trigger, action, input, itemsPath, idPath, timeoutSeconds })

  return { value: compact({ ...common, intervalSeconds, source: 'connector', connector }) }
}

/** How a stream kind hands on what arrives: mode, batch size and concurrency, or `{ error }`. */
function streamSettings(form, maxBatch = 100) {
  const batchSize = readInt(form.batchSize, 1, maxBatch)
  const maxConcurrentRuns = readInt(form.maxConcurrentRuns, 1, 100)

  if (batchSize === undefined) return fail('batchSize', { max: maxBatch })
  if (maxConcurrentRuns === undefined) return fail('concurrency')

  return { value: { mode: form.mode, batchSize, maxConcurrentRuns } }
}

const MQTT_URL = /^mqtts?:\/\/\S+$/i
const NATS_URL = /^(nats|tls):\/\/\S+$/i
const WS_URL = /^wss?:\/\/\S+$/i
const NATS_NAME = /^[A-Za-z0-9_-]+$/
const PG_IDENTIFIER = /^[a-z][a-z0-9_]{0,62}$/
const TABLE_NAME = /^[A-Za-z_][A-Za-z0-9_$]*(\.[A-Za-z_][A-Za-z0-9_$]*)?$/

/** Header rows as an object of a request, or `{ error }` when a secret header names no secret. */
function headerObjects(form) {
  const secretHeaders = rowsToObject(form.secretHeaders)

  if (Object.values(secretHeaders).some(v => !v.trim())) return fail('secretHeader')

  return { headers: rowsToObject(form.headers), secretHeaders: Object.fromEntries(Object.entries(secretHeaders).map(([k, v]) => [k, v.trim()])) }
}

/** The settings of the form, or `{ error }`. */
export function eventConfigFromForm(form) {
  let inputTemplate = null

  if (form.inputTemplate?.trim()) {
    try {
      inputTemplate = JSON.parse(form.inputTemplate)
    } catch {
      return fail('inputTemplateJson')
    }

    if (!inputTemplate || typeof inputTemplate !== 'object' || Array.isArray(inputTemplate)) return fail('inputTemplateJson')
  }

  const condition = blankToNull(form.condition)

  if (condition && !/^\{\{[\s\S]*\}\}$/.test(condition)) return fail('condition')

  const common = compact({ condition, inputTemplate })
  const interval = () => readInt(form.intervalSeconds, 10, 86400)

  switch (form.kind) {
    case 'Flow': {
      if (!form.sourceId) return fail('source')
      if (form.sourceType === 'job' && form.states.includes('partial')) return fail('partialJob')

      return { value: { ...common, sourceType: form.sourceType, sourceId: form.sourceId, states: [...form.states] } }
    }

    case 'Polling': {
      const intervalSeconds = interval()

      if (intervalSeconds === undefined) return fail('interval')

      const dedupeKey = blankToNull(form.dedupeKey)

      if (dedupeKey && !/^\{\{[\s\S]*\}\}$/.test(dedupeKey)) return fail('dedupeKey')

      if (form.source === 'connector') return connectorPollingConfig(form, common, intervalSeconds)

      if (form.source === 'job') {
        if (!form.jobId) return fail('job')

        return { value: compact({ ...common, intervalSeconds, source: 'job', jobId: form.jobId, dedupeKey }) }
      }

      if (!/^https?:\/\/\S+$/i.test(form.url?.trim() ?? '')) return fail('url')

      const timeoutSeconds = readInt(form.timeoutSeconds, 1, 120)

      if (timeoutSeconds === undefined) return fail('timeout')

      const secretHeaders = rowsToObject(form.secretHeaders)

      if (Object.values(secretHeaders).some(v => !v.trim())) return fail('secretHeader')

      const http = compact({
        url: form.url.trim(),
        method: form.method || 'GET',
        headers: rowsToObject(form.headers),
        secretHeaders: Object.fromEntries(Object.entries(secretHeaders).map(([k, v]) => [k, v.trim()])),
        body: form.body?.length ? form.body : null,
        timeoutSeconds,
      })

      return { value: compact({ ...common, intervalSeconds, source: 'http', http, dedupeKey }) }
    }

    case 'Email': {
      if (!form.host?.trim()) return fail('host')
      if (!form.username?.trim()) return fail('username')
      if (!form.passwordSecret?.trim()) return fail('secret')

      const port = readInt(form.port, 1, 65535)
      const intervalSeconds = interval()
      const maxMessagesPerCheck = readInt(form.maxMessagesPerCheck, 1, 100)

      if (port === undefined) return fail('port')
      if (intervalSeconds === undefined) return fail('interval')
      if (maxMessagesPerCheck === undefined) return fail('maxPerCheck', { max: 100 })
      if (form.afterProcessing === 'move' && !form.moveToFolder?.trim()) return fail('moveTo')
      if (form.afterProcessing === 'none' && form.unseenOnly) return fail('unseenNone')

      return {
        value: compact({
          ...common,
          host: form.host.trim(),
          port,
          security: form.security,
          username: form.username.trim(),
          passwordSecret: form.passwordSecret.trim(),
          folder: blankToNull(form.folder) ?? 'INBOX',
          fromContains: blankToNull(form.fromContains),
          subjectContains: blankToNull(form.subjectContains),
          unseenOnly: !!form.unseenOnly,
          afterProcessing: form.afterProcessing,
          moveToFolder: form.afterProcessing === 'move' ? form.moveToFolder.trim() : null,
          intervalSeconds,
          maxMessagesPerCheck,
          includeHtml: !!form.includeHtml,
        }),
      }
    }

    case 'Queue': {
      const broker = form.broker
      const needsUrl = broker === 'mqtt' || broker === 'nats'

      if (!form.queue?.trim()) return fail('queue')
      if (['rabbitmq', 'serviceBus', 'redisStreams'].includes(broker) && !form.connectionSecret?.trim()) return fail('secret')
      if (broker === 'kafka' && !form.bootstrapServers?.trim()) return fail('bootstrap')
      if ((broker === 'kafka' || broker === 'mqtt' || broker === 'nats') && form.username?.trim() && !form.connectionSecret?.trim()) return fail('secret')
      if (broker === 'sqs' && (!form.username?.trim() || !form.connectionSecret?.trim())) return fail('awsKeys')
      if (broker === 'sqs' && !form.region?.trim() && !form.serviceUrl?.trim()) return fail('region')
      if (broker === 'mqtt' && !MQTT_URL.test(form.url?.trim() ?? '')) return fail('brokerUrl', { schemes: 'mqtt:// or mqtts://' })
      if (broker === 'nats' && !NATS_URL.test(form.url?.trim() ?? '')) return fail('brokerUrl', { schemes: 'nats:// or tls://' })
      if (broker === 'nats' && form.stream?.trim() && [form.stream, form.groupId].some(n => n?.trim() && !NATS_NAME.test(n.trim()))) return fail('natsName')
      if (broker === 'pubsub' && !form.projectId?.trim()) return fail('projectId')
      if (broker === 'pubsub' && !form.connectionSecret?.trim() && !form.serviceUrl?.trim()) return fail('secret')

      const qos = readInt(form.qos, 0, 2)

      if (broker === 'mqtt' && qos === undefined) return fail('qos')

      const stream = streamSettings(form, broker === 'sqs' ? 10 : 100)

      if (stream.error) return stream

      const byBroker = {
        rabbitmq: {},
        kafka: { bootstrapServers: blankToNull(form.bootstrapServers), groupId: blankToNull(form.groupId), username: blankToNull(form.username), saslMechanism: blankToNull(form.saslMechanism) },
        sqs: { username: blankToNull(form.username), region: blankToNull(form.region), serviceUrl: blankToNull(form.serviceUrl) },
        serviceBus: { subscription: blankToNull(form.subscription) },
        mqtt: { url: needsUrl ? form.url.trim() : null, username: blankToNull(form.username), groupId: blankToNull(form.groupId), qos },
        nats: { url: needsUrl ? form.url.trim() : null, username: blankToNull(form.username), stream: blankToNull(form.stream), groupId: blankToNull(form.groupId) },
        redisStreams: { groupId: blankToNull(form.groupId) },
        pubsub: { projectId: blankToNull(form.projectId), serviceUrl: blankToNull(form.serviceUrl) },
      }[broker] ?? {}

      return {
        value: compact({
          ...common,
          broker,
          connectionSecret: blankToNull(form.connectionSecret),
          queue: form.queue.trim(),
          ...byBroker,
          ...stream.value,
          bodyFormat: form.bodyFormat,
        }),
      }
    }

    case 'File': {
      const intervalSeconds = interval()
      const maxFilesPerCheck = readInt(form.maxFilesPerCheck, 1, 1000)

      if (intervalSeconds === undefined) return fail('interval')
      if (maxFilesPerCheck === undefined) return fail('maxPerCheck', { max: 1000 })
      if (form.afterProcessing === 'move' && !form.moveTo?.trim()) return fail('moveTo')

      const shared = {
        ...common,
        protocol: form.protocol,
        pattern: blankToNull(form.pattern) ?? '*',
        recursive: !!form.recursive,
        intervalSeconds,
        maxFilesPerCheck,
        afterProcessing: form.afterProcessing,
        moveTo: form.afterProcessing === 'move' ? form.moveTo.trim() : null,
      }

      if (form.protocol === 'azureBlob' || form.protocol === 'gcs') {
        if (!form.bucket?.trim()) return fail(form.protocol === 'azureBlob' ? 'container' : 'bucket')
        if (!form.connectionSecret?.trim() && !(form.protocol === 'gcs' && form.serviceUrl?.trim())) return fail('secret')

        return {
          value: compact({
            ...shared,
            bucket: form.bucket.trim(),
            prefix: form.prefix?.trim() || null,
            connectionSecret: blankToNull(form.connectionSecret),
            serviceUrl: form.protocol === 'gcs' ? blankToNull(form.serviceUrl) : null,
          }),
        }
      }

      if (form.protocol === 's3') {
        if (!form.bucket?.trim()) return fail('bucket')
        if (!form.accessKeyId?.trim() || !form.secretKeySecret?.trim()) return fail('awsKeys')
        if (!form.region?.trim() && !form.serviceUrl?.trim()) return fail('region')

        return {
          value: compact({
            ...shared,
            bucket: form.bucket.trim(),
            prefix: form.prefix?.trim() || null,
            region: blankToNull(form.region),
            serviceUrl: blankToNull(form.serviceUrl),
            accessKeyId: form.accessKeyId.trim(),
            secretKeySecret: form.secretKeySecret.trim(),
            forcePathStyle: !!form.forcePathStyle,
          }),
        }
      }

      if (!form.host?.trim()) return fail('host')
      if (!form.username?.trim()) return fail('username')
      if (!form.passwordSecret?.trim() && !form.privateKeySecret?.trim()) return fail('sftpSecret')
      if (!form.path?.trim().startsWith('/')) return fail('path')

      const port = readInt(form.port, 1, 65535)

      if (port === undefined) return fail('port')

      return {
        value: compact({
          ...shared,
          host: form.host.trim(),
          port,
          username: form.username.trim(),
          passwordSecret: blankToNull(form.passwordSecret),
          privateKeySecret: blankToNull(form.privateKeySecret),
          path: form.path.trim(),
        }),
      }
    }

    case 'Database': {
      if (!form.connectionSecret?.trim()) return fail('secret')

      const tables = (form.tables ?? []).map(x => x.trim()).filter(Boolean)

      if (!tables.length) return fail('tables')
      if (tables.length > 100) return fail('tablesMax')
      if (tables.some(x => !TABLE_NAME.test(x))) return fail('tableName')
      if ([form.publication, form.slot].some(n => n?.trim() && !PG_IDENTIFIER.test(n.trim()))) return fail('pgName')

      const stream = streamSettings(form)

      if (stream.error) return stream

      return {
        value: compact({
          ...common,
          engine: 'postgres',
          connectionSecret: form.connectionSecret.trim(),
          tables,
          operations: form.operations?.length ? [...form.operations] : null,
          publication: blankToNull(form.publication),
          slot: blankToNull(form.slot),
          ...stream.value,
        }),
      }
    }

    case 'WebSocket': {
      if (!WS_URL.test(form.url?.trim() ?? '')) return fail('wsUrl')

      const headers = headerObjects(form)

      if (headers.error) return headers

      const initialMessages = (form.initialMessages ?? []).filter(m => m?.trim())

      if (initialMessages.length > 20) return fail('initialMessages')

      const reconnectMinSeconds = readInt(form.reconnectMinSeconds, 1, 300)
      const reconnectMaxSeconds = readInt(form.reconnectMaxSeconds, 1, 3600)

      if (reconnectMinSeconds === undefined || reconnectMaxSeconds === undefined || reconnectMaxSeconds < reconnectMinSeconds) return fail('reconnect')

      const stream = streamSettings(form)

      if (stream.error) return stream

      return {
        value: compact({
          ...common,
          url: form.url.trim(),
          headers: Object.keys(headers.headers).length ? headers.headers : null,
          secretHeaders: Object.keys(headers.secretHeaders).length ? headers.secretHeaders : null,
          initialMessages: initialMessages.length ? initialMessages : null,
          subprotocol: blankToNull(form.subprotocol),
          reconnectMinSeconds,
          reconnectMaxSeconds,
          ...stream.value,
          bodyFormat: form.bodyFormat,
        }),
      }
    }

    default:
      return fail('kind')
  }
}

/**
 * What the list shows about the state of a trigger: `tone` (error, active, idle, off) and the source in a few words.
 */
export function triggerState(trigger) {
  if (!trigger.isEnabled) return { tone: 'off' }
  // A webhook, an endpoint, a form and a chat do not run between calls: once on, they listen for the next one.
  if (CALLED_KINDS.includes(trigger.kind)) return { tone: 'active', label: 'listening' }
  if (trigger.lastError) return { tone: 'error' }
  if (trigger.isActive) return { tone: 'active' }

  return { tone: 'idle' }
}

/** A few words on where a trigger looks, from its settings. */
export function triggerSource(trigger) {
  const c = trigger.config ?? {}

  switch (trigger.kind) {
    case 'Flow':
      return `${c.sourceType ?? ''}${c.states?.length ? ` · ${c.states.join(', ')}` : ''}`
    case 'Polling':
      if (c.source === 'connector') return `${c.connector?.connection ?? ''} · ${c.connector?.trigger ?? c.connector?.action ?? ''}`
      return c.source === 'job' ? t('workflows:triggers.summary.job', { seconds: c.intervalSeconds }) : `${c.http?.method ?? 'GET'} ${c.http?.url ?? ''}`
    case 'Email':
      return `${c.username ?? ''}@${c.host ?? ''} / ${c.folder ?? 'INBOX'}`
    case 'Queue':
      return `${c.broker ?? ''}: ${c.queue ?? ''}`
    case 'File': {
      const scheme = { s3: 's3', azureBlob: 'azure', gcs: 'gs' }[c.protocol]

      return scheme ? `${scheme}://${c.bucket ?? ''}/${c.prefix ?? ''}${c.pattern ?? ''}` : `sftp://${c.host ?? ''}${c.path ?? ''}/${c.pattern ?? ''}`
    }
    case 'Database':
      return `postgres: ${(c.tables ?? []).join(', ')}${c.operations?.length ? ` · ${c.operations.join(', ')}` : ''}`
    case 'WebSocket':
      return c.url ?? ''
    default:
      return ''
  }
}

/** Whether the kind looks on its own at an interval (and so has a next check). */
export const isScheduledKind = (kind) => kind === 'Polling' || kind === 'Email' || kind === 'File'

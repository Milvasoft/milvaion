/**
 * What the configuration page shows, as data.
 *
 * The page this replaces wrote every setting out by hand: five hundred lines of JSX in
 * which each row repeated the same three spans, and the only difference between two rows
 * was a string. Describing the settings instead is what makes search, the section index
 * and the "what is switched off" summary possible - written against the old markup, each
 * of those would have meant walking the JSX by hand or listing all ninety settings again.
 *
 * A row is `{ label, value, kind, unit?, hint?, on?, off? }`, every text already translated.
 *
 *   text   the default - a number or a short string
 *   code   an identifier: hostname, key prefix, queue name, connection string
 *   bool   a switch
 *
 * Rows whose value is `undefined` are dropped, so a section can list settings that only
 * some deployments report without every caller having to guard.
 */

import { t } from '../../i18n'
import { formatDateTimeIntl, formatNumber } from '../../i18n/format'

/* ── Row helpers ─────────────────────────────────────────────────────────── */

/*
 * Labels, hints and notes are keys under the configuration namespace, translated when the
 * sections are built (at render time, never at module load).
 */
const L = (key, options) => t(`configuration:${key}`, options)

/**
 * A number with its unit ("5 s", "30 min"), as one translated string so each language can
 * place the unit itself. Missing values stay missing, so the row is dropped or shows a dash.
 */
const withUnit = (value, unit) => {
  if (value === undefined || value === null || value === '' || !unit) return value
  return L(`units.${unit}`, { value: typeof value === 'number' ? formatNumber(value) : value })
}

const text = (label, value, unit, hint) => ({ kind: 'text', label: L(`labels.${label}`), value: withUnit(value, unit), hint: hint && L(`hints.${hint}`) })
const code = (label, value, hint) => ({ kind: 'code', label: L(`labels.${label}`), value, hint: hint && L(`hints.${hint}`) })
const bool = (label, value, hint, on, off) => ({
  kind: 'bool',
  label: L(`labels.${label}`),
  value,
  hint: hint && L(`hints.${hint}`),
  on: on && L(`values.${on}`),
  off: off && L(`values.${off}`),
})

/** Drops rows the API did not send, so callers can list optional settings unguarded. */
const rows = (...list) => list.filter(row => row && row.value !== undefined)

const group = (title, ...rowList) => ({ title: title && L(`groups.${title}`), rows: rows(...rowList) })

/* ── Formatting ──────────────────────────────────────────────────────────── */

/**
 * .NET sends a TimeSpan as "1.02:30:45.123". Rendered down to two units: on a page this
 * dense, "1d 2h" is read and "1.02:30:45.1230000" is skipped.
 */
export function formatUptime(uptime) {
  if (!uptime) return t('common:state.unknown')
  if (typeof uptime !== 'string') return String(uptime)

  const parts = uptime.split(':')

  if (parts.length < 3) return uptime

  const head = parts[0].split('.')
  const days = head.length > 1 ? parseInt(head[0], 10) : 0
  const hours = parseInt(head[head.length - 1], 10)
  const minutes = parseInt(parts[1], 10)

  const unit = (name, count) => t(`common:time.units.${name}`, { count })

  if (days > 0) return L('uptime.daysHours', { days: unit('d', days), hours: unit('h', hours) })
  if (hours > 0) return L('uptime.hoursMinutes', { hours: unit('h', hours), minutes: unit('m', minutes) })

  return unit('m', minutes)
}

/* ── Identity ────────────────────────────────────────────────────────────── */

/** The header strip: which system this is, and how the host is doing. */
export function systemIdentity(config) {
  return {
    environment: config.environment,
    version: config.version,
    hostName: config.hostName,
    uptime: formatUptime(config.uptime),
    startupTime: config.startupTime,
    resources: config.systemResources || null,
  }
}

/* ── Switches that are off ───────────────────────────────────────────────── */

/**
 * Everything on the page that can be switched off, and is.
 *
 * Deliberately only the things whose being off changes behaviour someone would come here
 * to explain. `durable`, `autoDelete` and `sendOnlyInProduction` are also booleans, but
 * "off" is a normal setting for them rather than a symptom, and listing them would make
 * this line noise on a healthy system.
 */
export function offSwitches(config) {
  const bg = config.backgroundServices || {}

  const candidates = [
    ['jobDispatcher', config.jobDispatcher?.enabled],
    ['startupRecovery', config.jobDispatcher?.enableStartupRecovery],
    ['jobAutoDisable', config.jobAutoDisable?.enabled],
    ['workerAutoDiscovery', bg.workerAutoDiscovery?.enabled],
    ['zombieDetector', bg.zombieOccurrenceDetector?.enabled],
    ['logCollector', bg.logCollector?.enabled],
    ['statusTracker', bg.statusTracker?.enabled],
    ['failedOccurrenceHandler', bg.failedOccurrenceHandler?.enabled],
    ['externalJobTracker', bg.externalJobTracker?.enabled],
    ['workflowEngine', bg.workflowEngine?.enabled],
    ['seq', config.observability?.seq?.enabled],
    ['openTelemetry', config.observability?.openTelemetry?.enabled],
  ]

  return candidates.filter(([, enabled]) => enabled === false).map(([name]) => L(`switches.${name}`))
}

/* ── Sections ────────────────────────────────────────────────────────────── */

/**
 * The whole page.
 *
 * Ordered by how often it answers a question rather than by subsystem: dispatching and
 * the background services first, because that is what "why isn't my job running" resolves
 * to, and the infrastructure addresses last, because those are looked up rather than read.
 */
export function buildSections(config) {
  const bg = config.backgroundServices || {}
  const sections = []

  /* Dispatching ---------------------------------------------------------- */

  sections.push({
    id: 'dispatch',
    icon: 'rocket_launch',
    title: L('sections.dispatch.title'),
    note: L('sections.dispatch.note'),
    groups: [
      group(
        null,
        bool('dispatcher', config.jobDispatcher?.enabled),
        text('pollingInterval', config.jobDispatcher?.pollingIntervalSeconds, 's',
          'pollingInterval'),
        text('batchSize', config.jobDispatcher?.batchSize, null,
          'batchSize'),
        text('lockTTL', config.jobDispatcher?.lockTtlSeconds, 's',
          'lockTtl'),
        bool('startupRecovery', config.jobDispatcher?.enableStartupRecovery, null,
          'on', 'off'),
      ),
    ],
  })

  if (config.jobAutoDisable) {
    sections.push({
      id: 'auto-disable',
      icon: 'power_off',
      title: L('sections.autoDisable.title'),
      note: config.jobAutoDisable.autoReEnableAfterCooldown
        ? L('sections.autoDisable.noteReEnable', {
          failures: config.jobAutoDisable.consecutiveFailureThreshold,
          window: config.jobAutoDisable.failureWindowMinutes,
          cooldown: config.jobAutoDisable.autoReEnableCooldownMinutes,
        })
        : L('sections.autoDisable.noteStaysOff', {
          failures: config.jobAutoDisable.consecutiveFailureThreshold,
          window: config.jobAutoDisable.failureWindowMinutes,
        }),
      groups: [
        group(
          null,
          bool('autoDisable', config.jobAutoDisable.enabled),
          text('failureThreshold', config.jobAutoDisable.consecutiveFailureThreshold, 'failures'),
          text('failureWindow', config.jobAutoDisable.failureWindowMinutes, 'min'),
          bool('reEnableAfterCooldown', config.jobAutoDisable.autoReEnableAfterCooldown, null, 'yes', 'no'),
          text('cooldown', config.jobAutoDisable.autoReEnableCooldownMinutes, 'min'),
        ),
      ],
    })
  }

  /* Background services --------------------------------------------------- */

  if (config.backgroundServices) {
    sections.push({
      id: 'services',
      icon: 'settings_suggest',
      title: L('sections.services.title'),
      note: L('sections.services.note'),
      groups: [
        group('workerAutoDiscovery',
          bool('service', bg.workerAutoDiscovery?.enabled),
        ),
        group('zombieOccurrenceDetector',
          bool('service', bg.zombieOccurrenceDetector?.enabled),
          text('checkInterval', bg.zombieOccurrenceDetector?.checkIntervalSeconds, 's'),
          text('zombieTimeout', bg.zombieOccurrenceDetector?.zombieTimeoutMinutes, 'min',
            'zombieTimeout'),
        ),
        group('logCollector',
          bool('service', bg.logCollector?.enabled),
          text('batchSize', bg.logCollector?.batchSize),
          text('batchInterval', bg.logCollector?.batchIntervalMs, 'ms'),
        ),
        group('statusTracker',
          bool('service', bg.statusTracker?.enabled),
          text('batchSize', bg.statusTracker?.batchSize),
          text('batchInterval', bg.statusTracker?.batchIntervalMs, 'ms'),
          text('executionLogLimit', bg.statusTracker?.executionLogMaxCount, 'lines',
            'executionLogLimit'),
        ),
        group('failedOccurrenceHandler',
          bool('service', bg.failedOccurrenceHandler?.enabled),
        ),
        group('externalJobTracker',
          bool('service', bg.externalJobTracker?.enabled),
          text('registrationBatchSize', bg.externalJobTracker?.registrationBatchSize),
          text('occurrenceBatchSize', bg.externalJobTracker?.occurrenceBatchSize),
          text('batchInterval', bg.externalJobTracker?.batchIntervalMs, 'ms'),
        ),
        group('workflowEngine',
          bool('service', bg.workflowEngine?.enabled),
          text('pollingInterval', bg.workflowEngine?.pollingIntervalSeconds, 's'),
        ),
      ].filter(g => g.rows.length > 0),
    })
  }

  /* Alerting -------------------------------------------------------------- */

  if (config.alerting) {
    const channels = config.alerting.channels || []

    sections.push({
      id: 'alerting',
      icon: 'notifications_active',
      title: L('sections.alerting.title'),
      note: L('sections.alerting.note'),
      groups: [
        group(
          null,
          code('appUrl', config.alerting.milvaionAppUrl,
            'appUrl'),
          text('defaultChannel', config.alerting.defaultChannel),
          bool('productionOnly', config.alerting.sendOnlyInProduction, null, 'yes', 'no'),
          text('alertTypes', config.alerting.enabledAlertCount != null
            ? L('values.alertTypesEnabled', { enabled: config.alerting.enabledAlertCount, total: config.alerting.configuredAlertCount })
            : undefined),
        ),
        channels.length > 0 && {
          title: L('groups.channels'),
          rows: channels.map(channel => ({
            kind: 'bool',
            label: channel.name,
            value: channel.enabled,
            on: channel.defaultTarget ? L('values.enabledTarget', { target: channel.defaultTarget }) : t('common:values.enabled'),
            off: t('common:values.disabled'),
          })),
        },
      ].filter(Boolean).filter(g => g.rows.length > 0),
    })
  }

  /* Observability --------------------------------------------------------- */

  if (config.observability) {
    const otel = config.observability.openTelemetry || {}

    sections.push({
      id: 'observability',
      icon: 'monitoring',
      title: L('sections.observability.title'),
      groups: [
        group('seq',
          bool('export', config.observability.seq?.enabled),
          code('uri', config.observability.seq?.uri),
        ),
        group('opentelemetry',
          bool('export', otel.enabled),
          code('exportPath', otel.exportPath),
          code('service', otel.service),
          code('environment', otel.environment),
          code('job', otel.job),
          code('instance', otel.instance),
        ),
      ].filter(g => g.rows.length > 0),
    })
  }

  /* Infrastructure -------------------------------------------------------- */

  if (config.database) {
    sections.push({
      id: 'database',
      icon: 'database',
      title: L('sections.database.title'),
      groups: [
        group(
          null,
          text('provider', config.database.provider),
          code('database', config.database.databaseName),
          code('host', config.database.host),
        ),
      ],
    })
  }

  if (config.redis) {
    sections.push({
      id: 'redis',
      icon: 'bolt',
      title: 'Redis',
      note: L('sections.redis.note'),
      groups: [
        group(
          null,
          code('connection', config.redis.connectionString),
          text('database', config.redis.database),
          code('keyPrefix', config.redis.keyPrefix),
          text('connectTimeout', config.redis.connectTimeout, 'ms'),
          text('syncTimeout', config.redis.syncTimeout, 'ms'),
          text('defaultLockTTL', config.redis.defaultLockTtlSeconds, 's'),
        ),
      ],
    })
  }

  if (config.rabbitMQ) {
    const mq = config.rabbitMQ
    const queues = mq.queues || {}

    sections.push({
      id: 'rabbitmq',
      icon: 'message',
      title: 'RabbitMQ',
      groups: [
        group('connection',
          code('host', mq.host),
          text('port', mq.port),
          code('virtualHost', mq.virtualHost),
          text('connectionTimeout', mq.connectionTimeout, 's'),
          text('heartbeat', mq.heartbeat, 's'),
          bool('automaticRecovery', mq.automaticRecoveryEnabled),
          text('networkRecoveryInterval', mq.networkRecoveryInterval, 's'),
        ),
        group('topology',
          bool('durable', mq.durable, 'durable', 'yes', 'no'),
          bool('autoDelete', mq.autoDelete, 'autoDelete', 'yes', 'no'),
          code('exchange', mq.exchange),
          code('deadLetterExchange', mq.deadLetterExchange),
        ),
        group('depthThresholds',
          text('warningAt', mq.queueDepthWarningThreshold, 'messages'),
          text('criticalAt', mq.queueDepthCriticalThreshold, 'messages'),
        ),
        group('queues',
          code('scheduledJobs', queues.scheduledJobs),
          code('workerLogs', queues.workerLogs),
          code('workerHeartbeat', queues.workerHeartbeat),
          code('workerRegistration', queues.workerRegistration),
          code('statusUpdates', queues.statusUpdates),
          code('failedOccurrences', queues.failedOccurrences),
        ),
      ].filter(g => g.rows.length > 0),
    })
  }

  if (config.kafka) {
    const kafka = config.kafka

    sections.push({
      id: 'kafka',
      icon: 'message',
      title: 'Kafka',
      groups: [
        group('connection',
          code('bootstrapServers', kafka.bootstrapServers),
          text('securityProtocol', kafka.securityProtocol),
          text('saslMechanism', kafka.saslMechanism),
        ),
        group('topics',
          code('topicPrefix', kafka.topicPrefix || L('values.none')),
          bool('autoCreateTopics', kafka.autoCreateTopics, 'autoCreateTopics', 'yes', 'no'),
          text('partitions', kafka.numPartitions, undefined, 'partitions'),
          text('replicationFactor', kafka.replicationFactor === -1 ? L('values.brokerDefault') : kafka.replicationFactor),
          code('apiConsumerGroup', kafka.consumerGroup),
          code('workerJobTopics', kafka.jobTopicPattern),
          ...(kafka.topics || []).map(topic => code('topic', topic)),
        ),
        group('lagThresholds',
          text('warningAt', kafka.lagWarningThreshold, 'messages'),
          text('criticalAt', kafka.lagCriticalThreshold, 'messages'),
        ),
      ].filter(g => g.rows.length > 0),
    })
  }

  /* Runtime --------------------------------------------------------------- */

  sections.push({
    id: 'runtime',
    icon: 'computer',
    title: L('sections.runtime.title'),
    groups: [
      group(
        null,
        text('version', config.version),
        text('environment', config.environment),
        code('host', config.hostName),
        text('started', config.startupTime ? formatDateTimeIntl(config.startupTime) : undefined),
        text('uptime', formatUptime(config.uptime)),
        text('apiKeyVersion', config.apiKeyVersion != null ? `v${config.apiKeyVersion}` : undefined),
      ),
    ],
  })

  return sections.filter(section => section.groups.length > 0)
}

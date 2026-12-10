import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { formatNumber } from '../../i18n/format'
import { formatTimeSince } from '../../utils/dateUtils'
import { workerConnectionLabel } from './workerProjects'

/** One square per instance, coloured by its state. Squares are instances; the round dot is the worker. */
export function InstanceSquares({ instances, small = false }) {
  const { t } = useTranslation('workerView')

  if (!instances.length) return <span className="wk-inst-none">{t('card.noInstances')}</span>

  return (
    <div className={`wk-inst${small ? ' wk-inst--sm' : ''}`} role="list" aria-label={t('card.instancesLabel')}>
      {instances.map(instance => {
        const label = t('card.instanceTooltip', {
          id: instance.instanceId,
          state: t(`state.${instance.state}`),
          time: formatTimeSince(instance.lastHeartbeat),
        })
        return <i key={instance.instanceId} className={`is-${instance.state}`} role="listitem" title={label} aria-label={label} />
      })}
    </div>
  )
}

/** "Instances  2/3 online" above the squares, so they read as instances and not as the worker's status. */
export function InstanceStrip({ health }) {
  const { t } = useTranslation('workerView')

  return (
    <div className="wk-inst-block">
      <div className="wk-inst-head">
        <span>{t('card.instancesLabel')}</span>
        <span className="wk-muted">{t('card.online', { online: health.online, total: health.total })}</span>
      </div>
      <InstanceSquares instances={health.instances} />
    </div>
  )
}

/** The text of a worker's overall health. */
function healthText(t, health) {
  return health.tone === 'problem' && health.online < health.total
    ? t('health.instancesHealthy', { online: health.online, total: health.total })
    : t(`health.${health.tone}`)
}

/**
 * The worker's overall status as a round dot. On a card it sits on the top-left corner (wk-status-dot--corner),
 * in a table row it sits inline before the name.
 */
export function StatusDot({ health, corner = false }) {
  const { t } = useTranslation('workerView')
  const label = t('health.statusLabel', { status: healthText(t, health) })

  return (
    <span className={`wk-status-dot is-${health.tone}${corner ? ' wk-status-dot--corner' : ''}`} role="img" aria-label={label} title={label} />
  )
}

/** Used slots against the limit. */
export function CapacityBar({ capacity, label = true }) {
  const { t } = useTranslation('workerView')
  const percent = Math.max(2, capacity.ratio * 100)
  const tone = capacity.ratio >= 1 ? ' is-full' : capacity.ratio > 0.7 ? ' is-high' : ''

  return (
    <div className="wk-cap">
      {label && (
        <div className="wk-cap-row">
          <span>{t('card.capacity')}</span>
          <span><b>{formatNumber(capacity.used)}</b> {t('card.ofSlots', { max: formatNumber(capacity.max) })}</span>
        </div>
      )}
      <div className="wk-bar" role="meter" aria-valuemin={0} aria-valuemax={capacity.max} aria-valuenow={capacity.used}
        aria-label={t('card.capacity')}>
        <span className={tone.trim()} style={{ width: `${percent}%` }} />
      </div>
    </div>
  )
}

/** Healthy / needs attention / offline. */
export function HealthBadge({ health }) {
  const { t } = useTranslation('workerView')
  const tone = health.tone === 'healthy' ? 'is-good' : health.tone === 'problem' ? 'is-warn' : 'is-bad'

  return (
    <span className={`wk-badge ${tone}`}>
      <span className="wk-dot" />
      {healthText(t, health)}
    </span>
  )
}

/** Gateway or broker, as the API reports it. Nothing when the response does not say. */
export function ConnectionBadge({ worker }) {
  if (!worker?.connectsThrough) return null
  const { label, title } = workerConnectionLabel(worker)
  const gateway = worker.connectsThrough === 'Gateway'

  return (
    <span className={`wk-badge ${gateway ? 'is-violet' : 'is-neutral'}`} title={title}>
      <Icon name={gateway ? 'vpn_key' : 'hub'} size={13} />
      {label}
    </span>
  )
}

/**
 * Shown when the data on the page is older than a few refresh periods. The worker states stay as they were
 * when the data was fetched; this line says they may be out of date instead of flagging the workers.
 */
export function StaleNote({ since, paused, failed, onRefresh }) {
  const { t } = useTranslation('workerView')
  const time = formatTimeSince(since)
  const text = paused ? t('stale.paused', { time }) : failed ? t('stale.failed', { time }) : t('stale.old', { time })

  return (
    <div className="wk-attn wk-stale" role="status">
      <Icon name="history" size={18} />
      <span>{text}</span>
      <button type="button" className="dtl-btn dtl-btn--secondary wk-sm" onClick={onRefresh}>{t('common:actions.refresh')}</button>
    </div>
  )
}

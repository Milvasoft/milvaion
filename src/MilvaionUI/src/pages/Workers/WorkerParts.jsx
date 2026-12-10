import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { formatNumber } from '../../i18n/format'
import { workerConnectionLabel } from './workerProjects'

/** One square per instance, coloured by its state. */
export function InstanceSquares({ instances, small = false }) {
  const { t } = useTranslation('workerView')

  if (!instances.length) return <span className="wk-inst-none">{t('card.noInstances')}</span>

  return (
    <div className={`wk-inst${small ? ' wk-inst--sm' : ''}`}>
      {instances.map(instance => (
        <i
          key={instance.instanceId}
          className={`is-${instance.state}`}
          title={t('card.instanceTitle', { id: instance.instanceId, state: t(`state.${instance.state}`) })}
        />
      ))}
    </div>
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
      {health.tone === 'problem' && health.online < health.total
        ? t('health.instancesHealthy', { online: health.online, total: health.total })
        : t(`health.${health.tone}`)}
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

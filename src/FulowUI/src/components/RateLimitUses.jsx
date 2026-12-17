import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import limitService from '../services/limitService'
import Icon from './Icon'
import './RateLimitUses.css'

/**
 * The rate limits a job spends from each time it runs: a limit, the key for a per-key limit and the units.
 * The limits themselves are defined under Settings > Limits.
 */
function RateLimitUses({ value, onChange, disabled = false }) {
  const { t } = useTranslation('executionControl')
  const [limits, setLimits] = useState([])

  useEffect(() => {
    let alive = true

    limitService.getAll()
      .then(response => { if (alive) setLimits(response?.data?.rateLimits ?? []) })
      .catch(() => { if (alive) setLimits([]) })

    return () => { alive = false }
  }, [])

  const uses = value ?? []
  const update = (index, patch) => onChange(uses.map((u, i) => (i === index ? { ...u, ...patch } : u)))
  const remove = (index) => onChange(uses.filter((_, i) => i !== index))
  const add = () => onChange([...uses, { name: limits[0]?.name ?? '', key: '', units: 1 }])

  return (
    <div className="rl-uses">
      {uses.map((use, index) => {
        const limit = limits.find(l => l.name === use.name)

        return (
          <div className="rl-use" key={index}>
            <input type="text" list="rlUseNames" className="rl-use-name" value={use.name} disabled={disabled} placeholder="erp-api"
              aria-label={t('rateUses.limit')} onChange={e => update(index, { name: e.target.value })} />
            <input type="text" className="rl-use-key" value={use.key ?? ''} disabled={disabled || (limit && !limit.perKey)}
              placeholder={limit && !limit.perKey ? t('rateUses.noKey') : '{{input.customerId}}'} aria-label={t('rateUses.key')}
              onChange={e => update(index, { key: e.target.value })} />
            <input type="number" className="rl-use-units" min={1} value={use.units ?? 1} disabled={disabled} aria-label={t('rateUses.units')}
              onChange={e => update(index, { units: Math.max(1, parseInt(e.target.value, 10) || 1) })} />
            <button type="button" className="rl-use-remove" onClick={() => remove(index)} disabled={disabled} aria-label={t('rateUses.remove')}>
              <Icon name="close" size={16} />
            </button>
            {use.name && !limit && limits.length > 0 && <span className="rl-use-warning">{t('rateUses.unknown', { name: use.name })}</span>}
          </div>
        )
      })}

      <datalist id="rlUseNames">
        {limits.map(l => <option key={l.id} value={l.name}>{t('limits.perWindow', { limit: l.limit, window: t(`limits.windows.${['second', 'minute', 'hour', 'day'][l.window]}`) })}</option>)}
      </datalist>

      <button type="button" className="rl-use-add" onClick={add} disabled={disabled}>
        <Icon name="add" size={16} />
        {t('rateUses.add')}
      </button>
    </div>
  )
}

RateLimitUses.propTypes = {
  value: PropTypes.arrayOf(PropTypes.shape({ name: PropTypes.string, key: PropTypes.string, units: PropTypes.number })),
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default RateLimitUses

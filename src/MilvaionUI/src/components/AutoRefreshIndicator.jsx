import { useState, useEffect } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './AutoRefreshIndicator.css'

function AutoRefreshIndicator({
  enabled,
  onToggle,
  lastRefreshTime,
  intervalSeconds = 10
}) {
  const { t } = useTranslation('components')
  const [timeAgo, setTimeAgo] = useState('')

  useEffect(() => {
    const updateTimeAgo = () => {
      if (!lastRefreshTime) {
        setTimeAgo(t('common:state.never'))
        return
      }

      const now = new Date()
      const lastRefresh = new Date(lastRefreshTime)
      const diffInSeconds = Math.floor((now - lastRefresh) / 1000)

      if (diffInSeconds < 3) {
        setTimeAgo(t('common:time.justNow'))
      } else if (diffInSeconds < 60) {
        setTimeAgo(t('common:time.secondsAgo', { count: diffInSeconds }))
      } else if (diffInSeconds < 3600) {
        const minutes = Math.floor(diffInSeconds / 60)
        setTimeAgo(t('common:time.minutesAgo', { count: minutes }))
      } else {
        const hours = Math.floor(diffInSeconds / 3600)
        setTimeAgo(t('common:time.hoursAgo', { count: hours }))
      }
    }

    updateTimeAgo()
    const interval = setInterval(updateTimeAgo, 1000)

    return () => clearInterval(interval)
  }, [lastRefreshTime, t])

  return (
    <div className="auto-refresh-indicator">
      <div className="refresh-info">
        <div className="refresh-time">
          <Icon name="schedule" size={14} />
          <span className="time-text">{timeAgo}</span>
        </div>
        {enabled && (
          <div className="next-refresh">
            {t('common:time.units.s', { count: intervalSeconds })}
          </div>
        )}
      </div>

      <button
        className={`refresh-toggle ${enabled ? 'active' : 'inactive'}`}
        onClick={onToggle}
        title={enabled ? t('autoRefresh.disable') : t('autoRefresh.enable')}
        aria-label={enabled ? t('autoRefresh.disable') : t('autoRefresh.enable')}
      >
        <Icon name={enabled ? 'sync' : 'sync_disabled'} size={14} />
        <span className="toggle-label">
          {enabled ? t('autoRefresh.on') : t('autoRefresh.off')}
        </span>
      </button>
    </div>
  )
}

AutoRefreshIndicator.propTypes = {
  enabled: PropTypes.bool.isRequired,
  onToggle: PropTypes.func.isRequired,
  lastRefreshTime: PropTypes.oneOfType([
    PropTypes.string,
    PropTypes.instanceOf(Date)
  ]),
  intervalSeconds: PropTypes.number
}

export default AutoRefreshIndicator

import { useState, useEffect, useCallback } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import api from '../../services/api'
import Icon from '../Icon'
import { formatNumber, formatTimeIntl } from '../../i18n/format'
import './ServiceMemoryStats.css'

/** A number with exactly two fraction digits, in the chosen language. */
const twoDigits = (value) => formatNumber(value, { minimumFractionDigits: 2, maximumFractionDigits: 2 })

function ServiceMemoryStats() {
  const { t } = useTranslation('monitoring')
  const [memoryStats, setMemoryStats] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const loadMemoryStats = useCallback(async () => {
    try {
      setError(null)
      const response = await api.get('/admin/diagnostics/services')
      const data = response?.data?.data || response?.data || response
      setMemoryStats(data)
    } catch (err) {
      console.error('Failed to load memory stats:', err)
      setError('memory.loadFailed')
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    loadMemoryStats()

    // Refresh every 30 seconds
    const interval = setInterval(loadMemoryStats, 30000)
    return () => clearInterval(interval)
  }, [loadMemoryStats])

  const formatUptime = (startTime) => {
    if (!startTime) return t('memory.na')
    const start = new Date(startTime)
    const now = new Date()
    const diff = now - start

    const hours = Math.floor(diff / (1000 * 60 * 60))
    const minutes = Math.floor((diff % (1000 * 60 * 60)) / (1000 * 60))

    if (hours > 24) {
      const days = Math.floor(hours / 24)
      return t('memory.uptime', { first: t('common:time.units.d', { count: days }), second: t('common:time.units.h', { count: hours % 24 }) })
    }
    return t('memory.uptime', { first: t('common:time.units.h', { count: hours }), second: t('common:time.units.m', { count: minutes }) })
  }

  const getMemoryBarClass = (currentMB, initialMB) => {
    const ratio = initialMB > 0 ? currentMB / initialMB : 1
    if (ratio > 2) return 'error'
    if (ratio > 1.5) return 'warning'
    return ''
  }

  // Formats a value given in megabytes, switching to GB once it reaches 1024 MB.
  const formatMemoryMB = (mb) => {
    if (mb == null || isNaN(mb)) return t('memory.megabytes', { value: formatNumber(0) })
    if (mb >= 1024) return t('memory.gigabytes', { value: twoDigits(mb / 1024) })
    return t('memory.megabytes', { value: twoDigits(mb) })
  }

  if (loading) {
    return (
      <div className="stats-body">
                <div className="card-content">
          <div className="memory-stats-loading">
            <div className="spinner"></div>
            <span>{t('memory.loading')}</span>
          </div>
        </div>
      </div>
    )
  }

  if (error || !memoryStats) {
    return (
      <div className="stats-body">
                <div className="card-content">
          <div className="memory-stats-empty">
            <Icon name="error_outline" size={48} className="empty-icon" />
            <p>{error ? t(error) : t('memory.empty')}</p>
            <button className="refresh-btn-small" onClick={loadMemoryStats}>
              <Icon name="refresh" size={16} />
              {t('common:actions.retry')}
            </button>
          </div>
        </div>
      </div>
    )
  }

  const serviceStats = memoryStats.serviceStats || []
  const hasLeaks = memoryStats.servicesWithPotentialLeaks > 0
  const totalAllocatedBytes = serviceStats.reduce((sum, s) => sum + (s.allocatedBytes || 0), 0)

  return (
    <div className="stats-body">
        <div className="db-toolbar">
      </div>
      <div className="card-content">
        {/* Overview Stats */}
        <div className="memory-overview">
          <div className="memory-stat-box">
            <span className="memory-stat-value primary">
              {formatMemoryMB(memoryStats.totalManagedMemoryMB)}
            </span>
            <span className="memory-stat-label">{t('memory.managed')}</span>
          </div>
          <div className="memory-stat-box">
            <span className="memory-stat-value info">
              {formatMemoryMB(memoryStats.totalProcessMemoryMB)}
            </span>
            <span className="memory-stat-label">{t('memory.process')}</span>
          </div>
          <div className="memory-stat-box">
            <span className="memory-stat-value success">
              {formatNumber(memoryStats.runningServicesCount || 0)}
            </span>
            <span className="memory-stat-label">{t('memory.runningServices')}</span>
          </div>
          <div className={`memory-stat-box ${hasLeaks ? 'error' : ''}`}>
            <span className={`memory-stat-value ${hasLeaks ? 'error' : 'success'}`}>
              {formatNumber(memoryStats.servicesWithPotentialLeaks || 0)}
            </span>
            <span className="memory-stat-label">{t('memory.potentialLeaks')}</span>
          </div>
        </div>

        {/* GC Overview */}
        <div className="gc-stats">
          <div className="gc-stats-title">{t('memory.gcTitle')}</div>
          <div className="gc-stats-row">
            <div className="gc-stat">
              <div className="gc-stat-value">{formatNumber(memoryStats.gen0Collections || 0)}</div>
              <div className="gc-stat-label">{t('memory.gen', { value: 0 })}</div>
            </div>
            <div className="gc-stat">
              <div className="gc-stat-value">{formatNumber(memoryStats.gen1Collections || 0)}</div>
              <div className="gc-stat-label">{t('memory.gen', { value: 1 })}</div>
            </div>
            <div className="gc-stat">
              <div className="gc-stat-value">{formatNumber(memoryStats.gen2Collections || 0)}</div>
              <div className="gc-stat-label">{t('memory.gen', { value: 2 })}</div>
            </div>
          </div>
        </div>

        {/* Service-by-Service Stats */}
        {serviceStats.length > 0 && (
          <>
            <h4 className="section-title">{t('memory.serviceDetails')}</h4>
            <div className="service-cards-grid">
              {serviceStats.map((service) => (
                <div
                  key={service.serviceName}
                  className={`service-card ${service.potentialMemoryLeak ? 'has-leak' : ''}`}
                >
                  <div className="service-card-header">
                    <div className="service-card-title">
                      <Icon name="settings" size={18} />
                      <h4>{service.serviceName}</h4>
                    </div>
                    <div className="service-status">
                      <span className={`status-dot ${service.isRunning ? 'running' : 'stopped'}`}></span>
                      <span className="status-text">{service.isRunning ? t('memory.running') : t('memory.stopped')}</span>
                    </div>
                  </div>
                  <div className="service-card-body">
                    <div className="service-stats-grid">
                      <div className="service-stat-item">
                        <span className="stat-label">{t('memory.allocated')}</span>
                        <span className="stat-value">{formatMemoryMB(service.allocatedMB)}</span>
                      </div>
                      <div className="service-stat-item">
                        <span className="stat-label">{t('memory.allocRate')}</span>
                        <span className="stat-value">{t('memory.megabytesPerSecond', { value: service.allocationRatePerSecondMB == null ? '' : twoDigits(service.allocationRatePerSecondMB) })}</span>
                      </div>
                      <div className="service-stat-item">
                        <span className="stat-label">{t('memory.recentAlloc')}</span>
                        <span className="stat-value">{formatMemoryMB(service.recentAllocatedMB)}</span>
                      </div>
                      <div className="service-stat-item">
                        <span className="stat-label">{t('memory.uptimeLabel')}</span>
                        <span className="stat-value">{formatUptime(service.startTime)}</span>
                      </div>
                    </div>

                    {/* Memory Bar */}
                    <div className="memory-bar-container">
                      <div className="memory-bar-label">
                        <span>{t('memory.share')}</span>
                        <span>{formatNumber(totalAllocatedBytes > 0 ? (service.allocatedBytes || 0) / totalAllocatedBytes : 0, { style: 'percent', minimumFractionDigits: 1, maximumFractionDigits: 1 })}</span>
                      </div>
                      <div className="memory-bar">
                        <div
                          className={`memory-bar-fill ${getMemoryBarClass(service.currentMemoryMB, service.initialMemoryMB)}`}
                          style={{ width: `${totalAllocatedBytes > 0 ? Math.min(((service.allocatedBytes || 0) / totalAllocatedBytes) * 100, 100) : 0}%` }}
                        />
                      </div>
                    </div>

                    {/* Leak Warning */}
                    {service.potentialMemoryLeak && (
                      <div className="leak-warning">
                        <Icon name="warning" size={16} />
                        <span>{t('memory.leakDetected')}</span>
                      </div>
                    )}
                  </div>
                </div>
              ))}
            </div>
          </>
        )}

        {serviceStats.length === 0 && (
          <div className="memory-stats-empty">
            <Icon name="info_outline" size={32} className="empty-icon" />
            <p>{t('memory.noServices')}</p>
          </div>
        )}

        {/* Legend / explanation of the values */}
        <div className="memory-legend">
          <div className="memory-legend-title">
            <Icon name="help_outline" size={16} />
            <span>{t('memory.legend.title')}</span>
          </div>
          <ul className="memory-legend-list">
            {['managed', 'process', 'allocated', 'allocRate', 'recentAlloc', 'share', 'gc'].map(item => (
              <li key={item}>
                <Trans t={t} i18nKey={`memory.legend.${item}`} components={{ b: <strong />, em: <em /> }} />
              </li>
            ))}
          </ul>
          <p className="memory-legend-note">
            <Trans t={t} i18nKey="memory.legend.note" components={{ b: <strong /> }} />
          </p>
        </div>

        {/* Timestamp */}
        <div className="memory-stats-timestamp">
          <Icon name="schedule" size={14} />
          <span>{t('memory.lastUpdated', { value: formatTimeIntl(memoryStats.timestamp) })}</span>
        </div>
      </div>
    </div>
  )
}

export default ServiceMemoryStats

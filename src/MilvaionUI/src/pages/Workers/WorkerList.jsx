import { useState, useEffect, useCallback } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import workerService from '../../services/workerService'
import Icon from '../../components/Icon'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { formatDateTime, formatTimeSince } from '../../utils/dateUtils'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { getWorkerLanguage } from '../../utils/workerLanguage'
import { t as translate } from '../../i18n'
import './WorkerList.css'
import { SkeletonGrid } from '../../components/Skeleton'
import { Link } from 'react-router-dom'
import { useProjects } from '../../contexts/ProjectContext'
import { userCan } from '../../utils/permissions'
import { canSeeAllWorkers, workerConnectionLabel } from './workerProjects'

// Formats a byte count into a human-readable memory string (KB/MB/GB).
function formatBytes(bytes) {
  if (!bytes || bytes <= 0) return '-'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let value = bytes
  let unitIndex = 0
  while (value >= 1024 && unitIndex < units.length - 1) {
    value /= 1024
    unitIndex++
  }
  return `${value.toFixed(value >= 100 || unitIndex === 0 ? 0 : 1)} ${units[unitIndex]}`
}

// Formats a CPU usage percentage (0-100).
function formatCpu(percent) {
  if (percent === null || percent === undefined) return '-'
  return `${Number(percent).toFixed(1)}%`
}

function WorkerList() {
  const { t } = useTranslation('workers')
  const [workers, setWorkers] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [expandedWorker, setExpandedWorker] = useState(null)
  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => {
    const saved = localStorage.getItem('workers_autoRefresh')
    return saved !== null ? saved === 'true' : true
  })
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const projects = useProjects()
  const showAllToggle = canSeeAllWorkers(projects, userCan)
  const [allProjects, setAllProjects] = useState(() => {
    try {
      return localStorage.getItem('workers_allProjects') === 'true'
    } catch {
      return false
    }
  })
  const listAll = showAllToggle && allProjects

  const loadWorkers = useCallback(async () => {
    try {
      setError(null)
      const response = await workerService.getAll(listAll ? { allProjects: true } : {})

      let workerData = []
      if (response.data?.data) {
        workerData = response.data.data
      } else if (Array.isArray(response.data)) {
        workerData = response.data
      }

      setWorkers(workerData)
      setLastRefreshTime(new Date())
    } catch (err) {
      setError(getApiErrorMessage(err, translate('workers:errors.load')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [listAll])

  useEffect(() => {
    loadWorkers()

    // Auto-refresh workers every 30 seconds
    const refreshInterval = setInterval(() => {
      if (autoRefreshEnabled) {
        loadWorkers()
      }
    }, 30000)

    // Update current time every second for real-time "time ago" display
    const timeInterval = setInterval(() => {
      // Force re-render for time updates
      setWorkers(prev => [...prev])
    }, 1000)

    return () => {
      clearInterval(refreshInterval)
      clearInterval(timeInterval)
    }
  }, [loadWorkers, autoRefreshEnabled])

  const getStatusBadge = (status) => {
    const statusMap = {
      'Active': { icon: 'check_circle', label: t('status.active'), className: 'active' },
      'Inactive': { icon: 'cancel', label: t('status.inactive'), className: 'inactive' },
      'Zombie': { icon: 'dangerous', label: t('status.zombie'), className: 'zombie' },
      0: { icon: 'check_circle', label: t('status.active'), className: 'active' },
      1: { icon: 'cancel', label: t('status.inactive'), className: 'inactive' },
      2: { icon: 'dangerous', label: t('status.zombie'), className: 'zombie' },
    }
    const statusInfo = statusMap[status] || { icon: 'help', label: status, className: 'unknown' }
    return (
      <span className={`status-badge ${statusInfo.className}`}>
        <Icon name={statusInfo.icon} size={16} />
        {statusInfo.label}
      </span>
    )
  }

  const parseMetadata = (metadata) => {
    // Already an object
    if (metadata && typeof metadata === 'object') {
      return metadata
    }
    // JSON string - parse it
    if (typeof metadata === 'string') {
      try {
        return JSON.parse(metadata)
      } catch {
        return null
      }
    }
    return null
  }

  const toggleExpand = (workerId) => {
    setExpandedWorker(expandedWorker === workerId ? null : workerId)
  }

  if (loading) {
    return (
      <div className="page worker-list-page">
        <div className="page-header">
          <h1><Icon name="engineering" size={28} /> {t('title')}</h1>
        </div>
        <SkeletonGrid cards={4} lines={4} />
      </div>
    )
  }
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page worker-list-page">
      <div className="page-header">
        <h1>
          <Icon name="engineering" size={28} />
          {t('title')}
        </h1>
        <div className="header-actions">
          {showAllToggle && (
            <div className="worker-scope-toggle" role="group" aria-label={t('scope.label')}>
              <button type="button" className={!allProjects ? 'is-active' : ''} aria-pressed={!allProjects}
                onClick={() => { setAllProjects(false); try { localStorage.setItem('workers_allProjects', 'false') } catch { /* ignore */ } }}>
                {projects.current?.name ?? t('scope.thisProject')}
              </button>
              <button type="button" className={allProjects ? 'is-active' : ''} aria-pressed={allProjects}
                onClick={() => { setAllProjects(true); try { localStorage.setItem('workers_allProjects', 'true') } catch { /* ignore */ } }}>
                {t('scope.allProjects')}
              </button>
            </div>
          )}
          <button onClick={loadWorkers} className="btn btn-secondary">
            <Icon name="refresh" size={18} />
            {t('common:actions.refresh')}
          </button>
        </div>
      </div>

      <div className="worker-stats">
        <div className="stat-card">
          <div className="stat-icon">
            <Icon name="groups" size={24} />
          </div>
          <div className="stat-content">
            <div className="stat-value">{workers.length}</div>
            <div className="stat-label">{t('stats.totalWorkers')}</div>
          </div>
        </div>
        <div className="stat-card active">
          <div className="stat-icon">
            <Icon name="check_circle" size={24} />
          </div>
          <div className="stat-content">
            <div className="stat-value">{workers.filter(w => w.status === 'Active' || w.status === 0).length}</div>
            <div className="stat-label">{t('stats.active')}</div>
          </div>
        </div>
        <div className="stat-card">
          <div className="stat-icon">
            <Icon name="dns" size={24} />
          </div>
          <div className="stat-content">
            <div className="stat-value">{workers.reduce((sum, w) => sum + (w.instances?.length || 0), 0)}</div>
            <div className="stat-label">{t('stats.totalInstances')}</div>
          </div>
        </div>
        <div className="stat-card running">
          <div className="stat-icon">
            <Icon name="play_circle" size={24} />
          </div>
          <div className="stat-content">
            <div className="stat-value">{workers.reduce((sum, w) => sum + (w.currentJobs || 0), 0)}</div>
            <div className="stat-label">{t('stats.runningJobs')}</div>
          </div>
        </div>
      </div>

      {workers.length === 0 ? (
        projects.enabled && !listAll ? (
          <div className="empty-state worker-empty-project">
            <Icon name="link_off" size={40} />
            <p>{t('emptyProject.title', { project: projects.current?.name ?? t('emptyProject.thisProject') })}</p>
            <small>{t('emptyProject.text')}</small>
            <ol className="worker-empty-steps">
              <li>
                {userCan('ApiKeyManagement.Create')
                  ? <Trans t={t} i18nKey="emptyProject.stepKey" components={{ code: <code />, navlink: <Link to="/settings/api-keys" /> }} />
                  : <Trans t={t} i18nKey="emptyProject.stepKeyAsk" components={{ code: <code /> }} />}
              </li>
              <li>{t('emptyProject.stepRun')}</li>
            </ol>
          </div>
        ) : (
          <div className="empty-state">
            <p>{t('empty.title')}</p>
            <small>{t('empty.text')}</small>
          </div>
        )
      ) : (
        <div className="worker-cards">
          {workers.map((worker) => {
            const metadata = parseMetadata(worker.metadata)
            const isExpanded = expandedWorker === worker.workerId
            const isExternal = metadata?.isExternal || metadata?.IsExternal
            const language = getWorkerLanguage(metadata)

            return (
              <div key={worker.workerId} className={`worker-card ${isExpanded ? 'expanded' : ''} ${isExternal ? 'external' : ''}`}>
                <div className="worker-header" onClick={() => toggleExpand(worker.workerId)}>
                  <div className="worker-title">
                    <h3>{worker.workerId}</h3>
                    {language && (
                      <span
                        className={`language-badge lang-${language.key}`}
                        title={t('card.builtWith', { sdk: language.sdkVersion ? `${language.label} ${language.sdkVersion}` : language.label })}
                      >
                        {language.label}
                      </span>
                    )}
                    {getStatusBadge(worker.status)}
                    {projects.enabled && worker.connectsThrough && (
                      <span className={`worker-connection-badge is-${worker.connectsThrough.toLowerCase()}`} title={workerConnectionLabel(worker).title}>
                        <Icon name={worker.connectsThrough === 'Gateway' ? 'vpn_key' : 'hub'} size={14} />
                        {workerConnectionLabel(worker).label}
                      </span>
                    )}
                    {isExternal && (
                      <span className="external-badge" title={t('card.externalScheduler', { name: metadata?.externalScheduler || metadata?.externalScheduler || t('common:state.unknown') })}>
                        <Icon name="cloud_sync" size={14} />
                        {t('card.external')}
                      </span>
                    )}
                  </div>
                  <div className="worker-meta">
                    {isExternal && (
                      <span className="source-tag" title={t('card.externalSource')}>
                        <Icon name="hub" size={16} />
                        {metadata?.externalScheduler || metadata?.externalScheduler || t('common:state.unknown')}
                      </span>
                    )}
                    <span className="heartbeat" title={t('card.lastHeartbeat')}>
                      <Icon name="favorite" size={16} />
                      {formatTimeSince(worker.lastHeartbeat)}
                    </span>
                    <span className="expand-icon">
                      <Icon name={isExpanded ? 'expand_more' : 'chevron_right'} size={20} />
                    </span>
                  </div>
                </div>

                <div className="worker-summary">
                  <div className="summary-item">
                    <span className="label">{t('card.instances')}</span>
                    <span className="value">{worker.instances?.length || 0}</span>
                  </div>
                  <div className="summary-item">
                    <span className="label">{t('card.runningJobs')}</span>
                    <span className="value">{worker.currentJobs || 0}</span>
                  </div>
                  <div className="summary-item">
                    <span className="label">{t('card.memory')}</span>
                    <span className="value">{formatBytes(worker.memoryBytes)}</span>
                  </div>
                  <div className="summary-item">
                    <span className="label">{t('card.cpu')}</span>
                    <span className="value">{formatCpu(worker.cpuUsagePercent)}</span>
                  </div>
                  <div className="summary-item">
                    <span className="label">{t('card.version')}</span>
                    <span className="value">{worker.version || '-'}</span>
                  </div>
                </div>

                <div className="worker-jobs">
                  <span className="label">{t('card.jobTypes')}</span>
                  <div className="job-tags">
                    {worker.jobNames?.map((jobName) => (
                      <span key={jobName} className="job-tag">{jobName}</span>
                    ))}
                  </div>
                </div>

                <div className="worker-patterns">
                  <span className="label">{t('card.routingPatterns')}</span>
                  <div className="pattern-tags">
                    {worker.routingPatterns && typeof worker.routingPatterns === 'object' ? (
                      Object.entries(worker.routingPatterns).map(([jobName, patterns]) => (
                        <div key={jobName} className="job-pattern-group">
                          <span className="job-name-tag">{patterns}</span>
                        </div>
                      ))
                    ) : Array.isArray(worker.routingPatterns) ? (
                      // Old format: List<string> (backwards compatibility)
                      worker.routingPatterns.map((pattern) => (
                        <span key={pattern} className="pattern-tag">{pattern}</span>
                      ))
                    ) : null}
                  </div>
                </div>

                <div className={`worker-details-wrapper${isExpanded ? ' expanded' : ''}`}>
                  <div className="worker-details">
                    <div className="detail-section">
                      <h4 className="header-title">
                        <Icon name="bar_chart" size={18} />
                        {t('details.systemInfo')}
                      </h4>
                      {metadata && (
                        <div className="metadata-grid">
                          <div className="metadata-item">
                            <span className="label">{t('details.os')}</span>
                            <span className="value">{metadata.osVersion || metadata.OSVersion || '-'}</span>
                          </div>
                          <div className="metadata-item">
                            <span className="label">{t('details.runtime')}</span>
                            <span className="value">{language?.runtime || metadata.runtimeVersion || metadata.RuntimeVersion || '-'}</span>
                          </div>
                          <div className="metadata-item">
                            <span className="label">{t('details.sdk')}</span>
                            <span className="value">{language ? `${language.label}${language.sdkVersion ? ` ${language.sdkVersion}` : ''}` : '-'}</span>
                          </div>
                          <div className="metadata-item">
                            <span className="label">{t('details.cpuCores')}</span>
                            <span className="value">{metadata.processorCount || metadata.ProcessorCount || '-'}</span>
                          </div>
                          <div className="metadata-item">
                            <span className="label">{t('details.registered')}</span>
                            <span className="value">{formatDateTime(worker.registeredAt)}</span>
                          </div>
                        </div>
                      )}
                    </div>

                    {(metadata?.jobConfigs || metadata?.JobConfigs) && (
                      <div className="detail-section">
                        <h4 className="header-title">
                          <Icon name="settings" size={18} />
                          {t('details.jobConfigurations')}
                        </h4>
                        <div className="table-container mv-table-wrap">
                          <table className="mv-table">
                            <thead>
                              <tr>
                                <th>{t('details.columns.jobType')}</th>
                                <th>{t('details.columns.consumerId')}</th>
                                <th>{t('details.columns.maxParallel')}</th>
                                <th>{t('details.columns.timeout')}</th>
                              </tr>
                            </thead>
                            <tbody>
                              {(metadata.jobConfigs || metadata.JobConfigs).map((config) => (
                                <tr key={config.jobType || config.JobType}>
                                  <td>{config.jobType || config.JobType}</td>
                                  <td><code className="mv-table-code">{config.consumerId || config.ConsumerId}</code></td>
                                  <td>{config.maxParallelJobs || config.MaxParallelJobs}</td>
                                  <td>
                                    {(config.executionTimeoutSeconds || config.ExecutionTimeoutSeconds)
                                      ? `${t('common:time.units.m', { count: Math.floor((config.executionTimeoutSeconds || config.ExecutionTimeoutSeconds) / 60) })} ${t('common:time.units.s', { count: (config.executionTimeoutSeconds || config.ExecutionTimeoutSeconds) % 60 })}`
                                      : '-'}
                                  </td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      </div>
                    )}

                    {worker.instances && worker.instances.length > 0 && (
                      <div className="detail-section">
                        <h4 className="header-title">
                          <Icon name="computer" size={18} />
                          {t('details.instances', { count: worker.instances.length })}
                        </h4>
                        <div className="table-container mv-table-wrap">
                          <table className="mv-table">
                            <thead>
                              <tr>
                                <th>{t('details.columns.instance')}</th>
                                <th className="mv-col-tight">{t('details.columns.jobs')}</th>
                                <th className="mv-col-tight">{t('details.columns.memory')}</th>
                                <th className="mv-col-tight">{t('details.columns.cpu')}</th>
                                <th className="mv-col-tight">{t('common:fields.status')}</th>
                                <th className="mv-col-tight">{t('details.columns.registered')}</th>
                                <th className="mv-col-tight">{t('details.columns.lastHeartbeat')}</th>
                              </tr>
                            </thead>
                            <tbody>
                              {worker.instances.map((instance) => (
                                <tr key={instance.instanceId} className="mv-table-row">
                                  <td>
                                    {/* Hostname under the id, for the same reason worker
                                        sits under job name in the executions table. */}
                                    <code className="mv-table-code">{instance.instanceId}</code>
                                    <span className="mv-table-muted">
                                      {instance.hostName}
                                      {instance.ipAddress ? ` · ${instance.ipAddress}` : ''}
                                    </span>
                                  </td>
                                  <td className="mv-col-tight">{instance.currentJobs}</td>
                                  <td className="mv-col-tight">{formatBytes(instance.memoryBytes)}</td>
                                  <td className="mv-col-tight">{formatCpu(instance.cpuUsagePercent)}</td>
                                  <td className="mv-col-tight">{getStatusBadge(instance.status)}</td>
                                  <td className="mv-col-tight">{formatTimeSince(instance.registeredAt)}</td>
                                  <td className="mv-col-tight">{formatTimeSince(instance.lastHeartbeat)}</td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      </div>
                    )}
                  </div>
                </div>
              </div>
            )
          })}
        </div>
      )}

      {/* Auto-refresh indicator */}
      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          localStorage.setItem('workers_autoRefresh', newValue.toString())
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={30}
      />
    </div>
  )
}

export default WorkerList

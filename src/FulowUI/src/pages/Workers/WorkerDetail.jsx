import { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import { useTranslation, Trans } from 'react-i18next'
import workerService from '../../services/workerService'
import jobService from '../../services/jobService'
import Icon from '../../components/Icon'
import DetailHeader from '../../components/DetailHeader'
import Modal from '../../components/Modal'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonDetail } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import useRecordVisit from '../../hooks/useRecordVisit'
import { formatTimeSince, formatDurationMs } from '../../utils/dateUtils'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { getWorkerLanguage } from '../../utils/workerLanguage'
import { userCan } from '../../utils/permissions'
import { formatDateTimeIntl, formatNumber } from '../../i18n/format'
import { t as translate } from '../../i18n'
import { workerHealth, metaField, routingPatternList, formatBytes, formatCpu, responseTime, isDataStale, REFRESH_SECONDS } from './workerHealth'
import { InstanceSquares, CapacityBar, HealthBadge, ConnectionBadge, StaleNote } from './WorkerParts'
import { useLiveRefresh, useClock } from './useLiveRefresh'
import { workerConnectionLabel } from './workerProjects'
import useDataChanged from '../../hooks/useDataChanged'
import './WorkerList.css'
import './WorkerDetail.css'

const JOB_PAGE = 100

function readAutoRefresh() {
  try {
    const saved = localStorage.getItem('workers_autoRefresh')
    return saved !== null ? saved === 'true' : true
  } catch {
    return true
  }
}

function WorkerDetail() {
  const { t } = useTranslation('workerView')
  const { id } = useParams()
  const navigate = useNavigate()
  const [worker, setWorker] = useState(null)
  // The command palette lists the workers opened last.
  useRecordVisit(worker && { type: 'worker', id, name: worker.displayName || worker.workerId, subtitle: worker.displayName && worker.displayName !== worker.workerId ? worker.workerId : '', url: `/workers/${encodeURIComponent(id)}` })
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  // undefined while loading, null when the jobs could not be read.
  const [jobs, setJobs] = useState(undefined)
  const [jobTotal, setJobTotal] = useState(0)
  const now = useClock()
  // When the server answered: the worker's state is judged then, not against the ticking clock.
  const [asOf, setAsOf] = useState(null)
  const [refreshing, setRefreshing] = useState(false)
  const [refreshFailed, setRefreshFailed] = useState(false)
  const loadedRef = useRef(false)
  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(readAutoRefresh)
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const [deleting, setDeleting] = useState(false)
  const { modalProps, showConfirm, showSuccess, showError } = useModal()
  const canListJobs = userCan('ScheduledJobManagement.List')
  const canDelete = userCan('WorkerManagement.Delete')

  const loadWorker = useCallback(async () => {
    setRefreshing(true)
    try {
      const response = await workerService.getById(id)
      const data = response?.data && typeof response.data === 'object' && 'workerId' in response.data ? response.data : response?.data?.data ?? null
      const fetchedAt = new Date()
      setWorker(data)
      setAsOf(responseTime(response, fetchedAt))
      setLastRefreshTime(fetchedAt)
      setError(null)
      setRefreshFailed(false)
      loadedRef.current = true
    } catch (err) {
      console.error(err)
      // Once the worker is on screen, a failed refresh keeps it; the page says so when the data grows stale.
      if (loadedRef.current) setRefreshFailed(true)
      else setError(getApiErrorMessage(err, translate('workerView:detail.loadFailed')))
    } finally {
      setLoading(false)
      setRefreshing(false)
    }
  }, [id])

  useDataChanged(() => loadWorker())

  const loadJobs = useCallback(async () => {
    if (!canListJobs) return
    try {
      const response = await jobService.getAll({
        rowCount: JOB_PAGE,
        filtering: { criterias: [{ filterBy: 'WorkerId', value: id, type: 5 }] },
      })
      setJobs(response?.data?.data || (Array.isArray(response?.data) ? response.data : []))
      setJobTotal(response?.data?.totalDataCount ?? response?.totalDataCount ?? 0)
    } catch (err) {
      // The jobs are an extra on this page: without them the worker still shows.
      console.error(err)
      setJobs(null)
    }
  }, [id, canListJobs])

  useEffect(() => {
    setLoading(true)
    loadedRef.current = false
    loadWorker()
    loadJobs()
  }, [loadWorker, loadJobs])

  useLiveRefresh(loadWorker, autoRefreshEnabled)

  // States are judged as of the fetch; the seconds since then only move the "silent for" texts.
  const elapsedSeconds = lastRefreshTime ? Math.max(0, (now.getTime() - lastRefreshTime.getTime()) / 1000) : 0
  const health = useMemo(
    () => (worker ? workerHealth(worker, asOf ?? new Date(), elapsedSeconds) : null),
    [worker, asOf, elapsedSeconds]
  )
  const stale = !refreshing && isDataStale(lastRefreshTime, now)

  const jobsByType = useMemo(() => {
    const map = new Map()
    for (const job of jobs ?? []) map.set(job.jobType, (map.get(job.jobType) ?? 0) + 1)
    return map
  }, [jobs])

  const refresh = () => {
    loadWorker()
    loadJobs()
  }

  const handleDelete = async () => {
    try {
      const confirmed = await showConfirm(
        t('delete.confirm', { name: worker.workerId }),
        t('delete.title'),
        t('common:actions.delete'),
        t('common:actions.cancel')
      )
      if (!confirmed) return

      setDeleting(true)
      await workerService.delete(worker.workerId)
      reportToTour('worker deleted')
      await showSuccess(t('delete.success'))
      navigate('/workers')
    } catch (err) {
      console.error(err)
      await showError(getApiErrorMessage(err, t('delete.failed')))
    } finally {
      setDeleting(false)
    }
  }

  if (loading) return <SkeletonDetail />
  if (error) {
    return (
      <div className="page wk-page">
        <Link to="/workers" className="wk-backlink"><Icon name="arrow_back" size={18} />{t('detail.back')}</Link>
        <div className="error">{error}</div>
      </div>
    )
  }
  if (!worker || !health) return <div className="error">{t('detail.notFound')}</div>

  const metadata = health.metadata
  const language = getWorkerLanguage(metadata)
  const isExternal = metaField(metadata, 'isExternal')
  const jobConfigs = metaField(metadata, 'jobConfigs') ?? []
  const jobNames = worker.jobNames ?? []
  const patterns = worker.routingPatterns
  const patternFor = (name) => (patterns && !Array.isArray(patterns) && typeof patterns === 'object' ? patterns[name] : null)
  const configFor = (name) => jobConfigs.find(c => (c.jobType ?? c.JobType) === name)
  const onlineInstances = health.instances.filter(i => i.state === 'ok' || i.state === 'busy')
  const activeJobs = (jobs ?? []).filter(j => j.isActive).length
  const statusTone = health.tone === 'healthy' ? '' : health.tone === 'problem' ? ' wk-stat--warn' : ' wk-stat--bad'

  return (
    <div className="page wk-page wk-detail">
      <Modal {...modalProps} />

      <DetailHeader
        backTo="/workers"
        backLabel={t('detail.back')}
        icon={isExternal ? 'cloud_sync' : 'dns'}
        tone={health.tone === 'healthy' ? 'good' : health.tone === 'problem' ? 'warn' : 'bad'}
        title={worker.workerId}
        badges={<>
          <HealthBadge health={health} />
          {language && (
            <span className={`language-badge lang-${language.key}`}
              title={t('workers:card.builtWith', { sdk: language.sdkVersion ? `${language.label} ${language.sdkVersion}` : language.label })}>
              {language.label}
            </span>
          )}
          <ConnectionBadge worker={worker} />
          {isExternal && (
            <span className="wk-badge is-accent" title={t('workers:card.externalScheduler', { name: metaField(metadata, 'externalScheduler') || t('common:state.unknown') })}>
              <Icon name="cloud_sync" size={13} />{t('workers:card.external')}
            </span>
          )}
        </>}
        description={worker.displayName && worker.displayName !== worker.workerId ? worker.displayName : null}
        actions={<>
          {canListJobs && (
            <Link to={`/jobs?worker=${encodeURIComponent(worker.workerId)}`} className="dtl-btn dtl-btn--secondary" data-tour="workers.show-jobs">
              <Icon name="work" size={17} /> {t('detail.openJobs')}
            </Link>
          )}
          <button type="button" onClick={refresh} className="dtl-btn dtl-btn--secondary" disabled={refreshing}>
            <Icon name="refresh" size={17} /> {t('common:actions.refresh')}
          </button>
          {canDelete && (
            <button type="button" onClick={handleDelete} data-tour="workers.delete" className="dtl-btn dtl-btn--danger wk-icon-btn dh-icon-btn" disabled={deleting}
              title={t('delete.title')} aria-label={t('delete.title')}>
              {deleting ? <Icon name="progress_activity" size={17} className="dtl-spin" /> : <Icon name="delete" size={17} />}
            </button>
          )}
        </>}
        facts={[
          { key: 'version', icon: 'sell', label: t('detail.facts.version'), mono: true, value: worker.version ? `v${String(worker.version).replace(/^v/i, '')}` : '—' },
          {
            key: 'sdk',
            icon: 'code',
            label: t('detail.facts.sdk'),
            value: language ? (language.sdkVersion ? `${language.label} ${language.sdkVersion}` : language.label) : '—',
          },
          { key: 'registered', icon: 'event', label: t('detail.facts.registered'), value: worker.registeredAt ? formatDateTimeIntl(worker.registeredAt) : '—' },
          {
            key: 'jobTypes',
            icon: 'category',
            label: t('detail.jobTypes'),
            value: formatNumber(jobNames.length),
            sub: jobs ? t('detail.jobsUsing', { count: jobTotal }) : null,
          },
        ]}
      />

      {stale && <StaleNote since={lastRefreshTime} paused={!autoRefreshEnabled} failed={refreshFailed} onRefresh={refresh} />}

      <div className="wk-stats">
        <div className={`wk-stat${health.saturated ? ' wk-stat--warn' : ''}`}>
          <div className="wk-stat-l">{health.capacity ? t('card.capacity') : t('workers:stats.runningJobs')}</div>
          <div className="wk-stat-v">
            {formatNumber(worker.currentJobs || 0)}
            {health.capacity && <small> {t('card.ofSlots', { max: formatNumber(health.capacity.max) })}</small>}
          </div>
          {health.capacity
            ? <CapacityBar capacity={health.capacity} label={false} />
            : <div className="wk-stat-s">{t('stats.runningOn', { count: health.online })}</div>}
        </div>
        <div className={`wk-stat${statusTone}`}>
          <div className="wk-stat-l">{t('stats.onlineInstances')}</div>
          <div className="wk-stat-v">{formatNumber(health.online)} <small>/ {formatNumber(health.total)}</small></div>
          <div className="wk-stat-s"><InstanceSquares instances={health.instances} small /></div>
        </div>
        <div className="wk-stat">
          <div className="wk-stat-l">{t('stats.resources')}</div>
          <div className="wk-stat-v">{formatCpu(worker.cpuUsagePercent)} <small>· {formatBytes(worker.memoryBytes)}</small></div>
          <div className="wk-stat-s">{t('detail.acrossInstances', { count: onlineInstances.length || health.total })}</div>
        </div>
        <div className="wk-stat">
          <div className="wk-stat-l">{t('workers:card.lastHeartbeat')}</div>
          <div className="wk-stat-v wk-stat-v--sm">{formatTimeSince(worker.lastHeartbeat)}</div>
          <div className="wk-stat-s">
            {health.intervalSeconds
              ? t('detail.heartbeatEvery', { interval: formatDurationMs(health.intervalSeconds * 1000), timeout: formatDurationMs(health.timeoutSeconds * 1000) })
              : t('detail.heartbeatTimeout', { timeout: formatDurationMs(health.timeoutSeconds * 1000) })}
          </div>
        </div>
        {jobs && (
          <div className="wk-stat">
            <div className="wk-stat-l">{t('detail.jobs')}</div>
            <div className="wk-stat-v">{formatNumber(jobTotal)}</div>
            <div className="wk-stat-s">{t('detail.activeJobs', { count: activeJobs })}{jobTotal > jobs.length ? ` · ${t('detail.firstN', { count: jobs.length })}` : ''}</div>
          </div>
        )}
      </div>

      {health.silent.map(instance => (
        <div key={instance.instanceId} className="wk-attn">
          <Icon name="heart_broken" size={18} />
          <span>
            <Trans t={t} i18nKey="attention.silent"
              values={{ instance: instance.instanceId, worker: worker.workerId, age: formatDurationMs((instance.heartbeatAge ?? 0) * 1000), timeout: formatDurationMs(health.timeoutSeconds * 1000) }}
              components={{ b: <b /> }} />
            {instance.currentJobs > 0 && <> {t('attention.silentJobs', { count: instance.currentJobs })}</>}
          </span>
        </div>
      ))}
      {health.saturated && (
        <div className="wk-attn">
          <Icon name="speed" size={18} />
          <span><Trans t={t} i18nKey="attention.saturated" values={{ worker: worker.workerId, max: formatNumber(health.capacity.max) }} components={{ b: <b /> }} /></span>
        </div>
      )}
      {health.tone === 'offline' && (
        <div className="wk-attn is-bad">
          <Icon name="cloud_off" size={18} />
          <span><Trans t={t} i18nKey="attention.offline" count={1} values={{ count: 1, workers: worker.workerId }} components={{ b: <b /> }} /></span>
        </div>
      )}

      <div className="wk-dgrid">
        <div className="wk-col">
          <div className="wk-card-panel">
            <div className="wk-panel-h">
              <h3><Icon name="computer" size={17} />{t('detail.instances')} <span className="wk-n">{health.total}</span></h3>
              {health.intervalSeconds && <span className="wk-muted">{t('detail.heartbeatEveryShort', { interval: formatDurationMs(health.intervalSeconds * 1000) })}</span>}
            </div>
            {health.total === 0 ? (
              <div className="wk-panel-b wk-muted">{t('card.noInstances')}</div>
            ) : (
              <div className="wk-table-scroll">
                <table className="wk-table">
                  <thead>
                    <tr>
                      <th>{t('workers:details.columns.instance')}</th>
                      <th>{t('common:fields.status')}</th>
                      <th className="wk-num">{t('workers:details.columns.jobs')}</th>
                      <th className="wk-num">{t('workers:details.columns.cpu')}</th>
                      <th className="wk-num">{t('workers:details.columns.memory')}</th>
                      <th>{t('workers:details.columns.registered')}</th>
                      <th>{t('workers:details.columns.lastHeartbeat')}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {health.instances.map(instance => (
                      <tr key={instance.instanceId} className={instance.state === 'silent' ? 'is-warn' : instance.state === 'off' ? 'is-off' : ''}>
                        <td>
                          <code className="wk-mono">{instance.instanceId}</code>
                          {(instance.hostName || instance.ipAddress) && (
                            <div className="wk-muted wk-mono wk-small">{[instance.hostName, instance.ipAddress].filter(Boolean).join(' · ')}</div>
                          )}
                        </td>
                        <td><InstanceState instance={instance} /></td>
                        <td className="wk-num">{formatNumber(instance.currentJobs ?? 0)}</td>
                        <td className="wk-num">{formatCpu(instance.cpuUsagePercent)}</td>
                        <td className="wk-num">{formatBytes(instance.memoryBytes)}</td>
                        <td title={formatDateTimeIntl(instance.registeredAt)}>{formatTimeSince(instance.registeredAt)}</td>
                        <td title={formatDateTimeIntl(instance.lastHeartbeat)}>{formatTimeSince(instance.lastHeartbeat)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {canListJobs && (
            <div className="wk-card-panel">
              <div className="wk-panel-h">
                <h3><Icon name="work" size={17} />{t('detail.jobsTitle')} {jobs && <span className="wk-n">{formatNumber(jobTotal)}</span>}</h3>
                {jobs && jobTotal > 0 && (
                  <Link to={`/jobs?worker=${encodeURIComponent(worker.workerId)}`} className="wk-link">{t('detail.openJobs')}</Link>
                )}
              </div>
              {jobs === undefined ? (
                <div className="wk-panel-b wk-muted">{t('common:state.loading')}</div>
              ) : jobs === null ? (
                <div className="wk-panel-b wk-muted">{t('detail.jobsUnavailable')}</div>
              ) : jobs.length === 0 ? (
                <div className="wk-panel-b wk-muted">{t('detail.noJobs')}</div>
              ) : (
                <div className="wk-table-scroll">
                  <table className="wk-table">
                    <thead>
                      <tr>
                        <th>{t('detail.job')}</th>
                        <th>{t('workers:details.columns.jobType')}</th>
                        <th>{t('detail.schedule')}</th>
                        <th>{t('common:fields.status')}</th>
                      </tr>
                    </thead>
                    <tbody>
                      {jobs.map(job => (
                        <tr key={job.id} className="is-clickable" onClick={() => navigate(`/jobs/${job.id}`)}>
                          <td><Link to={`/jobs/${job.id}`} onClick={e => e.stopPropagation()} className="wk-link">{job.displayName || job.id}</Link></td>
                          <td><span className="wk-chip">{job.jobType || '—'}</span></td>
                          <td>{job.cronExpression ? <code className="wk-mono">{job.cronExpression}</code> : t('jobs:filters.oneTime')}</td>
                          <td>
                            <span className={`wk-badge ${job.isActive ? 'is-good' : 'is-neutral'}`}>
                              <span className="wk-dot" />{job.isActive ? t('common:values.active') : t('common:values.inactive')}
                            </span>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  {jobTotal > jobs.length && <div className="wk-panel-foot wk-muted">{t('detail.firstN', { count: jobs.length })}</div>}
                </div>
              )}
            </div>
          )}
        </div>

        <div className="wk-col">
          <div className="wk-card-panel">
            <div className="wk-panel-h"><h3>{t('detail.jobTypes')} <span className="wk-n">{jobNames.length}</span></h3></div>
            {jobNames.length === 0 ? (
              <div className="wk-panel-b wk-muted">{t('common:state.none')}</div>
            ) : (
              <div className="wk-panel-b wk-jtypes">
                {jobNames.map(name => {
                  const config = configFor(name)
                  const maxParallel = config?.maxParallelJobs ?? config?.MaxParallelJobs
                  const timeout = config?.executionTimeoutSeconds ?? config?.ExecutionTimeoutSeconds
                  const pattern = patternFor(name)
                  const facts = [
                    jobs ? t('detail.jobCount', { count: jobsByType.get(name) ?? 0 }) : null,
                    maxParallel ? t('detail.maxParallel', { count: maxParallel }) : null,
                    timeout ? t('detail.timeout', { value: formatDurationMs(timeout * 1000) }) : null,
                  ].filter(Boolean)

                  return (
                    <div key={name} className="wk-jtype">
                      <div className="wk-jtype-main">
                        <b>{name}</b>
                        {facts.length > 0 && <div className="wk-muted wk-small">{facts.join(' · ')}</div>}
                        {pattern && <div className="wk-mono wk-small wk-muted">{pattern}</div>}
                      </div>
                      {worker.jobDataDefinitions?.[name] && <span className="wk-badge is-neutral">{t('detail.dataSchema')}</span>}
                    </div>
                  )
                })}
              </div>
            )}
          </div>

          {(worker.connectsThrough || routingPatternList(patterns).length > 0) && (
            <div className="wk-card-panel">
              <div className="wk-panel-h"><h3>{t('stats.connection')}</h3><ConnectionBadge worker={worker} /></div>
              <div className="wk-panel-b">
                {worker.connectsThrough && (
                  <>
                    <div className="wk-transport">
                      <span className="wk-hop">{worker.workerId}</span>
                      <span className="wk-arr">⇄</span>
                      <span className="wk-hop is-accent">{worker.connectsThrough === 'Gateway' ? t('detail.hopGateway') : t('detail.hopBroker')}</span>
                      <span className="wk-arr">⇄</span>
                      <span className="wk-hop">Fulow</span>
                    </div>
                    <p className="wk-muted wk-small wk-para">{workerConnectionLabel(worker).title}</p>
                  </>
                )}
                {routingPatternList(patterns).length > 0 && (
                  <dl className="wk-kv">
                    <dt>{t('detail.routing')}</dt>
                    <dd className="wk-mono">{routingPatternList(patterns).join(' · ')}</dd>
                  </dl>
                )}
              </div>
            </div>
          )}

          <div className="wk-card-panel">
            <div className="wk-panel-h"><h3>{t('workers:details.systemInfo')}</h3></div>
            <div className="wk-panel-b">
              <dl className="wk-kv">
                <dt>{t('meta.version')}</dt><dd>{worker.version || '—'}</dd>
                <dt>{t('meta.sdk')}</dt><dd>{language ? `${language.label}${language.sdkVersion ? ` ${language.sdkVersion}` : ''}` : '—'}</dd>
                <dt>{t('meta.runtime')}</dt><dd>{language?.runtime || metaField(metadata, 'runtimeVersion') || '—'}</dd>
                <dt>{t('meta.os')}</dt><dd>{metaField(metadata, 'osVersion') || '—'}</dd>
                <dt>{t('meta.cpuCores')}</dt><dd>{metaField(metadata, 'processorCount') || '—'}</dd>
                <dt>{t('meta.heartbeatInterval')}</dt><dd>{health.intervalSeconds ? formatDurationMs(health.intervalSeconds * 1000) : '—'}</dd>
                <dt>{t('meta.registered')}</dt><dd>{worker.registeredAt ? formatDateTimeIntl(worker.registeredAt) : '—'}</dd>
                {isExternal && <><dt>{t('meta.externalScheduler')}</dt><dd>{metaField(metadata, 'externalScheduler') || '—'}</dd></>}
                {worker.projectName && <><dt>{t('meta.project')}</dt><dd>{worker.projectName}</dd></>}
              </dl>
            </div>
          </div>
        </div>
      </div>

      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          try { localStorage.setItem('workers_autoRefresh', newValue.toString()) } catch { /* ignore */ }
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={REFRESH_SECONDS}
      />
    </div>
  )
}

/** Status cell of the instances table. */
function InstanceState({ instance }) {
  const { t } = useTranslation('workerView')

  if (instance.state === 'silent') {
    return <span className="wk-badge is-warn"><span className="wk-dot" />{t('detail.silentFor', { age: formatDurationMs((instance.heartbeatAge ?? 0) * 1000) })}</span>
  }
  if (instance.state === 'off') {
    const zombie = instance.status === 'Zombie' || instance.status === 2
    return <span className="wk-badge is-bad"><span className="wk-dot" />{zombie ? t('workers:status.zombie') : t('workers:status.inactive')}</span>
  }
  return <span className={`wk-badge ${instance.state === 'busy' ? 'is-accent' : 'is-good'}`}><span className="wk-dot" />{t(`state.${instance.state}`)}</span>
}

export default WorkerDetail

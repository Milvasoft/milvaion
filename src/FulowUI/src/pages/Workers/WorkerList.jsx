import { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import { Link, useNavigate } from 'react-router-dom'
import workerService from '../../services/workerService'
import Icon from '../../components/Icon'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import ViewToggle from '../../components/ViewToggle'
import Select from '../../components/Select'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, FilterPanel, FilterField, ClearFilters, ToolbarEnd } from '../../components/ListPage'
import { SkeletonGrid } from '../../components/Skeleton'
import { formatTimeSince, formatDurationMs } from '../../utils/dateUtils'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { getWorkerLanguage } from '../../utils/workerLanguage'
import { formatNumber, formatPercent } from '../../i18n/format'
import { t as translate } from '../../i18n'
import { useProjects } from '../../contexts/ProjectContext'
import { userCan } from '../../utils/permissions'
import { canSeeAllWorkers } from './workerProjects'
import { workerHealth, routingPatternList, formatBytes, formatCpu, responseTime, isDataStale, REFRESH_SECONDS } from './workerHealth'
import { InstanceSquares, CapacityBar, HealthBadge, ConnectionBadge, StatusDot, StaleNote } from './WorkerParts'
import { useLiveRefresh, useClock } from './useLiveRefresh'
import useDataChanged from '../../hooks/useDataChanged'
import './WorkerList.css'

const MAX_ATTENTION = 3
const MAX_CHIPS = 3

const workerPath = (workerId) => `/workers/${encodeURIComponent(workerId)}`

function readStored(key, fallback) {
  try {
    return localStorage.getItem(key) ?? fallback
  } catch {
    return fallback
  }
}

function store(key, value) {
  try {
    localStorage.setItem(key, value)
  } catch { /* ignore */ }
}

function WorkerList() {
  const { t } = useTranslation('workerView')
  const navigate = useNavigate()
  const [workers, setWorkers] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const now = useClock()
  // When the server answered (its Date header, else the browser's clock): the workers' states are judged then.
  const [asOf, setAsOf] = useState(null)
  const [refreshing, setRefreshing] = useState(false)
  const [refreshFailed, setRefreshFailed] = useState(false)
  const loadedRef = useRef(false)
  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => readStored('workers_autoRefresh', 'true') === 'true')
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const [search, setSearch] = useState('')
  const [toneFilter, setToneFilter] = useState('all')
  const [connectionFilter, setConnectionFilter] = useState('all')
  const [view, setView] = useState(() => (readStored('workers_view', 'cards') === 'table' ? 'table' : 'cards'))
  const projects = useProjects()
  const showAllToggle = canSeeAllWorkers(projects, userCan)
  const [allProjects, setAllProjects] = useState(() => readStored('workers_allProjects', 'false') === 'true')
  const listAll = showAllToggle && allProjects

  const loadWorkers = useCallback(async () => {
    setRefreshing(true)
    try {
      const response = await workerService.getAll(listAll ? { allProjects: true } : {})

      let workerData = []
      if (response.data?.data) {
        workerData = response.data.data
      } else if (Array.isArray(response.data)) {
        workerData = response.data
      }

      const fetchedAt = new Date()
      setWorkers(workerData)
      setAsOf(responseTime(response, fetchedAt))
      setLastRefreshTime(fetchedAt)
      setError(null)
      setRefreshFailed(false)
      loadedRef.current = true
    } catch (err) {
      console.error(err)
      // Once the list is on screen, a failed refresh keeps it; the page says so when the data grows stale.
      if (loadedRef.current) setRefreshFailed(true)
      else setError(getApiErrorMessage(err, translate('workers:errors.load')))
    } finally {
      setLoading(false)
      setRefreshing(false)
    }
  }, [listAll])

  useDataChanged(() => loadWorkers())

  useEffect(() => {
    loadWorkers()
  }, [loadWorkers])

  useLiveRefresh(loadWorkers, autoRefreshEnabled)

  // States are judged as of the fetch; the seconds since then only move the "silent for" texts.
  const elapsedSeconds = lastRefreshTime ? Math.max(0, (now.getTime() - lastRefreshTime.getTime()) / 1000) : 0
  const rows = useMemo(
    () => workers.map(worker => ({ worker, health: workerHealth(worker, asOf ?? new Date(), elapsedSeconds) })),
    [workers, asOf, elapsedSeconds]
  )
  const stale = !refreshing && isDataStale(lastRefreshTime, now)

  const summary = useMemo(() => {
    const instances = rows.flatMap(r => r.health.instances)
    const onlineInstances = instances.filter(i => i.state === 'ok' || i.state === 'busy')
    const silent = instances.filter(i => i.state === 'silent').length
    const offline = instances.filter(i => i.state === 'off').length
    const running = workers.reduce((sum, w) => sum + (w.currentJobs || 0), 0)
    const liveRows = rows.filter(r => r.health.tone !== 'offline')
    const capacityKnown = liveRows.length > 0 && liveRows.every(r => r.health.capacity)
    const maxSlots = capacityKnown ? liveRows.reduce((sum, r) => sum + r.health.capacity.max, 0) : null
    const cpuValues = onlineInstances.map(i => i.cpuUsagePercent).filter(v => typeof v === 'number')
    const cpuAverage = cpuValues.length ? cpuValues.reduce((a, b) => a + b, 0) / cpuValues.length : null
    const memory = onlineInstances.reduce((sum, i) => sum + (i.memoryBytes || 0), 0)
    const busiest = liveRows.reduce((top, r) => (top === null || (r.worker.cpuUsagePercent ?? 0) > (top.worker.cpuUsagePercent ?? 0) ? r : top), null)
    const withConnection = workers.filter(w => w.connectsThrough)

    return {
      instances: instances.length,
      online: onlineInstances.length,
      silent,
      offline,
      running,
      maxSlots,
      cpuAverage,
      memory,
      busiest: busiest && liveRows.length > 1 ? busiest.worker : null,
      active: rows.filter(r => r.health.tone !== 'offline').length,
      broker: withConnection.filter(w => w.connectsThrough !== 'Gateway').length,
      gateway: withConnection.filter(w => w.connectsThrough === 'Gateway').length,
      hasConnection: withConnection.length > 0,
    }
  }, [rows, workers])

  const attention = useMemo(() => {
    const items = []

    for (const { worker, health } of rows) {
      if (health.tone === 'offline') continue
      for (const instance of health.silent) {
        items.push({ key: `s-${instance.instanceId}`, kind: 'silent', worker, instance, timeout: health.timeoutSeconds })
      }
      if (health.saturated) items.push({ key: `c-${worker.workerId}`, kind: 'saturated', worker, capacity: health.capacity })
    }

    const offline = rows.filter(r => r.health.tone === 'offline').map(r => r.worker)
    if (offline.length) items.push({ key: 'offline', kind: 'offline', workers: offline })

    return items
  }, [rows])

  const counts = useMemo(() => ({
    all: rows.length,
    healthy: rows.filter(r => r.health.tone === 'healthy').length,
    problem: rows.filter(r => r.health.tone === 'problem').length,
    offline: rows.filter(r => r.health.tone === 'offline').length,
  }), [rows])

  const visible = useMemo(() => {
    const term = search.trim().toLowerCase()

    return rows.filter(({ worker, health }) => {
      if (toneFilter !== 'all' && health.tone !== toneFilter) return false
      if (connectionFilter === 'gateway' && worker.connectsThrough !== 'Gateway') return false
      if (connectionFilter === 'broker' && (!worker.connectsThrough || worker.connectsThrough === 'Gateway')) return false
      if (!term) return true

      const haystack = [
        worker.workerId,
        worker.displayName,
        ...(worker.jobNames ?? []),
        ...health.instances.flatMap(i => [i.instanceId, i.hostName, i.ipAddress]),
      ]
      return haystack.some(value => value && String(value).toLowerCase().includes(term))
    })
  }, [rows, search, toneFilter, connectionFilter])

  const setScope = (all) => {
    setAllProjects(all)
    store('workers_allProjects', String(all))
  }

  const filterCount = (toneFilter !== 'all' ? 1 : 0) + (connectionFilter !== 'all' ? 1 : 0)

  const clearFilters = () => {
    setToneFilter('all')
    setConnectionFilter('all')
  }

  const header = (
    <ListHeader
      icon="engineering"
      title={t('workers:title')}
      meta={!loading && !error && <>
        <span>{t('list.workers', { count: workers.length })} · {t('list.instances', { count: summary.instances })}</span>
        {lastRefreshTime && <span>{t('list.refreshed', { time: formatTimeSince(lastRefreshTime) })}</span>}
        <span className={`wk-live${autoRefreshEnabled ? ' is-on' : ''}`}>
          <span className="wk-dot" />{autoRefreshEnabled ? t('list.live') : t('list.paused')}
        </span>
      </>}
      actions={<>
        {showAllToggle && (
          <div className="worker-scope-toggle" role="group" aria-label={t('workers:scope.label')}>
            <button type="button" className={!allProjects ? 'is-active' : ''} aria-pressed={!allProjects} data-tour="workers.this-project" onClick={() => setScope(false)}>
              {projects.current?.name ?? t('workers:scope.thisProject')}
            </button>
            <button type="button" className={allProjects ? 'is-active' : ''} aria-pressed={allProjects} data-tour="workers.all-projects" onClick={() => setScope(true)}>
              {t('workers:scope.allProjects')}
            </button>
          </div>
        )}
        <button onClick={loadWorkers} className="dtl-btn dtl-btn--secondary" disabled={refreshing}>
          <Icon name="refresh" size={18} />
          {t('common:actions.refresh')}
        </button>
      </>}
    />
  )

  if (loading) {
    return (
      <div className="page worker-list-page wk-page">
        {header}
        <SkeletonGrid cards={4} lines={4} />
      </div>
    )
  }
  if (error) return <div className="page worker-list-page wk-page">{header}<div className="error">{error}</div></div>

  return (
    <div className="page worker-list-page wk-page">
      {header}

      {stale && <StaleNote since={lastRefreshTime} paused={!autoRefreshEnabled} failed={refreshFailed} onRefresh={loadWorkers} />}

      {workers.length > 0 && (
        <div className="wk-stats">
          <div className="wk-stat">
            <div className="wk-stat-l">{t('workers:stats.totalWorkers')}</div>
            <div className="wk-stat-v">{formatNumber(workers.length)}</div>
            <div className="wk-stat-s">{t('stats.activeWorkers', { count: summary.active })}</div>
          </div>
          <div className={`wk-stat${summary.silent || summary.offline ? ' wk-stat--warn' : ''}`}>
            <div className="wk-stat-l">{t('stats.onlineInstances')}</div>
            <div className="wk-stat-v">{formatNumber(summary.online)} <small>/ {formatNumber(summary.instances)}</small></div>
            <div className="wk-stat-s">
              {summary.silent > 0
                ? t('stats.silent', { count: summary.silent })
                : summary.offline > 0 ? t('stats.offline', { count: summary.offline }) : t('stats.allReporting')}
            </div>
          </div>
          <div className="wk-stat">
            <div className="wk-stat-l">{summary.maxSlots ? t('card.capacity') : t('workers:stats.runningJobs')}</div>
            <div className="wk-stat-v">
              {formatNumber(summary.running)}
              {summary.maxSlots ? <small> {t('card.ofSlots', { max: formatNumber(summary.maxSlots) })}</small> : null}
            </div>
            {summary.maxSlots
              ? <CapacityBar capacity={{ used: summary.running, max: summary.maxSlots, ratio: Math.min(1, summary.running / summary.maxSlots) }} label={false} />
              : <div className="wk-stat-s">{t('stats.runningOn', { count: summary.online })}</div>}
          </div>
          <div className="wk-stat">
            <div className="wk-stat-l">{t('stats.resources')}</div>
            <div className="wk-stat-v">
              {summary.cpuAverage !== null ? formatPercent(summary.cpuAverage / 100) : '—'}
              <small> · {formatBytes(summary.memory)}</small>
            </div>
            <div className="wk-stat-s">
              {summary.busiest
                ? t('stats.busiest', { worker: summary.busiest.workerId, cpu: formatCpu(summary.busiest.cpuUsagePercent) })
                : t('stats.resourcesSub')}
            </div>
          </div>
          {summary.hasConnection && (
            <div className="wk-stat">
              <div className="wk-stat-l">{t('stats.connection')}</div>
              <div className="wk-stat-v wk-stat-v--sm">{t('stats.connectionValue', { broker: summary.broker, gateway: summary.gateway })}</div>
              <div className="wk-stat-s">{t('stats.connectionSub')}</div>
            </div>
          )}
        </div>
      )}

      {attention.length > 0 && (
        <div className="wk-attn-list">
          {attention.slice(0, MAX_ATTENTION).map(item => (
            <AttentionItem key={item.key} item={item} />
          ))}
          {attention.length > MAX_ATTENTION && (
            <div className="wk-attn-more">{t('attention.more', { count: attention.length - MAX_ATTENTION })}</div>
          )}
        </div>
      )}

      {workers.length === 0 ? (
        projects.enabled && !listAll ? (
          <div className="empty-state worker-empty-project">
            <Icon name="link_off" size={40} />
            <p>{t('workers:emptyProject.title', { project: projects.current?.name ?? t('workers:emptyProject.thisProject') })}</p>
            <small>{t('workers:emptyProject.text')}</small>
            <ol className="worker-empty-steps">
              <li>
                {userCan('ApiKeyManagement.Create')
                  ? <Trans t={t} i18nKey="workers:emptyProject.stepKey" components={{ code: <code />, navlink: <Link to="/settings/api-keys" /> }} />
                  : <Trans t={t} i18nKey="workers:emptyProject.stepKeyAsk" components={{ code: <code /> }} />}
              </li>
              <li>{t('workers:emptyProject.stepRun')}</li>
            </ol>
          </div>
        ) : (
          <div className="empty-state">
            <p>{t('workers:empty.title')}</p>
            <small>{t('workers:empty.text')}</small>
          </div>
        )
      ) : (
        <>
          <ListToolbar>
            <ListSearch value={search} onChange={setSearch} placeholder={t('toolbar.search')} />
            <SegmentedFilter
              label={t('toolbar.statusLabel')}
              value={toneFilter}
              onChange={setToneFilter}
              options={['all', 'healthy', 'problem', 'offline'].map(key => ({
                value: key,
                label: key === 'all' ? t('common:values.all') : t(`health.${key}`),
                count: counts[key],
              }))}
            />
            {summary.hasConnection && (
              <FilterPanel count={connectionFilter !== 'all' ? 1 : 0} onClear={() => setConnectionFilter('all')}>
                <FilterField label={t('stats.connection')} htmlFor="workerConnection">
                  <Select id="workerConnection" value={connectionFilter} onChange={(e) => setConnectionFilter(e.target.value)}>
                    {['all', 'broker', 'gateway'].map(key => (
                      <option key={key} value={key}>{t(`toolbar.connection.${key}`)}</option>
                    ))}
                  </Select>
                </FilterField>
              </FilterPanel>
            )}
            <ClearFilters count={filterCount} onClear={clearFilters} />
            <ToolbarEnd>
              <ViewToggle
                value={view}
                onChange={(mode) => { setView(mode); store('workers_view', mode) }}
                options={[
                  { value: 'cards', icon: 'grid_view', label: t('toolbar.cards') },
                  { value: 'table', icon: 'table_rows', label: t('toolbar.table') },
                ]}
              />
            </ToolbarEnd>
          </ListToolbar>

          {visible.length === 0 ? (
            <div className="empty-state"><p>{t('toolbar.noMatch')}</p></div>
          ) : view === 'cards' ? (
            <div className={`wk-grid${stale ? ' is-stale' : ''}`}>
              {visible.map(({ worker, health }) => <WorkerCard key={worker.workerId} worker={worker} health={health} />)}
            </div>
          ) : (
            <div className={`table-container mv-table-wrap wk-table-wrap${stale ? ' is-stale' : ''}`}>
              <table className="mv-table">
                <thead>
                  <tr>
                    <th>{t('table.worker')}</th>
                    <th className="mv-col-tight">{t('common:fields.status')}</th>
                    <th className="mv-col-tight">{t('table.instances')}</th>
                    <th>{t('table.jobs')}</th>
                    <th className="mv-col-tight">{t('workers:details.columns.cpu')}</th>
                    <th className="mv-col-tight">{t('workers:details.columns.memory')}</th>
                    {summary.hasConnection && <th className="mv-col-tight">{t('stats.connection')}</th>}
                    <th className="mv-col-tight">{t('workers:details.columns.lastHeartbeat')}</th>
                  </tr>
                </thead>
                <tbody>
                  {visible.map(({ worker, health }) => (
                    <tr key={worker.workerId} className="mv-table-row is-clickable" onClick={() => navigate(workerPath(worker.workerId))}>
                      <td>
                        <StatusDot health={health} />
                        <Link to={workerPath(worker.workerId)} className="wk-row-link" data-tour="workers.open" onClick={e => e.stopPropagation()}>{worker.workerId}</Link>
                        <span className="mv-table-muted">{[worker.version, t('list.jobTypes', { count: worker.jobNames?.length ?? 0 })].filter(Boolean).join(' · ')}</span>
                      </td>
                      <td className="mv-col-tight"><HealthBadge health={health} /></td>
                      <td className="mv-col-tight"><InstanceSquares instances={health.instances} small /></td>
                      <td>
                        {health.capacity
                          ? <CapacityBar capacity={health.capacity} />
                          : t('card.running', { count: worker.currentJobs || 0 })}
                      </td>
                      <td className="mv-col-tight">{formatCpu(worker.cpuUsagePercent)}</td>
                      <td className="mv-col-tight">{formatBytes(worker.memoryBytes)}</td>
                      {summary.hasConnection && <td className="mv-col-tight"><ConnectionBadge worker={worker} /></td>}
                      <td className="mv-col-tight">{formatTimeSince(worker.lastHeartbeat)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      )}

      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          store('workers_autoRefresh', newValue.toString())
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={REFRESH_SECONDS}
      />
    </div>
  )
}

/** One line of the attention banner. */
function AttentionItem({ item }) {
  const { t } = useTranslation('workerView')

  if (item.kind === 'offline') {
    const names = item.workers.map(w => w.workerId)
    return (
      <div className="wk-attn is-bad">
        <Icon name="cloud_off" size={18} />
        <span>
          <Trans t={t} i18nKey="attention.offline" count={names.length}
            values={{ count: names.length, workers: names.slice(0, 3).join(', ') + (names.length > 3 ? '…' : '') }}
            components={{ b: <b /> }} />
        </span>
        {names.length === 1 && <Link to={workerPath(names[0])} className="dtl-btn dtl-btn--secondary wk-sm">{t('attention.inspect')}</Link>}
      </div>
    )
  }

  if (item.kind === 'saturated') {
    return (
      <div className="wk-attn">
        <Icon name="speed" size={18} />
        <span>
          <Trans t={t} i18nKey="attention.saturated" values={{ worker: item.worker.workerId, max: formatNumber(item.capacity.max) }} components={{ b: <b /> }} />
        </span>
        <Link to={workerPath(item.worker.workerId)} className="dtl-btn dtl-btn--secondary wk-sm">{t('attention.inspect')}</Link>
      </div>
    )
  }

  const { instance, worker } = item
  return (
    <div className="wk-attn">
      <Icon name="heart_broken" size={18} />
      <span>
        <Trans t={t} i18nKey="attention.silent"
          values={{ instance: instance.instanceId, worker: worker.workerId, age: formatDurationMs((instance.heartbeatAge ?? 0) * 1000), timeout: formatDurationMs(item.timeout * 1000) }}
          components={{ b: <b /> }} />
        {instance.currentJobs > 0 && <> {t('attention.silentJobs', { count: instance.currentJobs })}</>}
      </span>
      <Link to={workerPath(worker.workerId)} className="dtl-btn dtl-btn--secondary wk-sm">{t('attention.inspect')}</Link>
    </div>
  )
}

/** A worker in the card grid. */
function WorkerCard({ worker, health }) {
  const { t } = useTranslation('workerView')
  const language = getWorkerLanguage(health.metadata)
  const isExternal = health.metadata?.isExternal || health.metadata?.IsExternal
  const jobNames = worker.jobNames ?? []
  const patterns = routingPatternList(worker.routingPatterns)
  const tone = health.tone === 'problem' ? ' is-warn' : health.tone === 'offline' ? ' is-off' : ''
  const subtitle = [
    language ? `${language.label}${language.sdkVersion ? ` ${language.sdkVersion}` : ''}` : null,
    worker.version ? `v${String(worker.version).replace(/^v/i, '')}` : null,
    t('list.instances', { count: health.total }),
  ].filter(Boolean).join(' · ')

  return (
    <Link to={workerPath(worker.workerId)} className={`wk-card${tone}`} data-tour="workers.open">
      <StatusDot health={health} corner />
      <div className="wk-card-h">
        <span className="wk-card-ico"><Icon name={isExternal ? 'cloud_sync' : 'dns'} size={18} /></span>
        <div className="wk-card-title">
          <div className="wk-card-name" title={worker.workerId}>{worker.workerId}</div>
          <div className="wk-card-sub" title={subtitle}>{subtitle}</div>
        </div>
      </div>

      <div className="wk-card-b">
        <div className="wk-inst-head">
          <div className="wk-card-tags">
            <ConnectionBadge worker={worker} />
            {isExternal && (
              <span className="wk-badge is-accent" title={t('workers:card.externalScheduler', { name: health.metadata?.externalScheduler || health.metadata?.ExternalScheduler || t('common:state.unknown') })}>
                <Icon name="cloud_sync" size={13} />{t('workers:card.external')}
              </span>
            )}
          </div>
          <span className="wk-muted" title={health.instances.map(i => `${i.instanceId}: ${i.state}`).join('\n')}>{t('workerView:card.online', { online: health.online, total: health.total })}</span>
        </div>

        {health.capacity
          ? <CapacityBar capacity={health.capacity} />
          : null}

        <div className="wk-metrics">
          <div className="wk-metric">{t('workers:details.columns.cpu')}<b>{formatCpu(worker.cpuUsagePercent)}</b></div>
          <div className="wk-metric">{t('workers:details.columns.memory')}<b>{formatBytes(worker.memoryBytes)}</b></div>
        </div>

        {jobNames.length > 0 && (
          <div className="wk-chips" title={jobNames.join(', ')}>
            {jobNames.slice(0, MAX_CHIPS).map(name => <span key={name} className="wk-chip">{name}</span>)}
            {jobNames.length > MAX_CHIPS && <span className="wk-chip">{t('card.more', { count: jobNames.length - MAX_CHIPS })}</span>}
          </div>
        )}

        {patterns.length > 0 && (
          <div className="wk-patterns" title={patterns.join(', ')}>
            <Icon name="alt_route" size={14} />
            <span className="wk-mono">{patterns.slice(0, MAX_CHIPS).join(' · ')}{patterns.length > MAX_CHIPS ? ' …' : ''}</span>
          </div>
        )}
      </div>

      <div className="wk-card-f">
        {health.silent.length > 0 ? (
          <span className="wk-warn"><span className="wk-dot" />{t('card.silentFooter', { count: health.silent.length, age: formatDurationMs((health.silent[0].heartbeatAge ?? 0) * 1000) })}</span>
        ) : health.tone === 'offline' ? (
          <span className="wk-bad"><span className="wk-dot" />{t('health.offline')} · {formatTimeSince(worker.lastHeartbeat)}</span>
        ) : (
          <span><span className="wk-dot wk-good" />{t('card.lastHeartbeat', { time: formatTimeSince(worker.lastHeartbeat) })}</span>
        )}
        <span className="wk-card-f-end">{t('card.running', { count: worker.currentJobs || 0 })}</span>
      </div>
    </Link>
  )
}

export default WorkerList

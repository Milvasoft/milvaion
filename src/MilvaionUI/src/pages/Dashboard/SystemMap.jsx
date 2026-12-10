import { useState, useEffect, useLayoutEffect, useCallback, useMemo, useRef } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import workerService from '../../services/workerService'
import Icon from '../../components/Icon'
import { formatNumber } from '../../i18n/format'
import './SystemMap.css'

/*
 * Live system map on the dashboard, prefixed `sm-`.
 *
 * Inputs -> Milvaion API (and its background services) -> infrastructure -> workers, with the
 * connections drawn between them. Every figure comes from data the dashboard already has
 * (/dashboard, /healthcheck/ready) plus the worker list; a component is drawn only when that
 * data shows it exists (a gateway only if a worker connects through one, a broker only if a
 * health check reports it). Nothing is estimated or made up: a service the API does not report a
 * figure for shows what it does instead of a number.
 *
 * Cost: one poll every 3 s while the tab is visible and the map is not paused (the dashboard's
 * own refresh plus the worker list). The flow along the wires is a CSS dash animation, stopped by
 * the pause button, a hidden tab and prefers-reduced-motion.
 */

const POLL_MS = 3000
const MAX_WORKERS = 10

const exact = (value) => formatNumber(Number(value ?? 0))

/** Worker and instance statuses arrive as names or as enum ordinals. */
const STATUS_BY_ORDINAL = { 0: 'Active', 1: 'Inactive', 2: 'Zombie' }
const statusName = (status) => STATUS_BY_ORDINAL[status] ?? status ?? 'Unknown'

const HEALTH_TONE = { Healthy: 'ok', Degraded: 'warn', Unhealthy: 'bad' }

/** A health check's role, from its name and tags. */
function checkRole(check) {
  const haystack = `${check.name || ''} ${(check.tags || []).join(' ')}`.toLowerCase()

  if (/gateway/.test(haystack)) return 'gateway'
  if (/rabbit|kafka|mq|messaging/.test(haystack)) return 'broker'
  if (/redis|cache/.test(haystack)) return 'cache'
  if (/postgres|database|sql/.test(haystack)) return 'database'

  return 'other'
}

const ROLE_ORDER = { broker: 0, gateway: 1, cache: 2, database: 3, other: 4 }
const ROLE_ICON = { broker: 'swap_horiz', gateway: 'router', cache: 'bolt', database: 'database', other: 'build' }

/** A .NET TimeSpan ("00:00:00.0123") or a number of milliseconds, as milliseconds. */
function toMs(duration) {
  if (duration == null || duration === '') return null
  if (typeof duration === 'number') return duration

  if (String(duration).includes(':')) {
    const [h, m, rest] = String(duration).split(':')
    const seconds = parseFloat(rest || '0')

    return (parseInt(h, 10) * 3600 + parseInt(m, 10) * 60 + seconds) * 1000
  }

  const ms = parseFloat(duration)

  return Number.isFinite(ms) ? ms : null
}

/** Flow speed: the busier a connection, the faster its dashes move (0.8 s to 3 s a cycle). */
const flowSeconds = (rate) => Math.max(0.8, Math.min(3, 3 - Math.log10(Number(rate) + 1)))

function useReducedMotion() {
  const query = '(prefers-reduced-motion: reduce)'
  const [reduced, setReduced] = useState(() => typeof window !== 'undefined' && !!window.matchMedia?.(query).matches)

  useEffect(() => {
    const media = window.matchMedia?.(query)

    if (!media) return undefined

    const onChange = () => setReduced(media.matches)

    media.addEventListener?.('change', onChange)

    return () => media.removeEventListener?.('change', onChange)
  }, [])

  return reduced
}

function usePageVisible() {
  const [visible, setVisible] = useState(() => typeof document === 'undefined' || document.visibilityState !== 'hidden')

  useEffect(() => {
    const onChange = () => setVisible(document.visibilityState !== 'hidden')

    document.addEventListener('visibilitychange', onChange)

    return () => document.removeEventListener('visibilitychange', onChange)
  }, [])

  return visible
}

/* ── Pieces ──────────────────────────────────────────────────────────────── */

function Node({ id, register, tone = 'neutral', icon, title, sub, extra, onClick, label, className = '', pulse }) {
  return (
    <button
      type="button"
      ref={register(id)}
      className={`sm-node sm-is-${tone} ${className}`}
      onClick={onClick}
      title={label}
      aria-label={label ? `${title}. ${label}` : title}
    >
      <span className="sm-node-t">
        {icon && <Icon name={icon} size={15} />}
        <span className="sm-node-name">{title}</span>
        <span className={`sm-dot${pulse ? ' sm-pulse' : ''}`} aria-hidden="true" />
      </span>
      {sub && <span className="sm-node-s">{sub}</span>}
      {extra}
    </button>
  )
}

function InstanceSquares({ instances }) {
  if (!instances.length) return null

  return (
    <span className="sm-inst" aria-hidden="true">
      {instances.slice(0, 12).map((instance, index) => {
        const status = statusName(instance.status)
        const cls = status === 'Zombie' ? 'is-stale' : status === 'Inactive' ? 'is-off' : instance.currentJobs > 0 ? 'is-busy' : ''

        return <i key={instance.instanceId || index} className={cls} />
      })}
      {instances.length > 12 && <em>+{instances.length - 12}</em>}
    </span>
  )
}

/* ── Map ─────────────────────────────────────────────────────────────────── */

function SystemMap({ stats, checks = [], refresh }) {
  const { t } = useTranslation('systemMap')
  const navigate = useNavigate()

  const [workers, setWorkers] = useState(null)
  const [workersError, setWorkersError] = useState(false)
  const [paused, setPaused] = useState(() => {
    try {
      return localStorage.getItem('dashboard_systemMap_paused') === 'true'
    } catch {
      return false
    }
  })

  const reducedMotion = useReducedMotion()
  const visible = usePageVisible()

  /* ── Data ──────────────────────────────────────────────────────────── */

  const deniedRef = useRef(false)
  const refreshRef = useRef(refresh)

  useEffect(() => { refreshRef.current = refresh }, [refresh])

  const loadWorkers = useCallback(async () => {
    if (deniedRef.current) return

    try {
      const response = await workerService.getAll()
      const data = response?.data?.data ?? (Array.isArray(response?.data) ? response.data : [])

      setWorkers(Array.isArray(data) ? data : [])
      setWorkersError(false)
    } catch (err) {
      const status = err?.response?.status

      // No permission to list workers: stop asking every three seconds.
      if (status === 401 || status === 403) deniedRef.current = true

      setWorkersError(true)
    }
  }, [])

  // The dashboard has just loaded its own figures, so the first round only needs the workers.
  useEffect(() => { loadWorkers() }, [loadWorkers])

  const staleRef = useRef(false)

  useEffect(() => {
    if (paused || !visible) {
      staleRef.current = true

      return undefined
    }

    let cancelled = false
    let timer

    const tick = async () => {
      await Promise.all([refreshRef.current?.(), loadWorkers()])

      if (!cancelled) timer = setTimeout(tick, POLL_MS)
    }

    // Coming back from a hidden tab or a pause, the figures are old: fetch at once.
    if (staleRef.current) {
      staleRef.current = false
      tick()
    } else {
      timer = setTimeout(tick, POLL_MS)
    }

    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [paused, visible, loadWorkers])

  const togglePause = () => {
    const next = !paused

    setPaused(next)

    try {
      localStorage.setItem('dashboard_systemMap_paused', String(next))
    } catch { /* ignore */ }
  }

  /* ── Model ─────────────────────────────────────────────────────────── */

  const period = t('dashboard:period.inline')
  const apiUp = !!stats
  const epm = Number(stats?.executionsPerMinute || 0)
  const queued = Number(stats?.queuedJobs || 0)
  const running = Number(stats?.runningJobs || 0)
  const failed = Number(stats?.failedJobs || 0) + Number(stats?.timedOutJobs || 0)

  const infra = useMemo(() => {
    const nodes = (checks || []).map((check, index) => ({
      id: `chk-${index}`,
      check,
      role: checkRole(check),
      tone: HEALTH_TONE[check.status] || 'idle',
    }))

    return nodes.sort((a, b) => ROLE_ORDER[a.role] - ROLE_ORDER[b.role])
  }, [checks])

  const brokerNode = infra.find(n => n.role === 'broker')
  const databaseNode = infra.find(n => n.role === 'database')
  const cacheNode = infra.find(n => n.role === 'cache')
  const gatewayCheck = infra.find(n => n.role === 'gateway')

  /* With no broker check the transport is PostgreSQL itself (its check covers it). */
  const queueNode = brokerNode || databaseNode

  const workerModel = useMemo(() => {
    const list = (workers || []).map(worker => {
      const status = statusName(worker.status)
      const instances = Array.isArray(worker.instances) ? worker.instances : []
      const active = instances.filter(i => statusName(i.status) === 'Active').length
      const zombie = instances.some(i => statusName(i.status) === 'Zombie') || status === 'Zombie'
      const metadata = worker.metadata && typeof worker.metadata === 'object' ? worker.metadata : null

      let tone = 'ok'

      if (status === 'Inactive') tone = 'idle'
      else if (zombie || (instances.length > 0 && active < instances.length)) tone = 'warn'

      return {
        worker,
        status,
        instances,
        active,
        tone,
        viaGateway: worker.connectsThrough === 'Gateway',
        external: !!(metadata?.isExternal || metadata?.IsExternal),
      }
    })

    // Problems first, then the busiest; ties by name so the layout does not jump between polls.
    const rank = { warn: 0, ok: 1, idle: 2 }

    return list.sort((a, b) => (rank[a.tone] - rank[b.tone])
      || ((b.worker.currentJobs || 0) - (a.worker.currentJobs || 0))
      || String(a.worker.workerId).localeCompare(String(b.worker.workerId)))
  }, [workers])

  const shownWorkers = useMemo(() => workerModel.slice(0, MAX_WORKERS), [workerModel])
  const hiddenWorkers = workerModel.length - shownWorkers.length
  const gatewayWorkers = useMemo(() => workerModel.filter(w => w.viaGateway), [workerModel])
  const externalWorkers = useMemo(() => workerModel.filter(w => w.external), [workerModel])
  const showGateway = !!gatewayCheck || gatewayWorkers.length > 0
  const totalInstances = workerModel.reduce((sum, w) => sum + w.instances.length, 0)
  const activeInstances = workerModel.reduce((sum, w) => sum + w.active, 0)

  const gatewayTone = gatewayCheck
    ? gatewayCheck.tone
    : gatewayWorkers.some(w => w.tone === 'ok') ? 'ok' : gatewayWorkers.some(w => w.tone === 'warn') ? 'warn' : 'idle'

  /* ── Wires ─────────────────────────────────────────────────────────── */

  const edges = useMemo(() => {
    const list = []
    const add = (from, to, kind, rate = 0, opts = {}) => list.push({ from, to, kind, rate, ...opts })

    add('in-sched', 'svc-dispatch', 'hot', epm)
    add('in-manual', 'api-head', 'base', epm)
    add('in-hook', 'svc-workflow', 'base', 0)
    add('in-flow', 'svc-workflow', 'base', 0)

    if (queueNode) {
      add('svc-dispatch', queueNode.id, 'hot', epm || queued)
      add('svc-status', queueNode.id, 'status', running, { reverse: true })
    }
    if (databaseNode) {
      add('svc-logs', databaseNode.id, 'status', running)
      add('svc-fail', databaseNode.id, 'base', 0)
    }
    if (cacheNode) add('svc-discovery', cacheNode.id, 'status', totalInstances ? 1 : 0, { reverse: true })
    else if (databaseNode) add('svc-discovery', databaseNode.id, 'status', totalInstances ? 1 : 0, { reverse: true })

    if (showGateway && queueNode) add(queueNode.id, 'infra-gateway', 'gw', gatewayWorkers.length ? epm : 0, { vertical: true })

    shownWorkers.forEach(({ worker, viaGateway, tone }) => {
      const from = viaGateway && showGateway ? 'infra-gateway' : queueNode?.id || 'svc-dispatch'
      const kind = tone === 'warn' ? 'warn' : viaGateway ? 'gw' : 'hot'

      add(from, `w-${worker.workerId}`, kind, worker.currentJobs || 0)
    })

    if (hiddenWorkers > 0) add(queueNode?.id || 'svc-dispatch', 'w-more', 'base', 0)

    return list
  }, [epm, queued, running, queueNode, databaseNode, cacheNode, showGateway, gatewayWorkers.length, shownWorkers, hiddenWorkers, totalInstances])

  const wrapRef = useRef(null)
  const nodeRefs = useRef(new Map())
  const registerCache = useRef(new Map())

  const register = useCallback((id) => {
    if (!registerCache.current.has(id)) {
      registerCache.current.set(id, (el) => {
        if (el) nodeRefs.current.set(id, el)
        else nodeRefs.current.delete(id)
      })
    }

    return registerCache.current.get(id)
  }, [])

  const [paths, setPaths] = useState({ d: [], w: 0, h: 0 })

  const measure = useCallback(() => {
    const wrap = wrapRef.current

    if (!wrap) return

    const base = wrap.getBoundingClientRect()
    const box = (id) => {
      const el = nodeRefs.current.get(id)

      if (!el) return null

      const r = el.getBoundingClientRect()

      return { l: r.left - base.left, r: r.right - base.left, t: r.top - base.top, b: r.bottom - base.top, cy: (r.top + r.bottom) / 2 - base.top }
    }

    const d = edges.map(edge => {
      const a = box(edge.from)
      const b = box(edge.to)

      if (!a || !b) return null

      if (edge.vertical) {
        const x = a.l + 28

        return `M${x.toFixed(1)} ${a.b.toFixed(1)} L${x.toFixed(1)} ${b.t.toFixed(1)}`
      }

      const x1 = a.r
      const y1 = a.cy
      const x2 = b.l
      const y2 = b.cy
      const m = (x1 + x2) / 2

      return `M${x1.toFixed(1)} ${y1.toFixed(1)} C${m.toFixed(1)} ${y1.toFixed(1)},${m.toFixed(1)} ${y2.toFixed(1)},${x2.toFixed(1)} ${y2.toFixed(1)}`
    })

    const next = { d, w: Math.round(base.width), h: Math.round(base.height) }

    setPaths(current => (current.w === next.w && current.h === next.h && current.d.join('|') === d.join('|') ? current : next))
  }, [edges])

  useLayoutEffect(() => { measure() })

  useEffect(() => {
    const wrap = wrapRef.current

    if (!wrap || typeof ResizeObserver === 'undefined') return undefined

    const observer = new ResizeObserver(() => measure())

    observer.observe(wrap)

    return () => observer.disconnect()
  }, [measure])

  /* ── Render ────────────────────────────────────────────────────────── */

  const animating = !paused && visible && !reducedMotion
  const liveState = paused ? 'paused' : visible ? 'live' : 'hidden'

  const go = (path, state) => () => navigate(path, state ? { state } : undefined)
  const goStatus = (status) => go('/executions', { filterByStatus: status })

  const healthLabel = (status) => t(`dashboard:health.status.${status || 'Unknown'}`, { defaultValue: status || 'Unknown' })

  const infraSub = (node) => {
    const ms = toMs(node.check.duration)
    const role = node.role === 'database' && !brokerNode ? t('infra.role.databaseQueue') : t(`infra.role.${node.role}`)
    const parts = [role, healthLabel(node.check.status)]

    if (ms != null) parts.push(t('common:time.units.ms', { count: Math.round(ms) }))

    return parts.join(' · ')
  }

  /* The gateway sits directly under the node jobs are queued on, so the wire between them is a
     short vertical drop. */
  const infraNodes = infra.filter(n => n.role !== 'gateway')
  const gatewayAt = queueNode ? infraNodes.indexOf(queueNode) + 1 : 0

  const renderInfra = (node) => (
    <Node key={node.id} id={node.id} register={register} icon={ROLE_ICON[node.role]} tone={node.tone} title={node.check.name} sub={infraSub(node)} onClick={go('/admin')} label={t('goto.health')} />
  )

  return (
    <section className="sm-card" aria-labelledby="sm-title">
      <header className="sm-head">
        <h2 id="sm-title">
          <Icon name="hub" size={18} />
          {t('title')}
          <span className={`sm-live is-${liveState}`}>
            <span className="sm-live-dot" aria-hidden="true" />
            {t(`state.${liveState}`)}
          </span>
        </h2>

        <div className="sm-head-figures">
          <button type="button" onClick={goStatus(0)} title={t('goto.executions')}>
            <b>{apiUp ? exact(queued) : '—'}</b>{t('figures.queued')}
          </button>
          <button type="button" onClick={goStatus(1)} title={t('goto.executions')}>
            <b>{apiUp ? exact(running) : '—'}</b>{t('figures.running')}
          </button>
          <button type="button" onClick={go('/failed-executions')} title={t('goto.failures')} className={failed > 0 ? 'is-bad' : undefined}>
            <b>{apiUp ? exact(failed) : '—'}</b>{t('figures.failed', { period })}
          </button>
          <span>
            <b>{apiUp ? formatNumber(epm, { maximumFractionDigits: 1 }) : '—'}</b>{t('figures.perMinute')}
          </span>
        </div>

        <button type="button" className="btn btn-secondary sm-pause" onClick={togglePause} aria-pressed={paused}>
          <Icon name={paused ? 'play_arrow' : 'pause'} size={16} />
          {paused ? t('resume') : t('pause')}
        </button>
      </header>

      <div className="sm-scroll">
        <div className={`sm-map${animating ? '' : ' sm-still'}`} ref={wrapRef}>
          <svg className="sm-wires" width={paths.w} height={paths.h} aria-hidden="true">
            {edges.map((edge, index) => {
              const d = paths.d[index]

              if (!d) return null

              return (
                <g key={`${edge.from}>${edge.to}`} className={`sm-k-${edge.kind}`}>
                  <path className="sm-wire" d={d} />
                  {edge.rate > 0 && (
                    <path
                      className={`sm-flow${edge.reverse ? ' is-reverse' : ''}`}
                      d={d}
                      style={{ animationDuration: `${flowSeconds(edge.rate).toFixed(2)}s` }}
                    />
                  )}
                </g>
              )
            })}
          </svg>

          {/* ── Inputs ── */}
          <div className="sm-col">
            <span className="sm-col-label">{t('columns.inputs')}</span>
            <Node id="in-sched" register={register} icon="schedule" title={t('inputs.schedules.title')} sub={t('inputs.schedules.sub')} onClick={go('/jobs')} label={t('goto.jobs')} />
            <Node id="in-manual" register={register} icon="touch_app" title={t('inputs.manual.title')} sub={t('inputs.manual.sub')} onClick={go('/executions')} label={t('goto.executions')} />
            <Node id="in-hook" register={register} icon="webhook" title={t('inputs.webhooks.title')} sub={t('inputs.webhooks.sub')} onClick={go('/workflows')} label={t('goto.workflows')} />
            <Node id="in-flow" register={register} icon="account_tree" title={t('inputs.workflows.title')} sub={t('inputs.workflows.sub')} onClick={go('/workflows')} label={t('goto.workflows')} />
          </div>

          {/* ── API ── */}
          <div className="sm-col sm-col-api">
            <span className="sm-col-label">{t('columns.api')}</span>
            <div className="sm-api">
              <button
                type="button"
                ref={register('api-head')}
                className={`sm-api-head sm-is-${apiUp ? 'ok' : 'bad'}`}
                onClick={go('/admin')}
                title={t('goto.health')}
              >
                <span className="sm-logo" aria-hidden="true" />
                <span className="sm-api-text">
                  <b>{t('api.title')}</b>
                  <small>{apiUp ? t('api.throughput', { value: formatNumber(epm, { maximumFractionDigits: 1 }) }) : t('api.noAnswer')}</small>
                </span>
                <span className="sm-dot" aria-hidden="true" />
              </button>

              <div className="sm-mods">
                <Node
                  id="svc-dispatch" register={register} className="sm-mod" icon="send" tone={apiUp ? 'neutral' : 'idle'} pulse={queued > 0 || epm > 0}
                  title={t('services.dispatcher.title')}
                  sub={apiUp ? (queued > 0 ? t('services.dispatcher.queued', { count: queued, value: exact(queued) }) : t('services.dispatcher.idle')) : '—'}
                  onClick={goStatus(0)} label={t('goto.executions')}
                />
                <Node
                  id="svc-status" register={register} className="sm-mod" icon="monitor_heart" tone={apiUp ? 'neutral' : 'idle'} pulse={running > 0}
                  title={t('services.status.title')}
                  sub={apiUp ? (running > 0 ? t('services.status.running', { count: running, value: exact(running) }) : t('services.status.idle')) : '—'}
                  onClick={goStatus(1)} label={t('goto.executions')}
                />
                <Node
                  id="svc-workflow" register={register} className="sm-mod" icon="account_tree" tone={apiUp ? 'neutral' : 'idle'}
                  title={t('services.workflow.title')} sub={t('services.workflow.sub')}
                  onClick={go('/workflows')} label={t('goto.workflows')}
                />
                <Node
                  id="svc-logs" register={register} className="sm-mod" icon="receipt_long" tone={apiUp ? 'neutral' : 'idle'}
                  title={t('services.logs.title')} sub={t('services.logs.sub')}
                  onClick={go('/logs')} label={t('goto.logs')}
                />
                <Node
                  id="svc-fail" register={register} className="sm-mod" icon="report" tone={!apiUp ? 'idle' : failed > 0 ? 'warn' : 'neutral'}
                  title={t('services.failures.title')}
                  sub={apiUp ? (failed > 0 ? t('services.failures.failed', { count: failed, value: exact(failed), period }) : t('services.failures.none', { period })) : '—'}
                  onClick={go('/failed-executions')} label={t('goto.failures')}
                />
                <Node
                  id="svc-zombie" register={register} className="sm-mod" icon="skull" tone={apiUp ? 'neutral' : 'idle'}
                  title={t('services.zombie.title')} sub={t('services.zombie.sub')}
                  onClick={goStatus(1)} label={t('goto.executions')}
                />
                <Node
                  id="svc-discovery" register={register} className="sm-mod" icon="radar"
                  tone={workers == null ? 'idle' : activeInstances < totalInstances ? 'warn' : 'neutral'}
                  title={t('services.discovery.title')}
                  sub={workers == null ? '—' : t('services.discovery.instances', { count: totalInstances, value: exact(totalInstances), active: exact(activeInstances) })}
                  onClick={go('/workers')} label={t('goto.workers')}
                />
                {externalWorkers.length > 0 && (
                  <Node
                    id="svc-external" register={register} className="sm-mod" icon="cloud_sync" tone="neutral"
                    title={t('services.external.title')}
                    sub={t('services.external.workers', { count: externalWorkers.length, value: exact(externalWorkers.length) })}
                    onClick={go('/workers')} label={t('goto.workers')}
                  />
                )}
              </div>
            </div>
          </div>

          {/* ── Infrastructure ── */}
          <div className="sm-col">
            <span className="sm-col-label">{t('columns.infra')}</span>

            {infra.length === 0 && <p className="sm-note">{t('infra.none')}</p>}

            {infraNodes.slice(0, gatewayAt).map(renderInfra)}

            {showGateway && (
              <Node
                id="infra-gateway" register={register} icon="router" tone={gatewayTone} className="sm-gw"
                title={gatewayCheck?.check.name || t('infra.gateway.title')}
                sub={gatewayCheck && !gatewayWorkers.length
                  ? infraSub(gatewayCheck)
                  : t('infra.gateway.sub', { count: gatewayWorkers.length, value: exact(gatewayWorkers.length) })}
                onClick={go('/workers')} label={t('goto.workers')}
              />
            )}

            {infraNodes.slice(gatewayAt).map(renderInfra)}
          </div>

          {/* ── Workers ── */}
          <div className="sm-col sm-col-workers">
            <span className="sm-col-label">
              {t('columns.workers')}
              {apiUp && Number(stats?.workerMaxCapacity) > 0 && (
                <em>{t('workers.capacity', { used: exact(stats.workerCurrentJobs), total: exact(stats.workerMaxCapacity) })}</em>
              )}
            </span>

            {workers == null && !workersError && <p className="sm-note">{t('workers.loading')}</p>}
            {workersError && workers == null && <p className="sm-note">{t('workers.error')}</p>}
            {workers != null && workerModel.length === 0 && <p className="sm-note">{t('workers.none')}</p>}

            {shownWorkers.map(({ worker, status, instances, active, tone, viaGateway }) => {
              const cpu = Number(worker.cpuUsagePercent)
              const hasCpu = Number.isFinite(cpu) && worker.cpuUsagePercent != null
              const runningJobs = worker.currentJobs || 0
              const parts = [
                t('workers.instances', { count: instances.length, value: exact(instances.length) }),
                runningJobs > 0 ? t('workers.running', { count: runningJobs, value: exact(runningJobs) }) : t('workers.idle'),
              ]

              if (hasCpu) parts.push(t('workers.cpu', { value: formatNumber(cpu / 100, { style: 'percent', maximumFractionDigits: 0 }) }))

              return (
                <Node
                  key={worker.workerId}
                  id={`w-${worker.workerId}`}
                  register={register}
                  className={`sm-worker${viaGateway ? ' is-gw' : ''}`}
                  icon="engineering"
                  tone={tone}
                  pulse={runningJobs > 0}
                  title={worker.displayName || worker.workerId}
                  sub={parts.join(' · ')}
                  label={`${t('goto.worker')} · ${t(`workers.status.${status}`, { defaultValue: status })}${instances.length ? ` · ${t('workers.activeOf', { active: exact(active), total: exact(instances.length) })}` : ''}`}
                  onClick={go(`/workers/${encodeURIComponent(worker.workerId)}`)}
                  extra={
                    <span className="sm-worker-foot">
                      <InstanceSquares instances={instances} />
                      {hasCpu && (
                        <span className="sm-load" aria-hidden="true">
                          <span className={cpu >= 80 ? 'is-high' : undefined} style={{ width: `${Math.max(2, Math.min(100, cpu))}%` }} />
                        </span>
                      )}
                    </span>
                  }
                />
              )
            })}

            {hiddenWorkers > 0 && (
              <Node
                id="w-more" register={register} icon="more_horiz" tone="idle" className="sm-worker"
                title={t('workers.more', { count: hiddenWorkers, value: exact(hiddenWorkers) })}
                onClick={go('/workers')} label={t('goto.workers')}
              />
            )}
          </div>
        </div>
      </div>

      <footer className="sm-legend">
        <span><i className="sm-k-hot" />{t('legend.dispatch')}</span>
        {showGateway && <span><i className="sm-k-gw" />{t('legend.gateway')}</span>}
        <span><i className="sm-k-status" />{t('legend.status')}</span>
        <span><i className="sm-k-warn" />{t('legend.attention')}</span>
      </footer>
    </section>
  )
}

export default SystemMap

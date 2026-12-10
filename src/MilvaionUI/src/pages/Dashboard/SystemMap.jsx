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
 *
 * Pan and zoom: the nodes and the SVG wires sit on one layer (`.sm-map`) inside a fixed-height
 * viewport, and only that layer is moved, with a CSS translate + scale. Wires are measured in the
 * layer's own unscaled layout coordinates (offsetLeft/offsetTop up to the layer), so they stay
 * aligned at any zoom without being measured again on every pan or zoom step. The transform is
 * written to the DOM directly, not through React state, so dragging does not re-render the map.
 */

const POLL_MS = 3000
const MAX_WORKERS = 60
/** Workers per column before the worker list wraps into another column. */
const WORKER_ROWS = 12

const MIN_SCALE = 0.3
const MAX_SCALE = 2.5
const ZOOM_STEP = 1.2
const DRAG_THRESHOLD = 4
/** Pixels of the map that always stay inside the viewport, so it cannot be lost off-screen. */
const KEEP_VISIBLE = 80
const FIT_PADDING = 12
const GRID_SIZE = 20
const VIEW_KEY = 'dashboard_systemMap_view'

const clampScale = (s) => Math.min(MAX_SCALE, Math.max(MIN_SCALE, s))

function readSavedView() {
  try {
    const view = JSON.parse(localStorage.getItem(VIEW_KEY) || 'null')

    if (view && [view.x, view.y, view.s].every(Number.isFinite)) return view
  } catch { /* ignore */ }

  return null
}

/** A node's box in the layer's own, unscaled layout coordinates (immune to the view transform). */
function layoutBox(el, layer) {
  let left = 0
  let top = 0
  let node = el

  while (node && node !== layer) {
    left += node.offsetLeft
    top += node.offsetTop

    const parent = node.offsetParent

    if (parent && parent !== layer) {
      left += parent.clientLeft
      top += parent.clientTop
    }

    node = parent
  }

  if (node !== layer) return null

  const w = el.offsetWidth
  const h = el.offsetHeight

  return { l: left, r: left + w, t: top, b: top + h, cy: top + h / 2 }
}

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
  /* A long worker list wraps into side-by-side columns (filled top to bottom, problems first)
     instead of one very tall column; fit and zoom do the rest. */
  const workerItems = shownWorkers.length + (hiddenWorkers > 0 ? 1 : 0)
  const workerCols = Math.max(1, Math.ceil(workerItems / WORKER_ROWS))
  const workerRows = Math.max(1, Math.ceil(workerItems / workerCols))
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

    const box = (id) => {
      const el = nodeRefs.current.get(id)

      return el ? layoutBox(el, wrap) : null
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

    const next = { d, w: wrap.offsetWidth, h: wrap.offsetHeight }

    setPaths(current => (current.w === next.w && current.h === next.h && current.d.join('|') === d.join('|') ? current : next))
  }, [edges])

  /* ── View (pan and zoom) ───────────────────────────────────────────── */

  const viewportRef = useRef(null)
  const viewRef = useRef({ x: 0, y: 0, s: 1 })
  const [zoomPct, setZoomPct] = useState(100)
  /* False until the first view is settled: the map is fitted again on every layout change until
     the workers have loaded (or failed), the user has moved it, or a saved view was restored.
     After that, polling never touches the view. */
  const settledRef = useRef(false)
  const restoredRef = useRef(false)
  const reducedMotionRef = useRef(reducedMotion)
  const saveTimer = useRef(null)
  const animTimer = useRef(null)

  useEffect(() => { reducedMotionRef.current = reducedMotion }, [reducedMotion])

  useEffect(() => () => {
    clearTimeout(saveTimer.current)
    clearTimeout(animTimer.current)
  }, [])

  const applyView = useCallback((next, { animate = false, save = true } = {}) => {
    const viewport = viewportRef.current
    const layer = wrapRef.current

    if (!viewport || !layer) return

    const s = clampScale(next.s)
    const lw = layer.offsetWidth * s
    const lh = layer.offsetHeight * s
    const vw = viewport.clientWidth
    const vh = viewport.clientHeight
    const keepX = Math.min(KEEP_VISIBLE, lw, vw)
    const keepY = Math.min(KEEP_VISIBLE, lh, vh)
    const x = Math.min(vw - keepX, Math.max(keepX - lw, next.x))
    const y = Math.min(vh - keepY, Math.max(keepY - lh, next.y))

    clearTimeout(animTimer.current)

    if (animate && !reducedMotionRef.current) {
      viewport.classList.add('sm-anim')
      animTimer.current = setTimeout(() => viewport.classList.remove('sm-anim'), 260)
    } else {
      viewport.classList.remove('sm-anim')
    }

    layer.style.transform = `translate(${x}px, ${y}px) scale(${s})`
    viewport.style.backgroundPosition = `${x}px ${y}px`
    viewport.style.backgroundSize = `${GRID_SIZE * s}px ${GRID_SIZE * s}px`
    viewRef.current = { x, y, s }
    setZoomPct(Math.round(s * 100))

    if (save) {
      settledRef.current = true
      clearTimeout(saveTimer.current)
      saveTimer.current = setTimeout(() => {
        try {
          localStorage.setItem(VIEW_KEY, JSON.stringify(viewRef.current))
        } catch { /* ignore */ }
      }, 400)
    }
  }, [])

  /** Zooms by `factor` keeping the viewport point (px, py) still. */
  const zoomAt = useCallback((factor, px, py, opts) => {
    const { x, y, s } = viewRef.current
    const ns = clampScale(s * factor)
    const k = ns / s

    applyView({ x: px - (px - x) * k, y: py - (py - y) * k, s: ns }, opts)
  }, [applyView])

  const zoomCentre = useCallback((factor) => {
    const viewport = viewportRef.current

    if (viewport) zoomAt(factor, viewport.clientWidth / 2, viewport.clientHeight / 2, { animate: true })
  }, [zoomAt])

  const fit = useCallback((opts) => {
    const viewport = viewportRef.current
    const layer = wrapRef.current

    if (!viewport || !layer || !layer.offsetWidth || !layer.offsetHeight) return

    const lw = layer.offsetWidth
    const lh = layer.offsetHeight
    const vw = viewport.clientWidth
    const vh = viewport.clientHeight
    const s = Math.min(vw / lw, vh / lh) >= 1
      ? 1
      : clampScale(Math.min((vw - FIT_PADDING * 2) / lw, (vh - FIT_PADDING * 2) / lh))
    const x = lw * s > vw ? FIT_PADDING : (vw - lw * s) / 2
    const y = lh * s > vh ? FIT_PADDING : (vh - lh * s) / 2

    applyView({ x, y, s }, opts)
  }, [applyView])

  const resetView = useCallback(() => applyView({ x: 0, y: 0, s: 1 }, { animate: true }), [applyView])

  const dataReady = workers != null || workersError

  const settleView = useCallback(() => {
    if (!restoredRef.current) {
      restoredRef.current = true

      const saved = readSavedView()

      if (saved) {
        applyView(saved, { save: false })
        settledRef.current = true
      }
    }

    if (!settledRef.current) fit({ save: false })
  }, [applyView, fit])

  useLayoutEffect(() => {
    measure()
    settleView()

    if (dataReady) settledRef.current = true
  })

  useEffect(() => {
    const wrap = wrapRef.current
    const viewport = viewportRef.current

    if (!wrap || typeof ResizeObserver === 'undefined') return undefined

    const observer = new ResizeObserver(() => {
      measure()

      if (!settledRef.current) fit({ save: false })
    })

    observer.observe(wrap)
    if (viewport) observer.observe(viewport)

    return () => observer.disconnect()
  }, [measure, fit])

  /* Ctrl/⌘ + wheel (and trackpad pinch, which browsers send as ctrl + wheel) zooms; a plain wheel
     is left alone so the page still scrolls. Registered natively: React's wheel listener is
     passive and could not stop the browser zooming the page. */
  useEffect(() => {
    const viewport = viewportRef.current

    if (!viewport) return undefined

    const onWheel = (e) => {
      if (!e.ctrlKey && !e.metaKey) return

      e.preventDefault()

      const unit = e.deltaMode === 1 ? 16 : e.deltaMode === 2 ? viewport.clientHeight : 1
      const rect = viewport.getBoundingClientRect()

      zoomAt(Math.exp(-e.deltaY * unit * 0.0015), e.clientX - rect.left - viewport.clientLeft, e.clientY - rect.top - viewport.clientTop)
    }

    viewport.addEventListener('wheel', onWheel, { passive: false })

    return () => viewport.removeEventListener('wheel', onWheel)
  }, [zoomAt])

  const gesture = useRef({ pointers: new Map(), start: null, last: null, dragging: false, pinch: null })
  const suppressClick = useRef(false)

  const localPoint = (e) => {
    const viewport = viewportRef.current
    const rect = viewport.getBoundingClientRect()

    return { x: e.clientX - rect.left - viewport.clientLeft, y: e.clientY - rect.top - viewport.clientTop }
  }

  const capture = (pointerId) => {
    try {
      viewportRef.current?.setPointerCapture(pointerId)
    } catch { /* pointer already gone */ }
  }

  const onPointerDown = (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return
    if (e.target.closest?.('.sm-zoom')) return

    const g = gesture.current
    const p = localPoint(e)
    const viewport = viewportRef.current

    // The browser's resize grip in the bottom-right corner resizes; it does not pan.
    if (g.pointers.size === 0 && p.x > viewport.clientWidth - 18 && p.y > viewport.clientHeight - 18) return

    g.pointers.set(e.pointerId, p)
    g.pinch = null

    if (g.pointers.size === 1) {
      g.start = p
      g.last = p
      g.dragging = false
      suppressClick.current = false
    } else {
      // A second finger: from here on it is a pinch, never a tap.
      g.dragging = true
      suppressClick.current = true
      g.pointers.forEach((_, id) => capture(id))
    }
  }

  const onPointerMove = (e) => {
    const g = gesture.current

    if (!g.pointers.has(e.pointerId)) return

    const p = localPoint(e)

    g.pointers.set(e.pointerId, p)

    if (g.pointers.size >= 2) {
      const [a, b] = [...g.pointers.values()]
      const mid = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }
      const dist = Math.hypot(a.x - b.x, a.y - b.y)

      if (g.pinch && g.pinch.dist > 0) {
        const { x, y, s } = viewRef.current
        const ns = clampScale(s * dist / g.pinch.dist)
        const k = ns / s

        applyView({ x: mid.x - (g.pinch.mid.x - x) * k, y: mid.y - (g.pinch.mid.y - y) * k, s: ns })
      }

      g.pinch = { mid, dist }

      return
    }

    if (!g.dragging) {
      if (Math.hypot(p.x - g.start.x, p.y - g.start.y) <= DRAG_THRESHOLD) return

      g.dragging = true
      suppressClick.current = true
      capture(e.pointerId)
      viewportRef.current?.classList.add('is-panning')
    }

    const { x, y, s } = viewRef.current

    applyView({ x: x + p.x - g.last.x, y: y + p.y - g.last.y, s })
    g.last = p
  }

  const onPointerUp = (e) => {
    const g = gesture.current

    if (!g.pointers.delete(e.pointerId)) return

    g.pinch = null

    if (g.pointers.size === 1) {
      // One finger left after a pinch: it carries on panning from where it is.
      const [p] = g.pointers.values()

      g.start = p
      g.last = p
    } else if (g.pointers.size === 0) {
      g.dragging = false
      viewportRef.current?.classList.remove('is-panning')
    }
  }

  /* A click that ends a drag is not a click on the node under the pointer. Keyboard clicks
     (detail 0) always go through. */
  const onClickCapture = (e) => {
    if (!suppressClick.current || e.detail === 0) return

    suppressClick.current = false
    e.preventDefault()
    e.stopPropagation()
  }

  const onKeyDown = (e) => {
    if (e.ctrlKey || e.metaKey || e.altKey) return

    const PAN = 60
    const own = e.target === viewportRef.current
    const { x, y, s } = viewRef.current

    switch (e.key) {
      case '+':
      case '=':
        zoomCentre(ZOOM_STEP)
        break
      case '-':
      case '_':
        zoomCentre(1 / ZOOM_STEP)
        break
      case '0':
        resetView()
        break
      case 'ArrowLeft':
      case 'ArrowRight':
      case 'ArrowUp':
      case 'ArrowDown':
        if (!own) return
        applyView({
          x: x + (e.key === 'ArrowLeft' ? PAN : e.key === 'ArrowRight' ? -PAN : 0),
          y: y + (e.key === 'ArrowUp' ? PAN : e.key === 'ArrowDown' ? -PAN : 0),
          s,
        }, { animate: true })
        break
      default:
        return
    }

    e.preventDefault()
  }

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

      <div
        className="sm-viewport"
        ref={viewportRef}
        tabIndex={0}
        role="group"
        aria-label={t('view.region')}
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerUp}
        onPointerCancel={onPointerUp}
        onClickCapture={onClickCapture}
        onKeyDown={onKeyDown}
      >
        <div
          className={`sm-map${animating ? '' : ' sm-still'}`}
          ref={wrapRef}
          style={{ '--sm-wcols': workerCols, '--sm-wrows': workerRows }}
        >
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

        <div className="sm-zoom" role="toolbar" aria-label={t('view.controls')}>
          <button type="button" onClick={() => zoomCentre(1 / ZOOM_STEP)} title={`${t('view.zoomOut')} (−)`} aria-label={t('view.zoomOut')} disabled={zoomPct <= MIN_SCALE * 100}>
            <Icon name="remove" size={16} />
          </button>
          <span className="sm-zoom-pct" aria-live="polite" aria-label={t('view.zoomLevel', { value: zoomPct })}>{zoomPct}%</span>
          <button type="button" onClick={() => zoomCentre(ZOOM_STEP)} title={`${t('view.zoomIn')} (+)`} aria-label={t('view.zoomIn')} disabled={zoomPct >= MAX_SCALE * 100}>
            <Icon name="add" size={16} />
          </button>
          <button type="button" className="sm-zoom-text" onClick={() => fit({ animate: true })} title={t('view.fitTitle')}>
            <Icon name="fit_screen" size={15} />
            {t('view.fit')}
          </button>
          <button type="button" className="sm-zoom-text" onClick={resetView} title={`${t('view.resetTitle')} (0)`}>
            {t('view.reset')}
          </button>
        </div>
      </div>

      <footer className="sm-legend">
        <span><i className="sm-k-hot" />{t('legend.dispatch')}</span>
        {showGateway && <span><i className="sm-k-gw" />{t('legend.gateway')}</span>}
        <span><i className="sm-k-status" />{t('legend.status')}</span>
        <span><i className="sm-k-warn" />{t('legend.attention')}</span>
        <span className="sm-legend-hint">{t('view.hint')}</span>
      </footer>
    </section>
  )
}

export default SystemMap

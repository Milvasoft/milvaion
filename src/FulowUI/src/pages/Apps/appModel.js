/** Helpers of the app builder: the components of a page, their data and the address of an app. */

import { basePath } from '../../services/runtimeConfig'
import { STARTER_CODE } from './codeFrame'

export const GRID_COLUMNS = 12
export const MAX_COMPONENTS = 100
/** Most rows a component may be tall, and the height of a row in pixels. */
export const MAX_ROWS = 30
export const ROW_HEIGHT = 40
export const ACCESS_KINDS = ['Public', 'SignedIn', 'Roles']
export const CHART_TYPES = ['bar', 'line', 'pie']
export const TEXT_VARIANTS = ['heading', 'body', 'note']
export const SOURCE_KINDS = ['lastRun', 'component', 'kv', 'tool']

/** Read-only Fulow tools a table or a chart may read from; the server holds the same list. */
export const TOOL_SOURCES = [
  'get_job_statistics', 'get_latest_report', 'get_overview', 'get_queue_stats', 'get_resource_usage', 'get_system_health',
  'list_failures', 'list_jobs', 'list_occurrences', 'list_workers', 'list_workflow_runs', 'list_workflows', 'summarize_logs',
]

/**
 * A component made from a result the assistant showed, placed under the others: a table, a chart or values that keep
 * reading the same tool with the same arguments.
 */
export function pinnedComponent(pin, components = []) {
  const type = pin.kind === 'chart' ? 'chart' : pin.kind === 'kv' ? 'kv' : 'table'
  const base = newComponent(type === 'kv' ? 'table' : type, components)
  const source = { kind: 'tool', tool: pin.tool, arguments: pin.arguments || '{}' }

  return {
    ...base,
    title: pin.title || '',
    source,
    path: pin.path || '',
    ...(type === 'chart' ? { chartType: pin.chartType || 'bar', xField: pin.xField || '', yFields: pin.yFields || [] } : { columns: [] }),
  }
}

/** The kinds of components, in the order of the palette. */
export const COMPONENT_TYPES = [
  { type: 'text', icon: 'notes', width: 12, rows: 2 },
  { type: 'form', icon: 'dynamic_form', width: 6, rows: 7 },
  { type: 'button', icon: 'smart_button', width: 3, rows: 3 },
  { type: 'table', icon: 'table_chart', width: 12, rows: 7 },
  { type: 'chart', icon: 'bar_chart', width: 6, rows: 7 },
  { type: 'kv', icon: 'data_object', width: 3, rows: 3 },
  { type: 'runs', icon: 'history', width: 6, rows: 6 },
  { type: 'code', icon: 'code', width: 12, rows: 8 },
]

export const typeInfo = (type) => COMPONENT_TYPES.find(c => c.type === type) ?? COMPONENT_TYPES[0]

/** A free id for a new component of a type: text1, text2, ... */
export function nextId(type, components) {
  const taken = new Set((components ?? []).map(c => c.id))
  let n = 1

  while (taken.has(`${type}${n}`)) n++

  return `${type}${n}`
}

/**
 * A new component of a type with the settings it needs to start, at `at` ({ x, y }) or under the others, and at least
 * `size` ({ width, height }) when given.
 */
export function newComponent(type, components = [], at = null, size = null) {
  const info = typeInfo(type)
  const width = clampWidth(size?.width ?? info.width)
  const place = at ? { x: Math.max(0, Math.min(GRID_COLUMNS - width, at.x)), y: Math.max(0, at.y) } : { x: 0, y: bottomOf(placeComponents(components)) }
  const base = { id: nextId(type, components), type, ...place, width, height: clampRows(size?.height ?? info.rows) }

  switch (type) {
    case 'text': return { ...base, text: '', variant: 'body' }
    case 'form': return { ...base, workflowId: null, waitForResult: true }
    case 'button': return { ...base, workflowId: null, label: '', input: {} }
    case 'table': return { ...base, source: { kind: 'lastRun', workflowId: null }, columns: [] }
    case 'chart': return { ...base, source: { kind: 'lastRun', workflowId: null }, chartType: 'bar', xField: '', yFields: [] }
    case 'kv': return { ...base, namespace: '', key: '' }
    case 'runs': return { ...base, workflowId: null, limit: 10 }
    case 'code': return { ...base, code: STARTER_CODE, workflowId: null, waitForResult: true, source: null }
    default: return base
  }
}

/** The row under the lowest component. */
export const bottomOf = (components) => (components ?? []).reduce((max, c) => Math.max(max, (c.y ?? 0) + (c.height ?? 1)), 0)

/** The components in reading order: by row, then by column. Phones and screen readers follow it. */
export const sortByPlace = (components) => [...(components ?? [])].sort((a, b) => (a.y ?? 0) - (b.y ?? 0) || (a.x ?? 0) - (b.x ?? 0))

/**
 * Every component with its place and size. Pages made before placement keep their look: their components follow each
 * other in rows of 12 columns, a row as tall as its tallest component, and those without a height grow with their
 * content. Components without a place go under the placed ones the same way.
 */
export function placeComponents(components) {
  const list = components ?? []
  if (list.every(c => Number.isInteger(c.x) && Number.isInteger(c.y) && c.height)) return list

  let y = bottomOf(list.filter(c => Number.isInteger(c.x) && Number.isInteger(c.y)).map(c => ({ ...c, height: c.height ?? typeInfo(c.type).rows })))
  let x = 0
  let rowHeight = 0

  return list.map(c => {
    const width = clampWidth(c.width)
    const height = clampRows(c.height) ?? typeInfo(c.type).rows
    const auto = c.height ? c.autoHeight : true

    if (Number.isInteger(c.x) && Number.isInteger(c.y)) return { ...c, width, height, ...(auto ? { autoHeight: true } : {}) }

    if (x + width > GRID_COLUMNS) {
      y += rowHeight
      x = 0
      rowHeight = 0
    }

    const placed = { ...c, x, y, width, height, ...(auto ? { autoHeight: true } : {}) }
    x += width
    rowHeight = Math.max(rowHeight, height)

    return placed
  })
}

/**
 * Grid items (`{ i, x, y, w, h }`) with nothing on top of each other. Every item goes back to where it was saved
 * (`anchors`: id → row), except `activeId`, the one being dragged or resized, which stays where it is; an item that would
 * overlap one already placed moves down just below it. So a drag pushes components only as far as it must, and they
 * return when it moves on; pushes never pile up.
 */
export function settle(items, anchors = new Map(), activeId = null) {
  const wanted = (item) => (item.i === activeId ? item.y : (anchors.get(item.i) ?? item.y))
  const order = [...items].sort((a, b) => (b.i === activeId) - (a.i === activeId) || wanted(a) - wanted(b) || a.x - b.x)
  const placed = []
  const rows = new Map()

  for (const item of order) {
    let y = Math.max(0, wanted(item))

    for (;;) {
      const hits = placed.filter(p => item.x < p.x + p.w && p.x < item.x + item.w && y < p.y + p.h && p.y < y + item.h)
      if (hits.length === 0) break

      y = Math.max(...hits.map(p => p.y + p.h))
    }

    placed.push({ ...item, y })
    rows.set(item.i, y)
  }

  return items.map(item => (rows.get(item.i) === item.y ? item : { ...item, y: rows.get(item.i) }))
}

/**
 * The components after the grid moved or resized them (`layout`: items of `{ i, x, y, w, h }`), in reading order; the
 * same list when nothing changed.
 */
export function applyLayout(components, layout) {
  const byId = new Map((layout ?? []).map(item => [item.i, item]))
  let changed = false

  const next = components.map(c => {
    const item = byId.get(c.id)
    if (!item || (item.x === c.x && item.y === c.y && item.w === c.width && item.h === c.height)) return c

    changed = true

    return { ...c, x: item.x, y: item.y, width: clampWidth(item.w), height: clampRows(item.h) ?? 1 }
  })

  return changed ? sortByPlace(next) : components
}

export const updateComponent = (components, id, patch) => components.map(c => (c.id === id ? { ...c, ...patch } : c))

export const removeComponent = (components, id) => components.filter(c => c.id !== id)

export const clampWidth = (width) => {
  const n = Number(width)

  return Number.isFinite(n) && width !== '' && width !== null ? Math.max(1, Math.min(GRID_COLUMNS, Math.round(n))) : GRID_COLUMNS
}

/** A row count of 1 to 30, or null for a component as tall as its content. */
export const clampRows = (rows) => {
  const n = Number(rows)

  return rows === null || rows === undefined || rows === '' || !Number.isFinite(n) ? null : Math.max(1, Math.min(MAX_ROWS, Math.round(n)))
}

/** The components the API keeps: empty texts and lists left out, so the page saves as it was meant. */
export function cleanComponents(components) {
  return sortByPlace(placeComponents(components ?? [])).map(component => {
    const clean = {}

    for (const [name, value] of Object.entries(component)) {
      if (value === '' || value === null || value === undefined) continue
      if (Array.isArray(value) && value.length === 0) continue

      if (name === 'source' && value && typeof value === 'object') {
        const source = Object.fromEntries(Object.entries(value).filter(([, v]) => v !== '' && v !== null && v !== undefined))
        clean.source = source
        continue
      }

      clean[name] = value
    }

    clean.width = clampWidth(component.width)
    clean.height = clampRows(component.height) ?? typeInfo(component.type).rows
    clean.x = Math.max(0, Math.min(GRID_COLUMNS - clean.width, Math.round(Number(component.x) || 0)))
    clean.y = Math.max(0, Math.round(Number(component.y) || 0))

    if (component.autoHeight) clean.autoHeight = true
    else delete clean.autoHeight

    return clean
  })
}

/** Whether a component, an action or a source names what it runs: a workflow or a job. */
export const hasTarget = (item) => !!(item?.workflowId || item?.jobId)

/**
 * The value of a workflow-or-job choice ('w:<id>' or 'j:<id>', '' for none) and back, as a patch that sets one and clears
 * the other.
 */
export const targetValue = (item) => (item?.jobId ? `j:${item.jobId}` : item?.workflowId ? `w:${item.workflowId}` : '')
export const targetPatch = (value) => {
  const [kind, id] = value ? [value.slice(0, 1), value.slice(2)] : ['', '']

  return { workflowId: kind === 'w' ? id : null, jobId: kind === 'j' ? id : null }
}

/** Which workflows the components of a page start, read or list. */
export function workflowsOf(components) {
  const ids = new Set()

  for (const c of components ?? []) {
    if (c.workflowId) ids.add(c.workflowId)
    if (c.source?.workflowId) ids.add(c.source.workflowId)
    for (const a of c.actions ?? []) if (a.workflowId) ids.add(a.workflowId)
  }

  return [...ids]
}

/** Problems that keep the page from saving, as translation keys with values; the API checks again. */
export function pageProblems(components) {
  const problems = []

  for (const c of components ?? []) {
    if ((c.type === 'form' || c.type === 'button' || c.type === 'runs') && !hasTarget(c)) problems.push({ id: c.id, key: 'problems.workflow' })
    if (c.type === 'text' && !c.text?.trim()) problems.push({ id: c.id, key: 'problems.text' })
    if (c.type === 'kv' && !c.key?.trim()) problems.push({ id: c.id, key: 'problems.key' })

    if (c.type === 'code' && !c.code?.trim()) problems.push({ id: c.id, key: 'problems.code' })

    if (c.type === 'code') {
      const names = new Set()

      for (const a of c.actions ?? []) {
        if (!ACTION_NAME.test(a.name ?? '') || names.has(a.name)) problems.push({ id: c.id, key: 'problems.actionName' })
        if (!hasTarget(a)) problems.push({ id: c.id, key: 'problems.workflow' })
        names.add(a.name)
      }
    }

    if (c.type === 'table' || c.type === 'chart' || (c.type === 'code' && c.source)) {
      if (c.source?.kind === 'lastRun' && !hasTarget(c.source)) problems.push({ id: c.id, key: 'problems.workflow' })
      if (c.source?.kind === 'kv' && !c.source.key?.trim()) problems.push({ id: c.id, key: 'problems.key' })
      if (c.source?.kind === 'component' && !c.source.componentId) problems.push({ id: c.id, key: 'problems.component' })
    }

    if (c.type === 'chart' && (!c.xField?.trim() || !(c.yFields?.length > 0))) problems.push({ id: c.id, key: 'problems.chart' })
  }

  return problems
}

/**
 * The components to read again after a form or a button ran: the ones showing its result, and the run lists and
 * latest results of its workflow or job.
 */
export function dependents(components, ran) {
  const same = (item) => (ran.workflowId && item?.workflowId === ran.workflowId) || (ran.jobId && item?.jobId === ran.jobId)

  return (components ?? []).filter(c => c.id !== ran.id && (
    (c.source?.kind === 'component' && c.source.componentId === ran.id)
    || (c.type === 'runs' && same(c))
    || (c.source?.kind === 'lastRun' && same(c.source))
  ))
}

/** Whether a component reads its data from the API (the others have none, or get it from the page). */
export const readsData = (c) => c.type === 'runs' || c.type === 'kv'
  || ((c.type === 'table' || c.type === 'chart') && c.source?.kind !== 'component')
  || (c.type === 'code' && !!c.source?.kind && c.source.kind !== 'component')

/** Whether a component starts runs of a workflow or a job, so others can show its result. */
export const startsRuns = (c) => ((c.type === 'form' || c.type === 'button' || c.type === 'code') && hasTarget(c))
  || (c.type === 'code' && c.actions?.length > 0)

/** The name of an action of code, as the API takes it. */
export const ACTION_NAME = /^[A-Za-z][A-Za-z0-9_-]{0,39}$/

export const isRunning = (status) => status === 'Pending' || status === 'Running'

const isRecord = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)

/** The first list in an object, looked for level by level (a run result is keyed by step), at most three deep. */
function firstList(data, depth = 3) {
  let level = [data]

  for (let i = 0; i < depth && level.length > 0; i++) {
    const values = level.flatMap(value => Object.values(value))
    const list = values.find(Array.isArray)

    if (list) return list

    level = values.filter(isRecord)
  }

  return null
}

/** The rows a list of data makes: an array of objects, an array of values, or one object (its first list, else itself). */
export function rowsOf(data) {
  if (Array.isArray(data)) return data.map(item => (isRecord(item) ? item : { value: item }))

  if (isRecord(data)) {
    const list = firstList(data)

    return list ? rowsOf(list) : [data]
  }

  return data === null || data === undefined ? [] : [{ value: data }]
}

const step = (node, parts) => parts.reduce((value, part) => (isRecord(value) && Object.hasOwn(value, part) ? value[part] : undefined), node)

/**
 * A dot path in data, as the API reads it: from the top, or else, for the results of a run (keyed by step), in each
 * result in turn. All of the data without a path.
 */
export function walkPath(data, path) {
  const parts = (path ?? '').split('.').map(p => p.trim()).filter(Boolean)

  if (parts.length === 0 || data === null || data === undefined) return data

  const found = step(data, parts)

  if (found !== undefined || !isRecord(data)) return found ?? null

  for (const result of Object.values(data)) {
    const inner = step(result, parts)

    if (inner !== undefined) return inner
  }

  return null
}

/** A table of data: the columns asked for, else every key of the rows in their first order (at most 30). */
export function tableOf(data, columns) {
  const rows = rowsOf(data)

  if (columns?.length > 0) return { columns, rows }

  const keys = []

  for (const row of rows) {
    for (const key of Object.keys(row)) {
      if (!keys.includes(key)) keys.push(key)
      if (keys.length >= 30) break
    }
  }

  return { columns: keys, rows }
}

/** A cell as text: values as they are, objects and lists as JSON. */
export function cellText(value) {
  if (value === null || value === undefined) return ''
  if (typeof value === 'object') return JSON.stringify(value)

  return String(value)
}

/** The points of a chart: the label of each row and its values as numbers (others are 0). */
export function chartOf(data, xField, yFields) {
  return rowsOf(data).map(row => {
    const point = { [xField]: cellText(row[xField]) }

    for (const y of yFields ?? []) {
      const n = Number(row[y])
      point[y] = Number.isFinite(n) ? n : 0
    }

    return point
  })
}

/** The full address of an app's page from the path the API answers (/a/{token}). */
export function appUrl(path, origin = window.location.origin, base = basePath()) {
  if (!path) return ''
  if (/^https?:\/\//i.test(path)) return path

  const relative = path.startsWith('/') ? path : `/${path}`

  return `${origin}${relative.startsWith(`${base}/`) ? '' : base}${relative}`
}

/** An iframe to put the app in another site. */
export function embedFrame(url, title) {
  const safe = (text) => String(text ?? '').replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;')

  return `<iframe src="${safe(`${url}?embed=1`)}" title="${safe(title)}" style="width:100%;min-height:600px;border:0"></iframe>`
}

/** The roles or the sites typed in one box: one per line or separated by commas. */
export const splitList = (text) => [...new Set((text ?? '').split(/[\n,]/).map(s => s.trim()).filter(Boolean))]

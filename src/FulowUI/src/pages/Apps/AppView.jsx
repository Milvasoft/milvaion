import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import { ResponsiveContainer, BarChart, Bar, LineChart, Line, PieChart, Pie, Cell, XAxis, YAxis, CartesianGrid, Tooltip, Legend } from 'recharts'
import Icon from '../../components/Icon'
import { LaidOutForm, ResultView } from '../PublicPages/FormRenderer'
import { pageErrorMessage } from '../PublicPages/publicPage'
import { CHART, SERIES_COLORS } from '../Reports/reportTheme'
import { cellText, chartOf, clampRows, dependents, hasTarget, isRunning, placeComponents, readsData, sortByPlace, tableOf, walkPath } from './appModel'
import { AUTO_HEIGHT, FRAME_SANDBOX, bridgeMessage, clampHeight, frameDocument, pageColors, postToFrame } from './codeFrame'
import '../PublicPages/PublicPages.css'
import './AppView.css'

const MAX_POLLS = 40

/** A text block: a heading, a paragraph or a note. */
function TextBlock({ component }) {
  if (component.variant === 'heading') return <h2 className="av-heading">{component.text}</h2>
  if (component.variant === 'note') return <p className="av-note">{component.text}</p>

  return <p className="av-text">{component.text}</p>
}

TextBlock.propTypes = { component: PropTypes.object.isRequired }

/** What a form or a button left: its result, that it is still running, or that it started. */
function RunOutcome({ outcome, waits }) {
  const { t } = useTranslation('apps')

  if (!outcome) return null
  if (outcome.error) return <div className="av-error" role="alert"><Icon name="error" size={16} /><span>{outcome.error}</span></div>
  if (outcome.pending) return <p className="av-muted" role="status"><Icon name="hourglass_top" size={16} /> {t('view.stillRunning')}</p>
  if (!waits) return <p className="av-muted" role="status"><Icon name="check_circle" size={16} /> {t('view.started')}</p>

  if (outcome.result === null || outcome.result === undefined) return <div className="av-result" role="status"><p className="av-muted">{t('view.done')}</p></div>

  return (
    <div className="av-result" role="status">
      <ResultView result={outcome.result} />
    </div>
  )
}

RunOutcome.propTypes = { outcome: PropTypes.object, waits: PropTypes.bool }

function FormBlock({ component, schema, run }) {
  const { t } = useTranslation('apps')
  const [outcome, setOutcome] = useState(null)
  const [round, setRound] = useState(0)

  const submit = async (answers) => {
    const result = await run(component, answers)

    if (result.error) return { error: result.error }

    setOutcome(result)
  }

  // The fields of a job are keys of its saved data; an empty answer keeps the saved value, which the page does not show.
  const formSchema = useMemo(() => {
    const base = schema ?? { type: 'object', properties: {} }

    if (!component.jobId) return base

    const properties = Object.fromEntries(Object.entries(base.properties ?? {}).map(([key, field]) => [key, field?.type === 'string' ? { ...field, description: t('view.jobFieldHint') } : field]))

    return { ...base, properties }
  }, [schema, component.jobId, t])

  if (outcome) {
    return (
      <div className="av-form-done">
        <RunOutcome outcome={outcome} waits={!!component.waitForResult} />
        <button type="button" className="pp-button pp-button--ghost" onClick={() => { setOutcome(null); setRound(r => r + 1) }}>{t('view.again')}</button>
      </div>
    )
  }

  return <LaidOutForm key={round} schema={formSchema} layout={null} submitLabel={component.label} onSubmit={submit} compact />
}

FormBlock.propTypes = { component: PropTypes.object.isRequired, schema: PropTypes.object, run: PropTypes.func.isRequired }

function ButtonBlock({ component, run }) {
  const { t } = useTranslation('apps')
  const [asking, setAsking] = useState(false)
  const [busy, setBusy] = useState(false)
  const [outcome, setOutcome] = useState(null)

  const go = async () => {
    setAsking(false)
    setBusy(true)
    setOutcome(null)

    try {
      setOutcome(await run(component))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="av-button-block">
      {asking ? (
        <div className="av-confirm" role="alertdialog" aria-label={component.confirm}>
          <p>{component.confirm}</p>
          <div className="av-confirm-actions">
            <button type="button" className="pp-button" onClick={go}>{t('view.yes')}</button>
            <button type="button" className="pp-button pp-button--ghost" onClick={() => setAsking(false)}>{t('view.no')}</button>
          </div>
        </div>
      ) : (
        <button type="button" className="pp-button" disabled={busy} onClick={() => (component.confirm ? setAsking(true) : go())}>
          <Icon name={busy ? 'hourglass_top' : 'play_arrow'} size={18} />
          {component.label || t('view.run')}
        </button>
      )}
      <RunOutcome outcome={outcome} waits={!!component.waitForResult} />
    </div>
  )
}

ButtonBlock.propTypes = { component: PropTypes.object.isRequired, run: PropTypes.func.isRequired }

export function TableBlock({ component, data }) {
  const { t } = useTranslation('apps')
  const { columns, rows } = useMemo(() => tableOf(data, component.columns), [data, component.columns])

  if (rows.length === 0) return <p className="av-muted">{t('view.noData')}</p>

  return (
    <div className="av-table-scroll">
      <table className="av-table">
        <thead><tr>{columns.map(c => <th key={c}>{c}</th>)}</tr></thead>
        <tbody>
          {rows.map((row, i) => (
            <tr key={i}>{columns.map(c => <td key={c}>{cellText(row[c])}</td>)}</tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

TableBlock.propTypes = { component: PropTypes.object.isRequired, data: PropTypes.any }

export function ChartBlock({ component, data }) {
  const { t } = useTranslation('apps')
  const x = component.xField
  const ys = useMemo(() => component.yFields ?? [], [component.yFields])
  const points = useMemo(() => chartOf(data, x, ys), [data, x, ys])

  if (points.length === 0 || !x || ys.length === 0) return <p className="av-muted">{t('view.noData')}</p>

  const color = (i) => SERIES_COLORS[i % SERIES_COLORS.length]

  return (
    <div className="av-chart">
      <ResponsiveContainer width="100%" height={component.autoHeight ? 260 : '100%'}>
        {component.chartType === 'pie' ? (
          <PieChart>
            <Pie data={points} dataKey={ys[0]} nameKey={x} outerRadius={95} label>
              {points.map((_, i) => <Cell key={i} fill={color(i)} />)}
            </Pie>
            <Tooltip {...CHART.tooltip} />
            <Legend {...CHART.legend} />
          </PieChart>
        ) : component.chartType === 'line' ? (
          <LineChart data={points} margin={CHART.margin}>
            <CartesianGrid {...CHART.grid} />
            <XAxis dataKey={x} {...CHART.axis} />
            <YAxis {...CHART.axis} />
            <Tooltip {...CHART.tooltip} />
            {ys.length > 1 && <Legend {...CHART.legend} />}
            {ys.map((y, i) => <Line key={y} type="monotone" dataKey={y} stroke={color(i)} strokeWidth={2} dot={false} />)}
          </LineChart>
        ) : (
          <BarChart data={points} margin={CHART.margin}>
            <CartesianGrid {...CHART.grid} />
            <XAxis dataKey={x} {...CHART.axis} />
            <YAxis {...CHART.axis} />
            <Tooltip {...CHART.tooltip} />
            {ys.length > 1 && <Legend {...CHART.legend} />}
            {ys.map((y, i) => <Bar key={y} dataKey={y} fill={color(i)} radius={[4, 4, 0, 0]} />)}
          </BarChart>
        )}
      </ResponsiveContainer>
    </div>
  )
}

ChartBlock.propTypes = { component: PropTypes.object.isRequired, data: PropTypes.any }

export function KvBlock({ data }) {
  const { t } = useTranslation('apps')

  if (data === null || data === undefined) return <p className="av-muted">{t('view.noValue')}</p>
  if (typeof data !== 'object') return <p className="av-kv-value">{String(data)}</p>

  return <ResultView result={data} />
}

KvBlock.propTypes = { data: PropTypes.any }

function RunsBlock({ data }) {
  const { t, i18n } = useTranslation('apps')
  const runs = Array.isArray(data) ? data : []

  if (runs.length === 0) return <p className="av-muted">{t('view.noRuns')}</p>

  const when = (value) => (value ? new Date(value).toLocaleString(i18n.language) : '')

  return (
    <ul className="av-runs">
      {runs.map(run => (
        <li key={run.id}>
          <span className={`av-status av-status--${String(run.status).toLowerCase()}`}>{t(`status.${run.status}`, { defaultValue: run.status })}</span>
          <span className="av-run-time">{when(run.createdAt)}</span>
          {run.durationMs != null && <span className="av-muted">{(run.durationMs / 1000).toFixed(1)} s</span>}
        </li>
      ))}
    </ul>
  )
}

RunsBlock.propTypes = { data: PropTypes.any }

/**
 * The author's HTML in a sandboxed frame (see codeFrame.js). The frame gets the data of its source, may start the
 * component's own workflow through `run`, and may ask for its data again; nothing else reaches the page.
 */
function CodeBlock({ component, data, hasSource, run, onRefresh, onLog }) {
  const { t } = useTranslation('apps')
  const frame = useRef(null)
  const ready = useRef(false)
  const [height, setHeight] = useState(AUTO_HEIGHT)
  const doc = useMemo(() => frameDocument(component.code, pageColors()), [component.code])
  const latest = useRef({ data, hasSource, run, onRefresh, onLog, component })

  latest.current = { data, hasSource, run, onRefresh, onLog, component }

  useEffect(() => {
    ready.current = false
  }, [doc])

  useEffect(() => {
    const onMessage = async (event) => {
      const message = bridgeMessage(event, frame.current?.contentWindow)

      if (!message) return

      const target = event.source
      const now = latest.current

      switch (message.type) {
        case 'ready':
          ready.current = true
          if (now.hasSource) postToFrame(target, { type: 'data', data: now.data })
          break
        case 'height':
          if (now.component.autoHeight) setHeight(clampHeight(message.height))
          break
        case 'refresh':
          now.onRefresh?.()
          break
        case 'log':
          now.onLog?.({ level: ['info', 'warn', 'error'].includes(message.level) ? message.level : 'log', text: String(message.text ?? '').slice(0, 4000) })
          break
        case 'run': {
          const action = typeof message.action === 'string' && message.action ? message.action : null

          if (action ? !now.component.actions?.some(a => a.name === action) : !hasTarget(now.component)) {
            postToFrame(target, { type: 'result', id: message.id, error: t('view.codeNoWorkflow') })
            break
          }

          let outcome

          try {
            outcome = await now.run(now.component, message.input && typeof message.input === 'object' && !Array.isArray(message.input) ? message.input : {}, action)
          } catch {
            outcome = { error: t('view.codeRunFailed') }
          }

          if (outcome.error) postToFrame(target, { type: 'result', id: message.id, error: outcome.error })
          else if (outcome.pending) postToFrame(target, { type: 'result', id: message.id, error: t('view.stillRunning') })
          else postToFrame(target, { type: 'result', id: message.id, result: outcome.waits ? outcome.result ?? null : { runId: outcome.runId } })
          break
        }
        default:
          break
      }
    }

    window.addEventListener('message', onMessage)

    return () => window.removeEventListener('message', onMessage)
  }, [t])

  // New data for a frame that is listening.
  useEffect(() => {
    if (ready.current && hasSource) postToFrame(frame.current?.contentWindow, { type: 'data', data })
  }, [data, hasSource])

  return (
    <iframe
      ref={frame}
      className="av-code-frame"
      title={component.title || t('types.code')}
      sandbox={FRAME_SANDBOX}
      srcDoc={doc}
      style={component.autoHeight ? { height } : undefined}
      referrerPolicy="no-referrer"
    />
  )
}

CodeBlock.propTypes = {
  component: PropTypes.object.isRequired,
  data: PropTypes.any,
  hasSource: PropTypes.bool,
  run: PropTypes.func.isRequired,
  onRefresh: PropTypes.func,
  onLog: PropTypes.func,
}

/**
 * The page of an app, as its visitors see it. `client` makes the calls (`run`, `result`, `data`; each answers
 * `{ status, ok, data }`): the published address, or the designer's preview of the saved app.
 */
export default function AppView({ page, client, onLog, design }) {
  const { t } = useTranslation('apps')
  // Every component at its place, in reading order: the order of phones and screen readers.
  const components = useMemo(() => sortByPlace(placeComponents(page?.definition?.components ?? [])), [page])
  const [results, setResults] = useState({})
  const [data, setData] = useState({})
  const alive = useRef(true)

  useEffect(() => {
    alive.current = true

    return () => { alive.current = false }
  }, [])

  const load = useCallback(async (list) => {
    await Promise.all(list.filter(readsData).map(async (c) => {
      setData(prev => ({ ...prev, [c.id]: { ...prev[c.id], loading: true } }))

      const { ok, status, data: body } = await client.data(c.id)

      if (!alive.current) return

      setData(prev => ({ ...prev, [c.id]: ok ? { data: body?.data } : { error: pageErrorMessage(status, body) } }))
    }))
  }, [client])

  // Read again only when what a component reads changes, so that resizing or retitling in the designer does not.
  const latestComponents = useRef(components)
  latestComponents.current = components
  const dataKey = useMemo(() => JSON.stringify(components.filter(readsData).map(c => [c.id, c.type, c.source, c.path, c.workflowId, c.jobId, c.namespace, c.key, c.limit])), [components])

  useEffect(() => {
    load(latestComponents.current)
  }, [dataKey, load])

  /**
   * Starts the run of a form, a button or code (`action`: a named workflow of code) and waits for its result when the
   * component or the action does.
   */
  const run = useCallback(async (component, input, action) => {
    const waits = action ? component.actions?.find(a => a.name === action)?.waitForResult !== false : !!component.waitForResult
    let response = await client.run(component.id, input, action)

    if (!response.ok) return { error: pageErrorMessage(response.status, response.data) }

    let polls = 0

    while (waits && isRunning(response.data?.status) && polls < MAX_POLLS) {
      polls++
      response = await client.result(response.data.runId, component.id, action)

      if (!response.ok) return { error: pageErrorMessage(response.status, response.data) }
    }

    const body = response.data ?? {}

    if (body.error) return { error: body.error }

    const outcome = { runId: body.runId, waits, pending: waits && isRunning(body.status), result: body.result }

    if (alive.current) {
      // The result of a named action stays with the code that asked for it.
      if (!outcome.pending && !action) setResults(prev => ({ ...prev, [component.id]: body.result }))

      load(dependents(components, component))
    }

    return outcome
  }, [client, components, load])

  if (components.length === 0 && !design) return <p className="av-muted av-empty">{t('view.empty')}</p>

  const body = (c) => {
    const entry = data[c.id]
    // The result of a form or a button on the page, read at the component's own path like the API reads the others.
    const own = c.source?.kind === 'component' ? walkPath(results[c.source.componentId], c.path) : entry?.data

    // Code shows its frame whatever its data does; the error is a line above it.
    if (c.type === 'code') {
      return (
        <>
          {entry?.error && <div className="av-error" role="alert"><Icon name="error" size={16} /><span>{entry.error}</span></div>}
          <CodeBlock component={c} data={own} hasSource={!!c.source?.kind} run={run} onRefresh={() => (readsData(c) ? load([c]) : undefined)} onLog={onLog} />
        </>
      )
    }

    if (readsData(c) && entry?.error) return <div className="av-error" role="alert"><Icon name="error" size={16} /><span>{entry.error}</span></div>
    if (readsData(c) && (!entry || (entry.loading && entry.data === undefined))) return <p className="av-muted">{t('view.loading')}</p>

    switch (c.type) {
      case 'text': return <TextBlock component={c} />
      case 'form': return <FormBlock component={c} schema={page.schemas?.[c.id]} run={run} />
      case 'button': return <ButtonBlock component={c} run={run} />
      case 'table': return <TableBlock component={c} data={own} />
      case 'chart': return <ChartBlock component={c} data={own} />
      case 'kv': return <KvBlock data={own} />
      case 'runs': return <RunsBlock data={own} />
      default: return null
    }
  }

  // In the designer the components show as on the page but take no input; the designer adds its own tools on top.
  const still = design ? { inert: '' } : {}

  /** One component; on the page it sits at its column and row, in the designer the designer's grid places it. */
  const cell = (c, tools = null) => (
    <section key={c.id} className={`av-cell av-cell--${c.type}` + (c.autoHeight ? ' av-cell--grow' : ' av-cell--fixed')}
      aria-label={c.title || undefined}
      style={design ? undefined : {
        gridColumn: `${(c.x ?? 0) + 1} / span ${c.width || 12}`,
        gridRow: `${(c.y ?? 0) + 1} / span ${clampRows(c.height) ?? 1}`,
        '--av-rows': clampRows(c.height) ?? 1,
      }}>
      {c.title && (
        <header className="av-cell-header" {...still}>
          <h3>{c.title}</h3>
          {readsData(c) && (
            <button type="button" className="av-refresh" onClick={() => load([c])} title={t('view.refresh')} aria-label={t('view.refresh')}>
              <Icon name="refresh" size={16} />
            </button>
          )}
        </header>
      )}
      <div className="av-cell-content" {...still}>{body(c)}</div>
      {tools}
    </section>
  )

  if (design) return design.grid(components.map(c => ({ component: c, render: (tools) => cell(c, tools) })))

  return <div className={'av-grid' + (components.length === 1 ? ' av-grid--single' : '')}>{components.map(c => cell(c))}</div>
}

AppView.propTypes = {
  page: PropTypes.shape({ definition: PropTypes.object, schemas: PropTypes.object }),
  client: PropTypes.shape({ run: PropTypes.func, result: PropTypes.func, data: PropTypes.func }).isRequired,
  onLog: PropTypes.func,
  /** The designer: `grid(cells)` lays out `{ component, render(tools) }` itself. */
  design: PropTypes.shape({ grid: PropTypes.func.isRequired }),
}

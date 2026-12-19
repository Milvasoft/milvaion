import { useEffect, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import occurrenceService from '../../../services/occurrenceService'
import { formatDate, parseApiInstant } from '../../../utils/dateUtils'
import { formatTimeIntl } from '../../../i18n/format'
import { logLevelRank, mergeStepLogs, stepEventLines } from './workspace'
import Select from '../../../components/Select'

const LEVELS = ['all', 'warning', 'error']

/**
 * The dock's "logs" tab: the logs of every step of the newest started run on one time line, with the
 * step each line came from. Narrowed to one step, or to warnings and errors.
 */
function RunLogsPanel({ run, detail, runPath }) {
  const { t } = useTranslation('workflows')
  const [state, setState] = useState({ loading: true, lines: [], steps: [], error: false })
  const [level, setLevel] = useState('all')
  const [stepId, setStepId] = useState('')

  // The logs are read again when a step changes, and on every read of the run while a step is on a worker.
  const stepRuns = useMemo(() => (detail?.stepRuns ?? []).filter(s => s.occurrenceId), [detail])
  const signature = (detail?.stepRuns ?? []).map(s => `${s.occurrenceId}:${s.status}`).join(',')
  const [tail, setTail] = useState(0)
  const tick = stepRuns.some(s => s.status === 1) ? detail : null

  // A worker sends its last log lines after the step's status, so the logs are read a few more times once a step ends.
  useEffect(() => {
    if (!detail) return undefined
    const timers = [2000, 5000, 10000].map(delay => setTimeout(() => setTail(n => n + 1), delay))
    return () => timers.forEach(clearTimeout)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [detail?.id, signature])

  useEffect(() => {
    if (!detail) return undefined

    let active = true
    setState(prev => (prev.lines.length ? prev : { ...prev, loading: true }))

    const names = new Map((detail.steps ?? []).map(s => [s.id, s.stepName]))

    Promise.all(stepRuns.map(s => occurrenceService.getById(s.occurrenceId).then(r => r?.data?.logs ?? []).catch(() => [])))
      .then(answers => {
        if (!active) return
        const perStep = stepRuns.map((s, i) => ({ stepId: s.workflowStepId, stepName: names.get(s.workflowStepId) ?? s.stepName ?? '', logs: answers[i] }))
        // The engine's lines for every step, the ones that run no job included, between the workers' lines.
        const events = stepEventLines(detail.stepRuns, (key, values) => t(`workspace.dock.logEvents.${key}`, values))
        const lines = mergeStepLogs([...perStep, { logs: events }])
        const steps = (detail.stepRuns ?? []).filter((s, i, all) => all.findIndex(o => o.workflowStepId === s.workflowStepId) === i)
        setState({ loading: false, lines, steps: steps.map(s => ({ id: s.workflowStepId, name: names.get(s.workflowStepId) ?? s.stepName ?? '' })), error: false })
      })
      .catch(() => { if (active) setState({ loading: false, lines: [], steps: [], error: true }) })

    return () => { active = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [detail?.id, signature, tick, tail])

  const shown = useMemo(() => state.lines.filter(line =>
    (!stepId || line.stepId === stepId) && (level === 'all' || logLevelRank(line.level) >= logLevelRank(level))), [state.lines, stepId, level])

  if (!run) return <div className="wsx-empty">{t('workspace.dock.lastRunEmpty')}</div>

  return (
    <div className="wsx-logs">
      <div className="wsx-logs-bar">
        <Select className="wsx-logs-step" value={stepId} onChange={e => setStepId(e.target.value)} aria-label={t('workspace.dock.logsStep')}>
          <option value="">{t('workspace.dock.logsAllSteps')}</option>
          {state.steps.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
        </Select>
        <div className="wsx-seg" role="group" aria-label={t('workspace.dock.logsLevel')}>
          {LEVELS.map(key => (
            <button key={key} type="button" className={level === key ? 'is-on' : ''} onClick={() => setLevel(key)}>
              {t(`workspace.dock.logsLevels.${key}`)}
            </button>
          ))}
        </div>
        <span className="wsx-dim">{t('workspace.dock.logsOfRun', { id: run.id.substring(0, 8) })}</span>
        <Link to={runPath(run.id)} className="wsx-last-run-open">{t('workspace.dock.lastRunOpen')}</Link>
      </div>

      {state.loading && <div className="wsx-empty">{t('detail.runs.loading')}</div>}
      {state.error && <div className="wsx-empty">{t('workspace.dock.lastRunFailed')}</div>}
      {!state.loading && !state.error && shown.length === 0 && <div className="wsx-empty">{t('run.logs.empty')}</div>}

      <div className="wsx-log-lines">
        {shown.map((line, index) => (
          <div key={`${line.stepId}:${index}`} className={`wfr-log-line wfr-log-line--${(line.level || 'information').toLowerCase()}`}>
            <span className="wfr-log-time" title={line.timestamp ? formatDate(line.timestamp) : undefined}>{line.timestamp ? formatTimeIntl(parseApiInstant(line.timestamp)) : ''}</span>
            <span className="wfr-log-level">{line.level}</span>
            <span className="wsx-log-step" title={line.stepName}>{line.stepName}</span>
            <span className="wfr-log-message">{line.message}</span>
          </div>
        ))}
      </div>
    </div>
  )
}

RunLogsPanel.propTypes = {
  run: PropTypes.object,
  detail: PropTypes.object,
  runPath: PropTypes.func.isRequired,
}

export default RunLogsPanel

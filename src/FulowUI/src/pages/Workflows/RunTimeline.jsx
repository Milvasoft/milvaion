import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import { formatTimeIntl } from '../../i18n/format'
import { iterationProgress } from './subWorkflows'
import { STEP_TONE, millis } from './workflowView'

const RUNNING = 1
const TICKS = 4

const TONE_ICON = { good: 'check_circle', bad: 'error', warn: 'hourglass_top', run: 'sync', idle: 'radio_button_unchecked' }

/**
 * When each step ran, on one time axis, as a Gantt chart. A step that has not started, or took
 * part without running a job, has no bar: the API reports no time for it.
 *
 * @param {object} run
 * @param {(stepRun: object) => string} colorOf Key of the step colours ("completed", "waiting"...).
 * @param {(stepRun: object) => string} labelOf The status of a step run in words.
 * @param {string|null} selectedStepId
 * @param {(stepId: string) => void} onSelect
 */
function RunTimeline({ run, colorOf, labelOf, selectedStepId, onSelect }) {
  const { t } = useTranslation('workflows')
  const { t: tv } = useTranslation('workflowView')
  const stepRuns = [...(run.stepRuns ?? [])].sort((a, b) =>
    (millis(a.startTime) ?? Infinity) - (millis(b.startTime) ?? Infinity) || (a.order ?? 0) - (b.order ?? 0))

  const isRunning = stepRuns.some(s => s.status === RUNNING && s.startTime)
  const [now, setNow] = useState(() => Date.now())

  // A running bar grows.
  useEffect(() => {
    if (!isRunning) return

    setNow(Date.now())

    const timer = setInterval(() => setNow(Date.now()), 1000)

    return () => clearInterval(timer)
  }, [isRunning])

  const bars = stepRuns.map(step => {
    const start = millis(step.startTime)

    if (start === null) return null

    const end = step.status === RUNNING ? now : millis(step.endTime) ?? start + (step.durationMs ?? 0)

    return { start, end: Math.max(start, end) }
  })

  const times = bars.filter(Boolean)

  if (times.length === 0)
    return <div className="wv-empty">{t('timeline.noneStarted')}</div>

  // The run starts before its first step, and that wait is part of the picture.
  const from = Math.min(millis(run.startTime) ?? Infinity, ...times.map(b => b.start))
  const to = Math.max(...times.map(b => b.end), from + 1)
  const percent = (ms) => `${((ms - from) / (to - from)) * 100}%`

  return (
    <>
      <div className="wv-gantt" role="list">
        {stepRuns.map((step, index) => {
          const bar = bars[index]
          const status = labelOf(step) ?? t('common:state.unknown')
          const tone = STEP_TONE[colorOf(step)] ?? 'idle'
          const duration = bar ? formatDurationMs(bar.end - bar.start) : null
          const items = step.iterations?.length > 0 ? iterationProgress(step.iterations) : null
          const select = () => onSelect(step.workflowStepId)
          const title = [
            step.stepName,
            status,
            step.startTime && t('timeline.startedAt', { date: formatDate(step.startTime, 'LL LTS') }),
            duration,
            step.retryCount > 0 && t('timeline.retries', { count: step.retryCount }),
          ].filter(Boolean).join(' · ')

          return (
            <div key={step.id} role="listitem" className={'wv-gantt-row' + (step.workflowStepId === selectedStepId ? ' is-selected' : '')}>
              <button type="button" className="wv-gantt-l" onClick={select} title={title} aria-pressed={step.workflowStepId === selectedStepId}>
                <Icon name={TONE_ICON[tone]} size={14} className={`is-${tone}`} />
                <span>
                  {step.stepName || t('run.unnamedStep')}
                  {items && <span className="wv-dim"> · {items.done}/{items.total}</span>}
                  {step.retryCount > 0 && <span className="wv-warn"> · {tv('run.retries', { count: step.retryCount })}</span>}
                </span>
              </button>
              <div className="wv-gantt-b" onClick={select} title={title}>
                {bar
                  ? (
                    <>
                      <span
                        className={`wv-gbar is-${tone}`}
                        style={{ left: percent(bar.start), width: `calc(${percent(bar.end)} - ${percent(bar.start)})` }}
                      />
                      <span
                        className="wv-gbar-t"
                        style={bar.start - from > (to - from) / 2 ? { right: `calc(100% - ${percent(bar.start)} + 6px)` } : { left: `calc(${percent(bar.end)} + 6px)` }}
                      >
                        {duration}
                      </span>
                    </>
                  )
                  : <span className="wv-gnone">{status}</span>}
              </div>
            </div>
          )
        })}

        <div className="wv-gantt-axis" aria-hidden="true">
          {Array.from({ length: TICKS + 1 }, (_, i) => {
            const at = from + ((to - from) * i) / TICKS
            const last = i === TICKS

            return (
              <span key={i} className={last ? 'is-last' : ''} style={{ left: `${(i / TICKS) * 100}%` }} title={formatDurationMs(at - from) ?? undefined}>
                {last && isRunning ? tv('run.now') : formatTimeIntl(new Date(at))}
              </span>
            )
          })}
        </div>
      </div>
      <div className="wv-gantt-foot">
        <div className="wv-legend">
          <span><i className="is-good" />{t('stepStatus.completed')}</span>
          <span><i className="is-run" />{t('stepStatus.running')}</span>
          <span><i className="is-warn" />{t('stepStatus.waiting')}</span>
          <span><i className="is-bad" />{t('stepStatus.failed')}</span>
          <span><i className="is-idle" />{tv('run.otherStatus')}</span>
        </div>
        <span className="wv-dim">{tv('run.span', { duration: formatDurationMs(to - from) })}</span>
      </div>
    </>
  )
}

export default RunTimeline

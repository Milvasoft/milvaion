import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { formatDate, formatDurationMs, parseApiInstant } from '../../utils/dateUtils'

const RUNNING = 1
const TICKS = 4

const millis = (value) => parseApiInstant(value)?.getTime() ?? null

/**
 * When each step ran, on one time axis. A step that has not started, or took part without
 * running a job, has no bar: the API reports no time for it.
 *
 * @param {object} run
 * @param {Record<number, string>} statusLabels
 * @param {Record<number, string>} statusColors Suffixes of the `wfr-status-` classes.
 * @param {string|null} selectedStepId
 * @param {(stepId: string) => void} onSelect
 */
function RunTimeline({ run, statusLabels, statusColors, selectedStepId, onSelect }) {
  const { t } = useTranslation('workflows')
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
    return <span className="wfr-step-inspector-empty">{t('timeline.noneStarted')}</span>

  // The run starts before its first step, and that wait is part of the picture.
  const from = Math.min(millis(run.startTime) ?? Infinity, ...times.map(t => t.start))
  const to = Math.max(...times.map(t => t.end), from + 1)
  const percent = (ms) => `${((ms - from) / (to - from)) * 100}%`

  return (
    <div className="wfr-timeline">
      <div className="wfr-timeline-row wfr-timeline-axis">
        <span />
        <div className="wfr-timeline-track">
          {Array.from({ length: TICKS + 1 }, (_, i) => {
            const at = ((to - from) * i) / TICKS

            return (
              <span key={i} className={i === TICKS ? 'is-last' : ''} style={{ left: `${(i / TICKS) * 100}%` }}>
                {formatDurationMs(at)}
              </span>
            )
          })}
        </div>
      </div>

      {stepRuns.map((step, index) => {
        const bar = bars[index]
        const status = statusLabels[step.status] ?? t('common:state.unknown')
        const duration = bar ? formatDurationMs(bar.end - bar.start) : null

        return (
          <button
            key={step.id}
            type="button"
            className={`wfr-timeline-row${step.workflowStepId === selectedStepId ? ' is-selected' : ''}`}
            onClick={() => onSelect(step.workflowStepId)}
            title={[
              step.stepName,
              status,
              step.startTime && t('timeline.startedAt', { date: formatDate(step.startTime, 'LL LTS') }),
              duration,
              step.retryCount > 0 && t('timeline.retries', { count: step.retryCount }),
            ].filter(Boolean).join(' · ')}
          >
            <span className="wfr-timeline-name">{step.stepName || t('run.unnamedStep')}</span>
            <span className="wfr-timeline-track">
              {bar
                ? (
                  <>
                    <span
                      className={`wfr-timeline-bar wfr-status-${statusColors[step.status]}`}
                      style={{ left: percent(bar.start), width: `calc(${percent(bar.end)} - ${percent(bar.start)})` }}
                    />
                    <span
                      className="wfr-timeline-duration"
                      style={bar.start - from > (to - from) / 2 ? { right: `calc(100% - ${percent(bar.start)} + 6px)` } : { left: `calc(${percent(bar.end)} + 6px)` }}
                    >
                      {duration}
                    </span>
                  </>
                )
                : <span className="wfr-timeline-none">{status}</span>}
            </span>
          </button>
        )
      })}
    </div>
  )
}

export default RunTimeline

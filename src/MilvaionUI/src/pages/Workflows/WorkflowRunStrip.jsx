import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import { RECENT_RUNS, describeRuns, runStatus } from './workflowListStats'

/** The last runs of a workflow as a row of bars, the newest on the right. */
function WorkflowRunStrip({ workflowId, summary }) {
  const { t } = useTranslation('workflows')

  if (summary === undefined) return <span className="wfl-strip wfl-strip--loading" aria-label={t('strip.loading')} />
  if (summary === null) return <span className="wfl-strip-note">{t('strip.loadFailed')}</span>
  if (summary.runs.length === 0) return <span className="wfl-strip-note">{t('strip.none')}</span>

  return (
    <span
      className="wfl-strip"
      role="group"
      aria-label={t('strip.label', { total: summary.runs.length, summary: describeRuns(summary.runs) })}
    >
      {Array.from({ length: RECENT_RUNS - summary.runs.length }, (_, i) => <span key={`none-${i}`} className="wfl-bar wfl-bar--none" />)}

      {summary.runs.map(run => {
        const { label, tone } = runStatus(run.status)
        const duration = formatDurationMs(run.durationMs)

        return (
          <Link
            key={run.id}
            to={`/workflows/${workflowId}/runs/${run.id}`}
            className={`wfl-bar wfl-bar--${tone}`}
            title={[label, formatDate(run.startTime ?? run.createdAt), duration].filter(Boolean).join(' · ')}
            aria-label={t('strip.runLabel', { status: label })}
            // Twenty stops per workflow would bury the list; the workflow page has the runs too.
            tabIndex={-1}
            onClick={e => e.stopPropagation()}
          />
        )
      })}
    </span>
  )
}

export function AverageDuration({ summary }) {
  const { t } = useTranslation('workflows')

  if (summary?.averageMs == null) return <span title={t('strip.noAverage')}>–</span>

  return (
    <span title={t('strip.averageTitle', { completed: summary.averagedOver, total: summary.runs.length })}>
      {formatDurationMs(summary.averageMs)}
    </span>
  )
}

export default WorkflowRunStrip

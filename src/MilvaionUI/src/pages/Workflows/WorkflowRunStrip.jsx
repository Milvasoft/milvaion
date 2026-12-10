import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import { RECENT_RUNS, describeRuns, runStatus } from './workflowListStats'
import { RUN_TONE } from './workflowView'
import './WorkflowView.css'

/**
 * The last runs of a workflow as a row of bars, the newest on the right. A failed run stands taller,
 * so a problem is seen before the colour is.
 *
 * @param {'sm'|'lg'} size sm for a table cell, lg for a card of its own.
 */
function WorkflowRunStrip({ workflowId, summary, size = 'sm' }) {
  const { t } = useTranslation('workflows')
  const className = 'wv-strip' + (size === 'lg' ? ' wv-strip--lg' : '')

  if (summary === undefined) return <span className={`${className} wv-strip--loading`} aria-label={t('strip.loading')} />
  if (summary === null) return <span className="wv-strip-note">{t('strip.loadFailed')}</span>
  if (summary.runs.length === 0) return <span className="wv-strip-note">{t('strip.none')}</span>

  return (
    <span
      className={className}
      role="group"
      aria-label={t('strip.label', { total: summary.runs.length, summary: describeRuns(summary.runs) })}
    >
      {Array.from({ length: Math.max(0, RECENT_RUNS - summary.runs.length) }, (_, i) => <span key={`none-${i}`} className="wv-bar is-none" />)}

      {summary.runs.map(run => {
        const { label } = runStatus(run.status)
        const duration = formatDurationMs(run.durationMs)

        return (
          <Link
            key={run.id}
            to={`/workflows/${workflowId}/runs/${run.id}`}
            className={`wv-bar is-${RUN_TONE[run.status] ?? 'idle'}`}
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

  if (summary?.averageMs == null) return <span className="wv-dim" title={t('strip.noAverage')}>–</span>

  return (
    <span title={t('strip.averageTitle', { completed: summary.averagedOver, total: summary.runs.length })}>
      {formatDurationMs(summary.averageMs)}
    </span>
  )
}

export default WorkflowRunStrip

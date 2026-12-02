import { Link } from 'react-router-dom'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import { RECENT_RUNS, describeRuns, runStatus } from './workflowListStats'

/** The last runs of a workflow as a row of bars, the newest on the right. */
function WorkflowRunStrip({ workflowId, summary }) {
  if (summary === undefined) return <span className="wfl-strip wfl-strip--loading" aria-label="Loading the last runs" />
  if (summary === null) return <span className="wfl-strip-note">Runs could not be loaded</span>
  if (summary.runs.length === 0) return <span className="wfl-strip-note">No runs yet</span>

  return (
    <span
      className="wfl-strip"
      role="group"
      aria-label={`Last ${summary.runs.length} runs: ${describeRuns(summary.runs)}`}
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
            aria-label={`${label} run`}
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
  if (summary?.averageMs == null) return <span title="No completed run among the last ones">–</span>

  return (
    <span title={`Average of the ${summary.averagedOver} completed among the last ${summary.runs.length} runs`}>
      {formatDurationMs(summary.averageMs)}
    </span>
  )
}

export default WorkflowRunStrip

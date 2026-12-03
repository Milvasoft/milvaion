import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { useWorkflow } from './workflowLookup'
import { iterationProgress, runPath } from './subWorkflows'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'

/** Above a run started by a Sub-workflow step: which run and step started it. */
export function ParentRunBanner({ run }) {
  const [parent, setParent] = useState(undefined)

  useEffect(() => {
    let active = true

    workflowService.getRunDetail(run.parentRunId)
      .then(r => { if (active) setParent(r?.data ?? null) })
      .catch(() => { if (active) setParent(null) })

    return () => { active = false }
  }, [run.parentRunId])

  const step = parent?.steps?.find(s => s.id === run.parentStepId)

  return (
    <div className="wfr-parent" role="note">
      <Icon name="subdirectory_arrow_right" size={18} />
      <span>
        Started by {step ? <>the step <strong>{step.stepName}</strong> of </> : 'a step of '}
        <Link to={runPath(parent?.workflowId, run.parentRunId)}>
          {parent?.workflowName ? `a run of ${parent.workflowName}` : `run ${run.parentRunId.substring(0, 8)}…`}
        </Link>
        {run.depth > 1 && <span className="wfr-parent-depth"> · {run.depth} levels deep</span>}
        . Cancelling that run cancels this one.
      </span>
    </div>
  )
}

ParentRunBanner.propTypes = { run: PropTypes.object.isRequired }

/** A Sub-workflow step in a run: the workflow it runs and the run it started. */
export function SubRunPanel({ step, stepRun }) {
  const config = step.config ?? {}
  const workflow = useWorkflow(config.workflowId || null)

  return (
    <dl className="wfr-wait">
      <dt>Runs</dt>
      <dd>
        {config.workflowId
          ? <Link to={`/workflows/${config.workflowId}`}>{workflow?.name ?? 'the workflow'}</Link>
          : '—'}
        {config.version != null ? `, version ${config.version}` : ', the version published when the step started'}
      </dd>
      <dt>Run</dt>
      <dd>
        {stepRun.childRunId
          ? <Link to={runPath(config.workflowId, stepRun.childRunId)}><code>{stepRun.childRunId.substring(0, 8)}…</code> <Icon name="open_in_new" size={12} /></Link>
          : stepRun.status === 0 ? 'Not started yet' : 'None was started'}
      </dd>
      {stepRun.port && (
        <>
          <dt>Outcome</dt>
          <dd>{stepRun.port === 'error' ? 'The run did not succeed; the step took error' : 'The run completed; the step took success'}</dd>
        </>
      )}
    </dl>
  )
}

SubRunPanel.propTypes = { step: PropTypes.object.isRequired, stepRun: PropTypes.object.isRequired }

const iterationStatus = { 0: 'Pending', 1: 'Running', 2: 'Completed', 3: 'Failed', 4: 'Skipped', 5: 'Cancelled', 6: 'Delayed' }
const iterationColor = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'skipped', 5: 'cancelled', 6: 'delayed' }

/** A ForEach step in a run: how far it got, and every item with its run. */
export function ForEachPanel({ step, stepRun }) {
  const config = step.config ?? {}
  const workflow = useWorkflow(config.workflowId || null)
  const iterations = [...(stepRun.iterations ?? [])].sort((a, b) => a.iteration - b.iteration)
  const progress = iterationProgress(iterations)
  const percent = progress.total ? Math.round((progress.done / progress.total) * 100) : 0

  return (
    <div className="wfr-foreach">
      <dl className="wfr-wait">
        <dt>Runs</dt>
        <dd>
          {config.workflowId ? <Link to={`/workflows/${config.workflowId}`}>{workflow?.name ?? 'the workflow'}</Link> : '—'}
          {config.version != null ? `, version ${config.version}` : ', the version published when the step started'}
          {`, ${config.concurrency ?? 5} at a time`}
        </dd>
        <dt>Items</dt>
        <dd>
          {progress.total === 0
            ? (stepRun.status === 2 ? 'The list was empty' : 'Not started yet')
            : `${progress.done} of ${progress.total} ended: ${progress.succeeded} completed, ${progress.failed} failed${progress.running ? `, ${progress.running} running` : ''}${progress.pending ? `, ${progress.pending} waiting` : ''}`}
        </dd>
      </dl>

      {progress.total > 0 && (
        <div className="wfr-foreach-bar" role="progressbar" aria-valuemin={0} aria-valuemax={progress.total} aria-valuenow={progress.done} aria-label="Items ended">
          <span className="wfr-foreach-bar-ok" style={{ width: `${(progress.succeeded / progress.total) * 100}%` }} />
          <span className="wfr-foreach-bar-failed" style={{ width: `${(progress.failed / progress.total) * 100}%` }} />
          <span className="wfr-foreach-bar-label">{percent}%</span>
        </div>
      )}

      {iterations.length > 0 && (
        <div className="wfr-foreach-list mv-table-wrap">
          <table className="mv-table">
            <thead>
              <tr>
                <th className="mv-col-tight">Item</th>
                <th className="mv-col-tight">Status</th>
                <th className="mv-col-tight">Run</th>
                <th className="mv-col-tight">Duration</th>
                <th>Error</th>
              </tr>
            </thead>
            <tbody>
              {iterations.map(item => (
                <tr key={item.iteration}>
                  <td className="mv-col-tight" title={`index ${item.iteration - 1} in expressions`}>#{item.iteration}</td>
                  <td className="mv-col-tight">
                    <span className={`wfr-status-badge wfr-status-${iterationColor[item.status]}`}>{iterationStatus[item.status]}</span>
                  </td>
                  <td className="mv-col-tight">
                    {item.childRunId
                      ? <Link to={runPath(config.workflowId, item.childRunId)}><code>{item.childRunId.substring(0, 8)}…</code></Link>
                      : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="mv-col-tight" title={item.startedAt ? `${formatDate(item.startedAt)}${item.endedAt ? ` – ${formatDate(item.endedAt)}` : ''}` : undefined}>
                    {item.startedAt && item.endedAt
                      ? formatDurationMs(new Date(item.endedAt) - new Date(item.startedAt))
                      : item.startedAt ? 'running' : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="wfr-error-cell">{item.error || <span className="mv-table-dim">—</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

ForEachPanel.propTypes = { step: PropTypes.object.isRequired, stepRun: PropTypes.object.isRequired }

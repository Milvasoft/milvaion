import { useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { useWorkflow } from './workflowLookup'
import { runPath } from './subWorkflows'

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

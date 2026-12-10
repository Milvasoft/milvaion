import PropTypes from 'prop-types'
import { Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { formatDurationMs } from '../../../utils/dateUtils'
import RunTimeline from '../RunTimeline'
import { stepStatusColor, stepStatusLabel } from '../stepStatus'
import { RelativeTime, RunStatusBadge } from '../WorkflowViewParts'

/**
 * The dock's "last run" tab: when each step of the newest started run ran, under the canvas being
 * edited, followed live by the workspace while it goes on. A step's bar opens the run.
 */
function LastRunPanel({ run, detail, runPath }) {
  const { t } = useTranslation('workflows')
  const navigate = useNavigate()
  if (!run) return <div className="wsx-empty">{t('workspace.dock.lastRunEmpty')}</div>

  const nodeTypeById = new Map((detail?.steps ?? []).map(s => [s.id, s.nodeType]))
  const colorOf = (stepRun) => stepStatusColor(stepRun, nodeTypeById.get(stepRun.workflowStepId))
  const labelOf = (stepRun) => stepStatusLabel(stepRun, nodeTypeById.get(stepRun.workflowStepId))

  return (
    <div className="wsx-last-run">
      <div className="wsx-last-run-head">
        <RunStatusBadge status={detail?.status ?? run.status} />
        <code className="wsx-mono">{run.id.substring(0, 8)}</code>
        <span className="wsx-dim">{run.triggerReason || t('detail.runs.noReason')}</span>
        <span className="wsx-dim"><RelativeTime value={run.startTime} /></span>
        {run.durationMs ? <span className="wsx-dim">{formatDurationMs(run.durationMs)}</span> : null}
        <span className="wsx-dim">v{run.workflowVersion}</span>
        <Link to={runPath(run.id)} className="wsx-last-run-open">
          {t('workspace.dock.lastRunOpen')} <Icon name="arrow_forward" size={14} />
        </Link>
      </div>

      {!detail && <div className="wsx-empty">{t('detail.runs.loading')}</div>}
      {detail && (
        <RunTimeline
          run={detail}
          colorOf={colorOf}
          labelOf={labelOf}
          selectedStepId={null}
          onSelect={() => navigate(runPath(run.id))}
        />
      )}
    </div>
  )
}

LastRunPanel.propTypes = {
  run: PropTypes.object,
  detail: PropTypes.object,
  runPath: PropTypes.func.isRequired,
}

export default LastRunPanel

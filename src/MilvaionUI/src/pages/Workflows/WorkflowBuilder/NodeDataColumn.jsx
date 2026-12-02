import { Link } from 'react-router-dom'
import Icon from '../../../components/Icon'
import { formatDate } from '../../../utils/dateUtils'

const VIEWS = [
  { value: 'schema', label: 'Schema' },
  { value: 'table', label: 'Table' },
  { value: 'json', label: 'JSON' },
]

/** Says which run the sample values come from. They are never examples. */
function SampleSource({ sample, workflowId }) {
  if (!sample.run) return null

  return (
    <div className="wfb-sample-source">
      <span>
        Sample data from{' '}
        <Link to={`/workflows/${workflowId}/runs/${sample.run.id}`} target="_blank" rel="noreferrer">
          run {sample.run.id.substring(0, 8)}
        </Link>
        {' '}(v{sample.run.workflowVersion}{sample.run.startTime ? `, ${formatDate(sample.run.startTime, 'lll')}` : ''})
      </span>
      <button type="button" onClick={sample.reload} title="Read the last run again" aria-label="Read the last run again">
        <Icon name="refresh" size={14} />
      </button>
    </div>
  )
}

/** A side column of the step panel. Collapsed it is a narrow rail with its title. */
function NodeDataColumn({ title, icon, side, open, onToggle, view, onViewChange, sample, workflowId, children }) {
  if (!open) {
    return (
      <button type="button" className={`wfb-node-rail wfb-node-rail--${side}`} onClick={onToggle} title={`Show ${title.toLowerCase()}`}>
        <Icon name={icon} size={16} />
        <span>{title}</span>
      </button>
    )
  }

  return (
    <div className={`wfb-node-col wfb-node-col--${side}`}>
      <div className="wfb-config-header">
        <h3><Icon name={icon} size={18} /> {title}</h3>
        <button type="button" className="wfb-config-close" onClick={onToggle} title={`Hide ${title.toLowerCase()}`}>
          <Icon name={side === 'input' ? 'chevron_left' : 'chevron_right'} size={20} />
        </button>
      </div>

      <div className="wfb-data-views" role="group" aria-label={`${title} view`}>
        {VIEWS.map(v => (
          <button
            key={v.value}
            type="button"
            className={view === v.value ? 'is-active' : ''}
            aria-pressed={view === v.value}
            onClick={() => onViewChange(v.value)}
          >
            {v.label}
          </button>
        ))}
      </div>

      <div className="wfb-config-body">
        <SampleSource sample={sample} workflowId={workflowId} />
        {children}
      </div>
    </div>
  )
}

export default NodeDataColumn

import { useState } from 'react'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { NODE_TYPE } from './workflowDoc'

/**
 * What a step is connected to, and a way to connect it to another one without dragging.
 */
function StepConnections({ step, steps, edges, onConnect, onSelectEdge, onDeleteEdge }) {
  const [port, setPort] = useState('true')

  const isCondition = step.nodeType === NODE_TYPE.condition
  const nameOf = (tempId) => steps.find(s => s.tempId === tempId)?.stepName || 'Unnamed step'

  const rows = [
    ...edges.filter(e => e.target === step.tempId).map(edge => ({ edge, icon: 'arrow_back', name: nameOf(edge.source) })),
    ...edges.filter(e => e.source === step.tempId).map(edge => ({ edge, icon: 'arrow_forward', name: nameOf(edge.target) })),
  ]

  const candidates = steps.filter(s => s.tempId !== step.tempId)

  return (
    <div className="wfb-field">
      <label>Connections</label>

      {rows.map(({ edge, icon, name }) => (
        <div key={edge.id} className="wfb-connection">
          <button type="button" className="wfb-connection-name" onClick={() => onSelectEdge(edge.id)} title="Edit connection">
            <Icon name={icon} size={14} />
            <span>{name}</span>
            {(edge.label || edge.sourceHandle === 'true' || edge.sourceHandle === 'false') && (
              <em>{edge.label || edge.sourceHandle}</em>
            )}
          </button>
          <button type="button" className="wfb-connection-remove" onClick={() => onDeleteEdge(edge.id)} title="Delete connection">
            <Icon name="close" size={13} />
          </button>
        </div>
      ))}

      {candidates.length > 0 && (
        <div className="wfb-connection-add">
          {isCondition && (
            <Select className="wfb-select" value={port} onChange={e => setPort(e.target.value)} aria-label="Port">
              <option value="true">true</option>
              <option value="false">false</option>
            </Select>
          )}
          <Select
            className="wfb-select"
            value=""
            placeholder="Connect to a step…"
            onChange={e => onConnect(step.tempId, isCondition ? port : null, e.target.value)}
            aria-label="Connect to a step"
          >
            {candidates.map(s => (
              <option key={s.tempId} value={s.tempId}>{s.stepName || 'Unnamed step'}</option>
            ))}
          </Select>
        </div>
      )}
    </div>
  )
}

export default StepConnections

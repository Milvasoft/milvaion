import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { drawnPort, drawnPorts, storedPort } from './workflowDoc'

/**
 * The panel of a selected connection: where it starts and ends, the port it leaves from and
 * its label. Everything the canvas does by dragging can be done here without a mouse.
 */
function EdgeConfigPanel({ edge, steps, onChange, onDelete, onClose }) {
  if (!edge) return null

  const nameOf = (step) => step.stepName || 'Unnamed step'
  const stepOf = (tempId) => steps.find(s => s.tempId === tempId)
  const source = stepOf(edge.source)
  const ports = drawnPorts(source, [edge.sourceHandle])

  // Another step has other ports, so the connection starts from its usual one.
  const setSource = (id) => onChange({ ...edge, source: id, sourceHandle: storedPort(stepOf(id), null) })
  const setTarget = (id) => onChange({ ...edge, target: id, targetHandle: null })

  return (
    <div className="wfb-config-panel">
      <div className="wfb-config-header">
        <h3><Icon name="trending_flat" size={18} /> Connection</h3>
        <button className="wfb-config-close" onClick={onClose} title="Close">
          <Icon name="chevron_right" size={20} />
        </button>
      </div>

      <div className="wfb-config-body">
        <div className="wfb-field">
          <label>From</label>
          <Select className="wfb-select" value={edge.source} onChange={e => setSource(e.target.value)}>
            {steps.filter(s => s.tempId !== edge.target).map(s => (
              <option key={s.tempId} value={s.tempId}>{nameOf(s)}</option>
            ))}
          </Select>
        </div>

        {ports.length > 1 && (
          <div className="wfb-field">
            <label>Port</label>
            <Select
              className="wfb-select"
              value={drawnPort(source, edge.sourceHandle)}
              onChange={e => onChange({ ...edge, sourceHandle: storedPort(source, e.target.value) })}
            >
              {ports.map(port => (
                <option key={port.id} value={port.id}>
                  {port.id === 'any' ? 'any outcome' : port.valid ? port.id : `${port.id} (does not exist)`}
                </option>
              ))}
            </Select>
          </div>
        )}

        <div className="wfb-field">
          <label>To</label>
          <Select className="wfb-select" value={edge.target} onChange={e => setTarget(e.target.value)}>
            {steps.filter(s => s.tempId !== edge.source).map(s => (
              <option key={s.tempId} value={s.tempId}>{nameOf(s)}</option>
            ))}
          </Select>
        </div>

        <div className="wfb-field">
          <label>Label</label>
          <input
            className="wfb-input"
            value={edge.label}
            onChange={e => onChange({ ...edge, label: e.target.value })}
            placeholder="Optional label"
          />
        </div>

        <button type="button" className="wfb-connection-delete" onClick={() => onDelete(edge.id)}>
          <Icon name="delete" size={15} /> Delete connection
        </button>
      </div>
    </div>
  )
}

export default EdgeConfigPanel

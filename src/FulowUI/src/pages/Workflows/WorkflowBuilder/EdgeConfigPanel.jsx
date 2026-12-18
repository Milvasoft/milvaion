import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { drawnPort, drawnPorts, storedPort } from './workflowDoc'

/**
 * The panel of a selected connection: where it starts and ends, the port it leaves from and
 * its label. Everything the canvas does by dragging can be done here without a mouse.
 */
function EdgeConfigPanel({ edge, steps, onChange, onDelete, onClose, onBack = null, backLabel = '' }) {
  const { t } = useTranslation('builder')

  if (!edge) return null

  const nameOf = (step) => step.stepName || t('step.unnamed')
  const stepOf = (tempId) => steps.find(s => s.tempId === tempId)
  const source = stepOf(edge.source)
  const ports = drawnPorts(source, [edge.sourceHandle])

  // Another step has other ports, so the connection starts from its usual one.
  const setSource = (id) => onChange({ ...edge, source: id, sourceHandle: storedPort(stepOf(id), null) })
  const setTarget = (id) => onChange({ ...edge, target: id, targetHandle: null })

  return (
    <div className="wfb-config-panel wfb-config-panel--edge">
      <div className="wfb-config-header">
        {/* Opened from a step's list of connections: back to that step. */}
        {onBack && (
          <button data-tour="connection.back" type="button" className="wfb-config-back" onClick={onBack} title={t('connection.backTo', { name: backLabel })} aria-label={t('connection.backTo', { name: backLabel })}>
            <Icon name="arrow_back" size={18} />
          </button>
        )}
        <h3><Icon name="trending_flat" size={18} /> {t('connection.title')}</h3>
        <button className="wfb-config-close" onClick={onClose} title={t('common:actions.close')}>
          <Icon name="chevron_right" size={20} />
        </button>
      </div>

      <div className="wfb-config-body">
        <div className="wfb-field">
          <label>{t('connection.from')}</label>
          <Select data-tour="connection.from" className="wfb-select" value={edge.source} onChange={e => setSource(e.target.value)}>
            {steps.filter(s => s.tempId !== edge.target).map(s => (
              <option key={s.tempId} value={s.tempId}>{nameOf(s)}</option>
            ))}
          </Select>
        </div>

        {ports.length > 1 && (
          <div className="wfb-field">
            <label>{t('connection.port')}</label>
            <Select
              data-tour="connection.port"
              className="wfb-select"
              value={drawnPort(source, edge.sourceHandle)}
              onChange={e => onChange({ ...edge, sourceHandle: storedPort(source, e.target.value) })}
            >
              {ports.map(port => (
                <option key={port.id} value={port.id}>
                  {port.id === 'any' ? t('connection.anyOutcome') : port.valid ? (port.id === 'error' ? t('ports.onFailure') : port.id) : t('connection.missingPort', { port: port.id })}
                </option>
              ))}
            </Select>
          </div>
        )}

        <div className="wfb-field">
          <label>{t('connection.to')}</label>
          <Select data-tour="connection.to" className="wfb-select" value={edge.target} onChange={e => setTarget(e.target.value)}>
            {steps.filter(s => s.tempId !== edge.source).map(s => (
              <option key={s.tempId} value={s.tempId}>{nameOf(s)}</option>
            ))}
          </Select>
        </div>

        <div className="wfb-field">
          <label>{t('connection.label')}</label>
          <input
            data-tour="connection.label"
            className="wfb-input"
            value={edge.label}
            onChange={e => onChange({ ...edge, label: e.target.value })}
            placeholder={t('connection.labelPlaceholder')}
          />
        </div>

        <button data-tour="connection.delete" type="button" className="wfb-connection-delete" onClick={() => onDelete(edge.id)}>
          <Icon name="delete" size={15} /> {t('connection.delete')}
        </button>
      </div>
    </div>
  )
}

export default EdgeConfigPanel

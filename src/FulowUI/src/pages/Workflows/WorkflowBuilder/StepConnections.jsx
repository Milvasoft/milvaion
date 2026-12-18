import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'

/**
 * What a step is connected to: each connection opens or is removed here. Connections are made on the canvas, by
 * dragging from a step's dot to another step, not here: a second way to make them read as a step still to do.
 */
function StepConnections({ step, steps, edges, onSelectEdge, onDeleteEdge }) {
  const { t } = useTranslation('builder')

  const nameOf = (tempId) => steps.find(s => s.tempId === tempId)?.stepName || t('step.unnamed')

  const rows = [
    ...edges.filter(e => e.target === step.tempId).map(edge => ({ edge, icon: 'arrow_back', name: nameOf(edge.source) })),
    ...edges.filter(e => e.source === step.tempId).map(edge => ({ edge, icon: 'arrow_forward', name: nameOf(edge.target) })),
  ]

  return (
    <div className="wfb-field">
      <label>{t('connection.list')}</label>

      {rows.map(({ edge, icon, name }) => (
        <div key={edge.id} className="wfb-connection">
          <button data-tour="step.connection" type="button" className="wfb-connection-name" onClick={() => onSelectEdge(edge.id)} title={t('connection.edit')}>
            <Icon name={icon} size={14} />
            <span>{name}</span>
            {(edge.label || edge.sourceHandle) && <em>{edge.label || edge.sourceHandle}</em>}
          </button>
          <button type="button" className="wfb-connection-remove" onClick={() => onDeleteEdge(edge.id)} title={t('connection.delete')}>
            <Icon name="close" size={13} />
          </button>
        </div>
      ))}

      {rows.length === 0 && <span className="wfb-hint">{t('connection.dragHint')}</span>}
    </div>
  )
}

export default StepConnections

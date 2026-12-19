import PropTypes from 'prop-types'
import Icon from './Icon'
import { useAssistantDock } from '../contexts/AssistantDockContext'

/**
 * Asks the assistant about what the page shows: opens the dock with a conversation about the subject (a report, logs or
 * an execution), whose data the server collects. Not shown to a user who may not use the assistant.
 */
function AskAiButton({ subject, text, label, className = 'dtl-btn dtl-btn--secondary', iconSize = 17, 'data-tour': dataTour }) {
  const { available, ask } = useAssistantDock()
  if (!available) return null

  return (
    <button type="button" className={className} onClick={() => ask({ subject, text })} data-tour={dataTour}>
      <Icon name="auto_awesome" size={iconSize} />
      <span>{label}</span>
    </button>
  )
}

AskAiButton.propTypes = {
  subject: PropTypes.shape({ kind: PropTypes.oneOf(['report', 'logs', 'execution']).isRequired, title: PropTypes.string.isRequired }).isRequired,
  text: PropTypes.string.isRequired,
  label: PropTypes.string.isRequired,
  className: PropTypes.string,
  iconSize: PropTypes.number,
  'data-tour': PropTypes.string
}

export default AskAiButton

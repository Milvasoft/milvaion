import PropTypes from 'prop-types'
import aiFailureAnalysisService from '../../services/aiFailureAnalysisService'
import AiSendCard from '../../components/AiSendCard'

/** AI analysis of a failed execution. */
function FailureAnalysis({ occurrenceId }) {
  return (
    <AiSendCard
      title="Failure analysis"
      action="Analyze with AI"
      onPreview={() => aiFailureAnalysisService.preview(occurrenceId)}
      onSend={(preview, connectionId) => aiFailureAnalysisService.analyze(occurrenceId, connectionId, preview.hash)}
    />
  )
}

FailureAnalysis.propTypes = { occurrenceId: PropTypes.string.isRequired }

export default FailureAnalysis

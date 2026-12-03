import PropTypes from 'prop-types'
import aiFailureAnalysisService from '../../services/aiFailureAnalysisService'
import AiSendCard from '../../components/AiSendCard'
import { useTranslation } from 'react-i18next'

/** AI analysis of a failed execution. */
function FailureAnalysis({ occurrenceId }) {
  const { t } = useTranslation('executions')

  return (
    <AiSendCard
      title={t('analysis.title')}
      action={t('analysis.action')}
      onPreview={() => aiFailureAnalysisService.preview(occurrenceId)}
      onSend={(preview, connectionId) => aiFailureAnalysisService.analyze(occurrenceId, connectionId, preview.hash)}
    />
  )
}

FailureAnalysis.propTypes = { occurrenceId: PropTypes.string.isRequired }

export default FailureAnalysis

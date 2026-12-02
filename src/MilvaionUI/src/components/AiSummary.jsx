import PropTypes from 'prop-types'
import aiSummaryService from '../services/aiSummaryService'
import AiSendCard from './AiSendCard'

// Values of AiSummaryKind on the API.
const LOGS = 0
const REPORT = 1

/** AI summary of a report, or of the last day of the logs the page shows. */
function AiSummary({ reportId, logFilter }) {
  const request = reportId ? { kind: REPORT, reportId } : { kind: LOGS, ...logFilter }

  return (
    <AiSendCard
      title={reportId ? 'Summary of this report' : 'Summary of the last 24 hours'}
      action="Summarize with AI"
      onPreview={() => aiSummaryService.preview(request)}
      onSend={(preview, connectionId) => aiSummaryService.summarize(request, connectionId, preview)}
    />
  )
}

AiSummary.propTypes = { reportId: PropTypes.string, logFilter: PropTypes.object }

export default AiSummary

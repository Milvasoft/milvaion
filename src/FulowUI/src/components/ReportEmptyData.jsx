import { useTranslation } from 'react-i18next'
import { t as translate } from '../i18n'
import Icon from './Icon'
import { formatDateShort } from '../utils/dateUtils'

/**
 * Per-report explanation of what each report measures and why it can be legitimately empty.
 *
 * A report row is only produced for records that match the report's criteria within the analysis window.
 * Some reports also require a minimum number of executions before a job/workflow is included, so in a
 * low-traffic environment they can be empty even though jobs ran. Stating the criteria here turns a blank
 * chart into an understandable "nothing qualified" message.
 */
const REPORT_TYPES = [
  'FailureRateTrend',
  'PercentileDurations',
  'TopSlowJobs',
  'WorkerThroughput',
  'WorkerUtilizationTrend',
  'CronScheduleVsActual',
  'JobHealthScore',
  'WorkflowSuccessRate',
  'WorkflowStepBottleneck',
  'WorkflowDurationTrend',
]

/** The empty reason and criteria of a report type, in the chosen language; empty object for an unknown type. */
function getReportCriteria(metricType) {
  if (!REPORT_TYPES.includes(metricType)) return {}

  return {
    emptyReason: translate(`components:reportEmpty.reports.${metricType}.emptyReason`),
    criteria: translate(`components:reportEmpty.reports.${metricType}.criteria`),
  }
}

/**
 * Returns true when a parsed report payload has no rows to render, across every report shape
 * (arrays like DataPoints/Jobs/Workers/Workflows, or the object-keyed Jobs map used by percentiles).
 */
export function isReportEmpty(metricType, data) {
  if (!data) return true

  for (const key of ['DataPoints', 'Jobs', 'Workers', 'Workflows']) {
    const value = data[key]
    if (value == null) continue
    if (Array.isArray(value)) return value.length === 0
    if (typeof value === 'object') return Object.keys(value).length === 0
  }

  return false
}

/**
 * Informative empty state shown when a report exists but matched no records. Explains the report's
 * qualifying criteria so an empty result is understood rather than mistaken for a bug.
 */
function ReportEmptyData({ metricType, report }) {
  const { t } = useTranslation('components')
  const info = getReportCriteria(metricType)

  return (
    <div className="empty-state report-empty-data">
      <Icon name="inbox" size={64} />
      <h3>{t('reportEmpty.title')}</h3>
      {report && (
        <p className="report-empty-period">
          {formatDateShort(report.periodStartTime)} &ndash; {formatDateShort(report.periodEndTime)}
        </p>
      )}
      <p>{info.emptyReason || t('reportEmpty.fallback')}</p>
      {info.criteria && (
        <div className="report-criteria">
          <div className="report-criteria-label">
            <Icon name="info" size={16} /> {t('reportEmpty.includes')}
          </div>
          <p>{info.criteria}</p>
        </div>
      )}
    </div>
  )
}

export default ReportEmptyData

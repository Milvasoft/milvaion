import { useState, useEffect, useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import metricReportService from '../../services/metricReportService'
import Icon from '../../components/Icon'
import { reportToTour } from '../../utils/tour'
import { formatDateTime } from '../../utils/dateUtils'
import '../../components/Modal.css'
import './ReportDashboard.css'
import { SkeletonGrid } from '../../components/Skeleton'
import { ListHeader } from '../../components/ListPage'

/* Names and descriptions are in the reports namespace under types.<type>. */
const METRIC_TYPES = [
  {
    type: 'FailureRateTrend',
    icon: 'trending_down',
    color: '#ef4444'
  },
  {
    type: 'PercentileDurations',
    icon: 'show_chart',
    color: '#3b82f6'
  },
  {
    type: 'TopSlowJobs',
    icon: 'hourglass_empty',
    color: '#f59e0b'
  },
  {
    type: 'WorkerThroughput',
    icon: 'speed',
    color: '#10b981'
  },
  {
    type: 'WorkerUtilizationTrend',
    icon: 'timeline',
    color: '#06b6d4'
  },
  {
    type: 'CronScheduleVsActual',
    icon: 'schedule',
    color: '#ec4899'
  },
  {
    type: 'JobHealthScore',
    icon: 'favorite',
    color: '#8b5cf6'
  },
  {
    type: 'WorkflowSuccessRate',
    icon: 'account_tree',
    color: '#6366f1'
  },
  {
    type: 'WorkflowStepBottleneck',
    icon: 'troubleshoot',
    color: '#0ea5e9'
  },
  {
    type: 'WorkflowDurationTrend',
    icon: 'timeline',
    color: '#14b8a6'
  }
]

function ReportDashboard() {
  const navigate = useNavigate()
  const { t } = useTranslation('reports')
  const [latestReports, setLatestReports] = useState({})
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [refreshing, setRefreshing] = useState(false)
  const [cleanupOpen, setCleanupOpen] = useState(false)
  const [retentionDays, setRetentionDays] = useState(30)
  const [cleanupLoading, setCleanupLoading] = useState(false)
  const [cleanupResult, setCleanupResult] = useState(null)

  const fetchLatestReports = useCallback(async () => {
    try {
      setError(null)
      const reports = {}

      await Promise.all(
        METRIC_TYPES.map(async (metric) => {
          try {
            const response = await metricReportService.getLatestReportByType(metric.type)
            if (response?.isSuccess && response.data) {
              reports[metric.type] = response.data
            }
          } catch (err) {
            console.debug(`No report found for ${metric.type}`)
          }
        })
      )

      setLatestReports(reports)
    } catch (err) {
      setError(err.message || translate('reports:detail.fetchFailed'))
    } finally {
      setLoading(false)
      setRefreshing(false)
    }
  }, [])

  useEffect(() => {
    fetchLatestReports()
  }, [fetchLatestReports])

  const handleRefresh = () => {
    setRefreshing(true)
    fetchLatestReports()
  }

  const handleViewReport = (metricType) => {
    navigate(`/reports/${metricType.toLowerCase()}`)
  }

  const handleCleanup = async () => {
    if (retentionDays < 1) return
    try {
      setCleanupLoading(true)
      setCleanupResult(null)
      const response = await metricReportService.deleteOldReports(retentionDays)
      const deletedCount = response?.data ?? 0
      reportToTour('old reports deleted')
      setCleanupResult({ success: true, count: deletedCount })
      fetchLatestReports()
    } catch (err) {
      setCleanupResult({ success: false, message: err.message || t('cleanup.failed') })
    } finally {
      setCleanupLoading(false)
    }
  }

  if (loading) {
    return (
      <div className="page page-container">
        <ListHeader icon="analytics" title={t('dashboard.title')} meta={<span>{t('dashboard.description')}</span>} />
        <SkeletonGrid cards={9} lines={3} />
      </div>
    )
  }

  return (
    <div className="page-container report-dashboard">
      <ListHeader
        icon="analytics"
        title={t('dashboard.title')}
        meta={<>
          <span>{t('dashboard.description')}</span>
          <span>{t('dashboard.generated', { generated: Object.keys(latestReports).length, total: METRIC_TYPES.length })}</span>
        </>}
        actions={<>
          <button
            className="dtl-btn dtl-btn--secondary"
            data-tour="reports.cleanup"
            onClick={() => { setCleanupResult(null); setCleanupOpen(true) }}
          >
            <Icon name="delete_sweep" size={20} />
            {t('cleanup.button')}
          </button>
          <button
            className="dtl-btn dtl-btn--secondary"
            data-tour="reports.refresh"
            onClick={handleRefresh}
            disabled={refreshing}
          >
            <Icon name={refreshing ? 'sync' : 'refresh'} size={20} className={refreshing ? 'spinning' : ''} />
            {t('common:actions.refresh')}
          </button>
        </>}
      />

      {error && (
        <div className="alert alert-error">
          <Icon name="error" size={20} />
          {error}
        </div>
      )}

      <div className="report-grid">
        {METRIC_TYPES.map((metric) => {
          const report = latestReports[metric.type]
          const hasData = !!report

          return (
            <div
              key={metric.type}
              className={`report-card ${!hasData ? 'no-data' : ''}`}
              onClick={() => hasData && handleViewReport(metric.type)}
              style={{ cursor: hasData ? 'pointer' : 'default' }}
            >
              <div className="report-card-header">
                <div className="report-icon" style={{ backgroundColor: `${metric.color}20`, color: metric.color }}>
                  <Icon name={metric.icon} size={32} />
                </div>
                <div className="report-info">
                  <h3>{t(`types.${metric.type}.name`)}</h3>
                  <p>{t(`types.${metric.type}.summary`)}</p>
                </div>
              </div>

              {hasData ? (
                <div className="report-card-body">
                  <div className="report-meta">
                    <div className="meta-item">
                      <Icon name="schedule" size={16} />
                      <span>{formatDateTime(report.generatedAt)}</span>
                    </div>
                    <div className="meta-item">
                      <Icon name="date_range" size={16} />
                      <span>
                        {formatDateTime(report.periodStartTime)} - {formatDateTime(report.periodEndTime)}
                      </span>
                    </div>
                  </div>
                  <div className="report-action">
                    <button className="btn btn-sm btn-primary" data-tour="reports.open">
                      {t('common:actions.viewDetails')}
                      <Icon name="arrow_forward" size={16} />
                    </button>
                  </div>
                </div>
              ) : (
                <div className="report-card-empty">
                  <Icon name="inbox" size={48} />
                  <p>{t('dashboard.noData')}</p>
                  <small>{t('dashboard.notGenerated')}</small>
                </div>
              )}
            </div>
          )
        })}
      </div>

      {cleanupOpen && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setCleanupOpen(false) }}>
          <div className="modal-content modal-warning" role="dialog" aria-modal="true" aria-label={t('cleanup.title')}>
            <div className="modal-header">
              <div className="modal-icon">
                <Icon name="delete_sweep" size={32} />
              </div>
              <h3 className="modal-title">{t('cleanup.title')}</h3>
              <button className="modal-close-btn" onClick={() => setCleanupOpen(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>
            <div className="modal-body">
              <p className="modal-message">
                {t('cleanup.message')}
              </p>
              <div className="cleanup-input-group">
                <label htmlFor="retentionDays">{t('cleanup.retentionDays')}</label>
                <input
                  id="retentionDays"
                  type="number"
                  min="1"
                  value={retentionDays}
                  onChange={(e) => setRetentionDays(Number(e.target.value))}
                  className="cleanup-input"
                />
              </div>
              {cleanupResult && (
                <div className={`cleanup-result ${cleanupResult.success ? 'success' : 'error'}`} role={cleanupResult.success ? 'status' : 'alert'}>
                  <Icon name={cleanupResult.success ? 'check_circle' : 'error'} size={16} />
                  {cleanupResult.success
                    ? t('cleanup.deleted', { count: cleanupResult.count })
                    : cleanupResult.message}
                </div>
              )}
            </div>
            <div className="modal-footer">
              <button className="modal-btn modal-btn-cancel" onClick={() => setCleanupOpen(false)}>
                {t('common:actions.cancel')}
              </button>
              <button
                className="modal-btn modal-btn-confirm modal-btn-warning"
                data-tour="reports.cleanup-confirm"
                onClick={handleCleanup}
                disabled={cleanupLoading || retentionDays < 1}
              >
                {cleanupLoading ? t('common:state.deleting') : t('common:actions.delete')}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default ReportDashboard

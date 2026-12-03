import { useState, useEffect } from 'react'
import { useNavigate } from 'react-router-dom'
import { Trans, useTranslation } from 'react-i18next'
import metricReportService from '../../services/metricReportService'
import ReportEmptyData, { isReportEmpty } from '../../components/ReportEmptyData'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { formatDateTime, formatDateShort } from '../../utils/dateUtils'
import './ReportDetail.css'
import { SkeletonChart } from '../../components/Skeleton'
import Select from '../../components/Select'
import AiSummary from '../../components/AiSummary'
import { periodLabel, num, pct } from './reportFormat'

function JobHealthScoreReport() {
  const navigate = useNavigate()
  const { t } = useTranslation('reports')
  const [reports, setReports] = useState([])
  const [selectedReport, setSelectedReport] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [deleting, setDeleting] = useState(false)
  const { modalProps, showConfirm } = useModal()
  const [searchQuery, setSearchQuery] = useState('')
  const [minSuccessRate, setMinSuccessRate] = useState(0)
  const [activeFilter, setActiveFilter] = useState(null) // 'all' | 'healthy' | 'warning' | 'critical'

  useEffect(() => {
    fetchReports()
  // eslint-disable-next-line react-hooks/exhaustive-deps -- loads once on mount, as before
  }, [])

  const fetchReports = async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await metricReportService.getReports('JobHealthScore')
      const reportList = response?.data?.data || response?.data || []

      if (reportList.length > 0) {
        setReports(reportList)
        setSelectedReport(reportList[0])
      }
    } catch (err) {
      setError(err.message || t('detail.fetchFailed'))
    } finally {
      setLoading(false)
    }
  }

  const handleDelete = async () => {
    if (!selectedReport) return
    const confirmed = await showConfirm(t('detail.deleteConfirm'), t('detail.deleteTitle'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return
    try {
      setDeleting(true)
      await metricReportService.deleteReport(selectedReport.id)
      const remaining = reports.filter(r => r.id !== selectedReport.id)
      setReports(remaining)
      setSelectedReport(remaining.length > 0 ? remaining[0] : null)
    } catch (err) {
      setError(err.message || t('detail.deleteFailed'))
    } finally {
      setDeleting(false)
    }
  }

  const getHealthColor = (successRate) => {
    if (successRate >= 95) return '#10b981'
    if (successRate >= 80) return '#f59e0b'
    return '#ef4444'
  }

  const getHealthLabel = (successRate) => {
    if (successRate >= 95) return t('jobHealth.labels.excellent')
    if (successRate >= 80) return t('jobHealth.labels.good')
    if (successRate >= 60) return t('jobHealth.labels.fair')
    return t('jobHealth.labels.poor')
  }

  const renderHealthScores = () => {
    if (!selectedReport) return null

    const data = JSON.parse(selectedReport.data)

    if (isReportEmpty('JobHealthScore', data)) return <ReportEmptyData metricType="JobHealthScore" report={selectedReport} />

    const totalCount = data.Jobs.length
    const healthyCount = data.Jobs.filter(j => j.SuccessRate >= 95).length
    const warningCount = data.Jobs.filter(j => j.SuccessRate >= 80 && j.SuccessRate < 95).length
    const criticalCount = data.Jobs.filter(j => j.SuccessRate < 80).length

    const filteredJobs = data.Jobs.filter(job => {
      if (searchQuery && !job.JobName.toLowerCase().includes(searchQuery.toLowerCase())) return false
      if (job.SuccessRate < minSuccessRate) return false
      if (activeFilter === 'healthy' && job.SuccessRate < 95) return false
      if (activeFilter === 'warning' && (job.SuccessRate < 80 || job.SuccessRate >= 95)) return false
      if (activeFilter === 'critical' && job.SuccessRate >= 80) return false
      return true
    })

    const filterCards = [
      { key: 'all', label: t('jobHealth.cards.all'), count: totalCount, color: '#3b82f6' },
      { key: 'healthy', label: t('jobHealth.cards.healthy'), count: healthyCount, color: '#10b981' },
      { key: 'warning', label: t('jobHealth.cards.warning'), count: warningCount, color: '#f59e0b' },
      { key: 'critical', label: t('jobHealth.cards.critical'), count: criticalCount, color: '#ef4444' },
    ]

    return (
      <div className="health-scores-container">
        <div className="health-summary">
          {filterCards.map(card => (
            <div
              key={card.key}
              className={`stat-card stat-card-clickable ${activeFilter === card.key || (card.key === 'all' && activeFilter === null) ? 'stat-card-active' : ''}`}
              style={activeFilter === card.key || (card.key === 'all' && activeFilter === null)
                ? { borderColor: card.color, boxShadow: `0 0 0 1px ${card.color}` }
                : { cursor: 'pointer' }}
              onClick={() => setActiveFilter(card.key === 'all' ? null : (activeFilter === card.key ? null : card.key))}
            >
              <div className="stat-label">{card.label}</div>
              <div className="stat-value" style={{ color: card.color }}>
                {num(card.count)}
              </div>
            </div>
          ))}
        </div>

        <div className="health-filters">
          <div className="health-search">
            <Icon name="search" size={18} />
            <input
              type="text"
              placeholder={t('jobHealth.search')}
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
            />
            {searchQuery && (
              <button className="search-clear" onClick={() => setSearchQuery('')}>
                <Icon name="close" size={16} />
              </button>
            )}
          </div>
          <div className="health-slider">
            <label><Trans t={t} i18nKey="jobHealth.minSuccessRate" values={{ value: pct(minSuccessRate, 0) }} components={{ b: <strong /> }} /></label>
            <input
              type="range"
              min="0"
              max="100"
              value={minSuccessRate}
              onChange={(e) => setMinSuccessRate(Number(e.target.value))}
            />
          </div>
        </div>

        {filteredJobs.length === 0 ? (
          <div className="empty-state">
            <Icon name="filter_list_off" size={48} />
            <h3>{t('jobHealth.noMatch')}</h3>
            <p>{t('jobHealth.noMatchHint')}</p>
          </div>
        ) : (
          <div className="health-cards-grid">
            {filteredJobs.map((job) => {
              const healthColor = getHealthColor(job.SuccessRate)
              const healthLabel = getHealthLabel(job.SuccessRate)

            return (
              <div key={job.JobName} className="health-card">
                <div className="health-card-header">
                  <h4 title={job.JobName}>
                    {job.JobName.length > 40 ? job.JobName.substring(0, 40) + '...' : job.JobName}
                  </h4>
                  <span
                    className="health-badge"
                    style={{
                      backgroundColor: `${healthColor}20`,
                      color: healthColor,
                      border: `1px solid ${healthColor}`
                    }}
                  >
                    {healthLabel}
                  </span>
                </div>

                <div className="health-gauge">
                  <svg viewBox="0 0 200 120" className="gauge-svg">
                    <defs>
                      <linearGradient id={`gauge-gradient-${job.jobName}`} x1="0%" y1="0%" x2="100%" y2="0%">
                        <stop offset="0%" stopColor="#ef4444" />
                        <stop offset="50%" stopColor="#f59e0b" />
                        <stop offset="100%" stopColor="#10b981" />
                      </linearGradient>
                    </defs>

                    <path
                      d="M 20 100 A 80 80 0 0 1 180 100"
                      fill="none"
                      stroke="var(--border-color)"
                      strokeWidth="12"
                      strokeLinecap="round"
                    />

                    <path
                      d="M 20 100 A 80 80 0 0 1 180 100"
                      fill="none"
                      stroke={`url(#gauge-gradient-${job.JobName})`}
                      strokeWidth="12"
                      strokeLinecap="round"
                      strokeDasharray={`${(job.SuccessRate / 100) * 251.2} 251.2`}
                    />

                    <text
                      x="100"
                      y="80"
                      textAnchor="middle"
                      fontSize="32"
                      fontWeight="bold"
                      fill={healthColor}
                    >
                      {pct(job.SuccessRate, 1)}
                    </text>
                  </svg>
                </div>

                <div className="health-stats">
                  <div className="health-stat">
                    <Icon name="check_circle" size={16} />
                    <span className="stat-label">{t('jobHealth.stats.success')}</span>
                    <span className="stat-value">{num(job.SuccessCount)}</span>
                  </div>
                  <div className="health-stat">
                    <Icon name="cancel" size={16} />
                    <span className="stat-label">{t('jobHealth.stats.failed')}</span>
                    <span className="stat-value">{num(job.FailureCount)}</span>
                  </div>
                  <div className="health-stat">
                    <Icon name="pending_actions" size={16} />
                    <span className="stat-label">{t('jobHealth.stats.total')}</span>
                    <span className="stat-value">{num(job.TotalOccurrences)}</span>
                  </div>
                </div>
              </div>
            )
          })}
          </div>
        )}
      </div>
    )
  }

  if (loading) {
    return (
      <div className="page-container">
        <div className="page-header">
          <h1><Icon name="favorite" size={28} /> {t('types.JobHealthScore.name')}</h1>
        </div>
        <SkeletonChart bars={14} height={300} />
      </div>
    )
  }

  return (
    <div className="page-container report-detail">
      <div className="page-header">
        <div>
          <button className="btn-back" onClick={() => navigate('/reports')}>
            <Icon name="arrow_back" size={20} />
          </button>
          <h1><Icon name="favorite" size={28} /> {t('types.JobHealthScore.name')}</h1>
          <p className="page-description">{t('jobHealth.description')}</p>
          {selectedReport?.period && <span className="report-period-badge">{periodLabel(selectedReport.period)}</span>}
        </div>
        <div className="page-header-actions">
          {reports.length > 1 && (
            <Select
              className="report-select"
              value={selectedReport?.id || ''}
              onChange={(e) => {
                const report = reports.find(r => r.id === e.target.value)
                setSelectedReport(report)
              }}
            >
              {reports.map((report) => (
                <option key={report.id} value={report.id}>
                  {report.period ? periodLabel(report.period) + ' • ' : ''}{formatDateTime(report.generatedAt)} ({formatDateShort(report.periodStartTime)} - {formatDateShort(report.periodEndTime)})
                </option>
              ))}
            </Select>
          )}
          {selectedReport && (
            <button
              className="btn-delete-report"
              onClick={handleDelete}
              disabled={deleting}
            >
              <Icon name="delete" size={20} />
              {deleting ? t('common:state.deleting') : t('common:actions.delete')}
            </button>
          )}
          <button
            className="btn btn-secondary"
            onClick={fetchReports}
            disabled={loading}
          >
            <Icon name="refresh" size={20} />
            {t('common:actions.refresh')}
          </button>
        </div>
      </div>

      {error && (
        <div className="alert alert-error">
          <Icon name="error" size={20} />
          {error}
        </div>
      )}

      {reports.length === 0 ? (
        <div className="empty-state">
          <Icon name="inbox" size={64} />
          <h3>{t('detail.emptyTitle')}</h3>
          <p>{t('detail.emptyHint')}</p>
        </div>
      ) : (
        <>
          {renderHealthScores()}
        </>
      )}

      {selectedReport && <AiSummary key={selectedReport.id} reportId={selectedReport.id} />}

      <Modal {...modalProps} />
    </div>
  )
}

export default JobHealthScoreReport

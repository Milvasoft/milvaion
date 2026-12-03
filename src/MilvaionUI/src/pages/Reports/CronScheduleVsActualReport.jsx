import { useState, useEffect } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { ScatterChart, Scatter, XAxis, YAxis, CartesianGrid, Tooltip, ResponsiveContainer, ReferenceLine, ZAxis } from 'recharts'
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
import { periodLabel, num, secs } from './reportFormat'

function CronScheduleVsActualReport() {
  const navigate = useNavigate()
  const { t } = useTranslation('reports')
  const [reports, setReports] = useState([])
  const [selectedReport, setSelectedReport] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [deleting, setDeleting] = useState(false)
  const { modalProps, showConfirm } = useModal()
  const [currentPage, setCurrentPage] = useState(1)
  const pageSize = 15

  useEffect(() => {
    fetchReports()
  // eslint-disable-next-line react-hooks/exhaustive-deps -- loads once on mount, as before
  }, [])

  const fetchReports = async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await metricReportService.getReports('CronScheduleVsActual')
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

  const renderChart = () => {
    if (!selectedReport) return null

    const data = JSON.parse(selectedReport.data)

    if (isReportEmpty('CronScheduleVsActual', data)) return <ReportEmptyData metricType="CronScheduleVsActual" report={selectedReport} />

    const chartData = data.Jobs.map((job, index) => ({
      jobName: job.JobName,
      deviationSeconds: job.DeviationSeconds,
      scheduledTime: new Date(job.ScheduledTime).getTime(),
      actualTime: new Date(job.ActualTime).getTime(),
      index: index
    }))

    const avgDeviation = chartData.reduce((sum, d) => sum + Math.abs(d.deviationSeconds), 0) / chartData.length
    const maxDeviation = Math.max(...chartData.map(d => Math.abs(d.deviationSeconds)))
    const onTimeJobs = chartData.filter(d => Math.abs(d.deviationSeconds) < 10).length

    return (
      <div className="chart-container">
        <div className="chart-stats">
          <div className="stat-card">
            <div className="stat-label">{t('cron.avgDeviation')}</div>
            <div className="stat-value" style={{ color: '#f59e0b' }}>
              {secs(avgDeviation, 1)}
            </div>
          </div>
          <div className="stat-card">
            <div className="stat-label">{t('cron.maxDeviation')}</div>
            <div className="stat-value" style={{ color: '#ef4444' }}>
              {secs(maxDeviation, 1)}
            </div>
          </div>
          <div className="stat-card">
            <div className="stat-label">{t('cron.onTimeJobs')}</div>
            <div className="stat-value" style={{ color: '#10b981' }}>
              {num(onTimeJobs)} / {num(chartData.length)}
            </div>
          </div>
        </div>

        <div className="schedule-table">
          <table>
            <thead>
              <tr>
                <th>{t('cron.columns.jobName')}</th>
                <th>{t('cron.columns.scheduledTime')}</th>
                <th>{t('cron.columns.actualTime')}</th>
                <th>{t('cron.columns.deviation')}</th>
              </tr>
            </thead>
            <tbody>
              {data.Jobs.slice((currentPage - 1) * pageSize, currentPage * pageSize).map((job, i) => {
                const deviation = job.DeviationSeconds
                const deviationColor = Math.abs(deviation) < 10 ? '#10b981' :
                                      Math.abs(deviation) < 60 ? '#f59e0b' : '#ef4444'

                return (
                  <tr
                    key={job.OccurrenceId || `${job.JobName}-${i}`}
                    className="schedule-row-clickable"
                    onClick={() => job.OccurrenceId && navigate(`/occurrences/${job.OccurrenceId}`)}
                  >
                    <td className="job-name-cell">
                      {job.JobId ? (
                        <a href={`/jobs/${job.JobId}`} onClick={(e) => { e.stopPropagation(); e.preventDefault(); navigate(`/jobs/${job.JobId}`) }} className="table-link">
                          {job.JobName}
                        </a>
                      ) : job.JobName}
                    </td>
                    <td>{formatDateTime(job.ScheduledTime)}</td>
                    <td>{formatDateTime(job.ActualTime)}</td>
                    <td>
                      <span
                        className="deviation-badge"
                        style={{
                          backgroundColor: `${deviationColor}20`,
                          color: deviationColor,
                          border: `1px solid ${deviationColor}`
                        }}
                      >
                        {deviation > 0 ? '+' : ''}{secs(deviation, 1)}
                      </span>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>

          {data.Jobs.length > pageSize && (
            <div className="table-pagination">
              <button
                className="btn btn-sm btn-secondary"
                disabled={currentPage === 1}
                onClick={() => setCurrentPage(p => p - 1)}
              >
                <Icon name="chevron_left" size={16} />
              </button>
              <span className="pagination-info">
                {num((currentPage - 1) * pageSize + 1)}–{num(Math.min(currentPage * pageSize, data.Jobs.length))} / {num(data.Jobs.length)}
              </span>
              <button
                className="btn btn-sm btn-secondary"
                disabled={currentPage * pageSize >= data.Jobs.length}
                onClick={() => setCurrentPage(p => p + 1)}
              >
                <Icon name="chevron_right" size={16} />
              </button>
            </div>
          )}
        </div>

        <ResponsiveContainer width="100%" height={300}>
          <ScatterChart margin={{ top: 20, right: 30, left: 20, bottom: 20 }}>
            <CartesianGrid strokeDasharray="3 3" stroke="var(--border-color)" />
            <XAxis
              type="number"
              dataKey="index"
              name={t('cron.chart.jobIndex')}
              stroke="var(--text-secondary)"
              label={{ value: t('cron.chart.jobIndex'), position: 'insideBottom', offset: -10 }}
              tickFormatter={num}
            />
            <YAxis
              type="number"
              dataKey="deviationSeconds"
              name={t('cron.chart.deviationShort')}
              stroke="var(--text-secondary)"
              label={{ value: t('cron.chart.deviationSeconds'), angle: -90, position: 'insideLeft' }}
              tickFormatter={num}
            />
            <ZAxis range={[100, 100]} />
            <Tooltip
              contentStyle={{
                backgroundColor: 'var(--surface-bg)',
                border: '1px solid var(--border-color)',
                borderRadius: '8px'
              }}
              formatter={(value) => [secs(value, 2), t('cron.columns.deviation')]}
              labelFormatter={(label) => {
                const item = chartData.find(d => d.index === label)
                return item?.jobName || t('cron.chart.jobFallback', { index: label })
              }}
            />
            <ReferenceLine y={0} stroke="#6b7280" strokeDasharray="3 3" />
            <Scatter
              data={chartData}
              fill="#3b82f6"
              shape={(props) => {
                const { cx, cy, payload } = props
                const color = Math.abs(payload.deviationSeconds) < 10 ? '#10b981' :
                             Math.abs(payload.deviationSeconds) < 60 ? '#f59e0b' : '#ef4444'
                return <circle cx={cx} cy={cy} r={6} fill={color} />
              }}
            />
          </ScatterChart>
        </ResponsiveContainer>
      </div>
    )
  }

  if (loading) {
    return (
      <div className="page-container">
        <div className="page-header">
          <h1><Icon name="schedule" size={28} /> {t('types.CronScheduleVsActual.name')}</h1>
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
          <h1><Icon name="schedule" size={28} /> {t('types.CronScheduleVsActual.name')}</h1>
          <p className="page-description">{t('cron.description')}</p>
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
          {renderChart()}
        </>
      )}

      {selectedReport && <AiSummary key={selectedReport.id} reportId={selectedReport.id} />}

      <Modal {...modalProps} />
    </div>
  )
}

export default CronScheduleVsActualReport

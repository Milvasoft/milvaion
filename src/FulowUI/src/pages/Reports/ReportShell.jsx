import { useCallback, useEffect, useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import metricReportService from '../../services/metricReportService'
import ReportEmptyData, { isReportEmpty } from '../../components/ReportEmptyData'
import DetailHeader, { DetailBadge } from '../../components/DetailHeader'
import Icon from '../../components/Icon'
import { reportToTour } from '../../utils/tour'
import Modal from '../../components/Modal'
import Select from '../../components/Select'
import AskAiButton from '../../components/AskAiButton'
import { SkeletonChart } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { formatDateTime, formatDateShort } from '../../utils/dateUtils'
import { periodLabel, num } from './reportFormat'
import './ReportShell.css'

/*
 * The frame every report page shares: it loads the reports of one type, lets the user pick one of the kept
 * reports, delete it or refresh, and shows the shared header (DetailHeader with the generation time and the
 * analysed window). The page only draws the body, from the parsed data of the chosen report:
 *
 *   <ReportShell metricType="FailureRateTrend" icon="trending_up" tone="bad" description={...}>
 *     {(data, report) => <>...</>}
 *   </ReportShell>
 *
 * When the report has no rows, the shared empty explanation is shown instead of the body.
 */
export default function ReportShell({ metricType, icon, tone = 'accent', description, children }) {
  const { t } = useTranslation('reports')
  const [reports, setReports] = useState([])
  const [selectedId, setSelectedId] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [deleting, setDeleting] = useState(false)
  const { modalProps, showConfirm } = useModal()

  const fetchReports = useCallback(async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await metricReportService.getReports(metricType)
      const list = response?.data?.data || response?.data || []
      const items = Array.isArray(list) ? list : []

      setReports(items)
      setSelectedId(current => (items.some(r => r.id === current) ? current : items[0]?.id ?? null))
    } catch (err) {
      setError(err.message || t('detail.fetchFailed'))
    } finally {
      setLoading(false)
    }
  }, [metricType, t])

  useEffect(() => { fetchReports() }, [fetchReports])

  const report = reports.find(r => r.id === selectedId) ?? null

  const data = useMemo(() => {
    if (!report?.data) return null

    try {
      return JSON.parse(report.data)
    } catch {
      return null
    }
  }, [report])

  const handleDelete = async () => {
    if (!report) return
    const confirmed = await showConfirm(t('detail.deleteConfirm'), t('detail.deleteTitle'), t('common:actions.delete'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      setDeleting(true)
      await metricReportService.deleteReport(report.id)
      reportToTour('report deleted')
      const remaining = reports.filter(r => r.id !== report.id)
      setReports(remaining)
      setSelectedId(remaining[0]?.id ?? null)
    } catch (err) {
      setError(err.message || t('detail.deleteFailed'))
    } finally {
      setDeleting(false)
    }
  }

  const title = t(`types.${metricType}.name`)

  const actions = (
    <>
      {report && data != null && (
        <AskAiButton
          subject={{ kind: 'report', title: t('assistant:subject.reportTitle', { name: title }), id: report.id }}
          text={t('assistant:subject.reportAsk', { name: title })}
          label={t('assistant:subject.summarize')}
          data-tour="reports.summarize"
        />
      )}
      {reports.length > 1 && (
        <Select
          className="rp-version"
          value={selectedId || ''}
          onChange={(e) => setSelectedId(e.target.value)}
          title={t('detail.version')}
        >
          {reports.map(r => (
            <option key={r.id} value={r.id}>
              {r.period ? periodLabel(r.period) + ' · ' : ''}{formatDateTime(r.generatedAt)}
            </option>
          ))}
        </Select>
      )}
      <button type="button" className="rp-icon-btn dh-icon-btn" onClick={fetchReports} disabled={loading} title={t('common:actions.refresh')} aria-label={t('common:actions.refresh')}>
        <Icon name="refresh" size={18} />
      </button>
      {report && (
        <button type="button" className="rp-icon-btn is-danger dh-icon-btn" data-tour="reports.delete" onClick={handleDelete} disabled={deleting} title={t('common:actions.delete')} aria-label={t('common:actions.delete')}>
          <Icon name="delete" size={18} />
        </button>
      )}
    </>
  )

  const facts = report ? [
    { key: 'generated', icon: 'schedule', label: t('detail.generated'), value: formatDateTime(report.generatedAt) },
    {
      key: 'window',
      icon: 'date_range',
      label: t('detail.window'),
      value: `${formatDateShort(report.periodStartTime)} – ${formatDateShort(report.periodEndTime)}`,
    },
    { key: 'kept', icon: 'history', label: t('detail.kept'), value: num(reports.length) },
  ] : []

  const empty = report && (data == null || isReportEmpty(metricType, data))

  return (
    <div className="page-container rp">
      <DetailHeader
        backTo="/reports"
        backLabel={t('dashboard.title')}
        icon={icon}
        tone={tone}
        title={title}
        badges={report?.period && <DetailBadge tone="accent" icon="event_repeat">{periodLabel(report.period)}</DetailBadge>}
        description={description}
        actions={actions}
        facts={facts}
      />

      {error && (
        <div className="alert alert-error">
          <Icon name="error" size={20} />
          {error}
        </div>
      )}

      {loading && reports.length === 0 ? (
        <SkeletonChart bars={14} height={300} />
      ) : reports.length === 0 ? (
        <div className="rp-empty">
          <Icon name="inbox" size={40} />
          <h3>{t('detail.emptyTitle')}</h3>
          <p>{t('detail.emptyHint')}</p>
        </div>
      ) : empty ? (
        <ReportEmptyData metricType={metricType} report={report} />
      ) : (
        <div className="rp-body">{children(data, report)}</div>
      )}

      <Modal {...modalProps} />
    </div>
  )
}

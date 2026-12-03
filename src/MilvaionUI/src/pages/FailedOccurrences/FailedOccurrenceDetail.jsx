import { useState, useEffect, useCallback } from 'react'
import { useParams, useNavigate, Link } from 'react-router-dom'
import failedOccurrenceService from '../../services/failedOccurrenceService'
import { formatDateTime } from '../../utils/dateUtils'
import Modal from '../../components/Modal'
import Icon from '../../components/Icon'
import CollapsibleSection from '../../components/CollapsibleSection'
import JsonView from '../../components/JsonView'
import { SkeletonDetail } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import './FailedOccurrenceDetail.css'
import Select from '../../components/Select'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'

// The value is stored with the resolution as it is; only the label is translated.
const RESOLUTION_ACTIONS = [
  { value: 'Manually resolved', labelKey: 'failed.actions.manual' },
  { value: 'Retried manually', labelKey: 'failed.actions.retried' },
  { value: 'Fixed data and re-queued', labelKey: 'failed.actions.fixedData' },
  { value: 'Ignored - invalid data', labelKey: 'failed.actions.ignoredInvalid' },
  { value: 'Ignored - duplicate', labelKey: 'failed.actions.ignoredDuplicate' },
  { value: 'Fixed configuration', labelKey: 'failed.actions.fixedConfig' },
  { value: 'Other', labelKey: 'failed.actions.other' },
]

function FailedOccurrenceDetail() {
  const { t } = useTranslation('executions')
  const { id } = useParams()
  const navigate = useNavigate()
  const [job, setJob] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const { modalProps, showConfirm, showSuccess, showError, showModal } = useModal()

  const loadJob = useCallback(async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await failedOccurrenceService.getById(id)
      setJob(response.data)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('executions:failed.detailLoadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [id])

  useEffect(() => {
    loadJob()

    // Auto-refresh every 30 seconds (seamless data refresh)
    const refreshInterval = setInterval(() => {
      loadJob()
    }, 30000) // 30 seconds

    return () => clearInterval(refreshInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id])

  const handleDelete = async () => {
    const confirmed = await showConfirm(
      t('failed.deleteConfirm', { count: 1 }),
      t('failed.deleteTitle'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = await failedOccurrenceService.delete(id)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('failed.deleteFailed')
        await showError(message)
        return
      }

      await showSuccess(t('failed.deleted', { count: 1 }))
      navigate('/failed-executions')
    } catch (err) {
      await showError(t('failed.deleteFailedRetry'))
      console.error(err)
    }
  }

  const handleResolve = async () => {
    // Create form state to track input values
    let resolutionActionValue = 'Manually resolved'
    let resolutionNoteValue = ''

    const modalContent = (
      <div className="resolve-form">
        <div className="form-group">
          <label htmlFor="resolutionAction">{t('failed.resolve.action')} *</label>
          <Select
            id="resolutionAction"
            className="form-control"
            defaultValue="Manually resolved"
            onChange={(e) => { resolutionActionValue = e.target.value }}
          >
            {RESOLUTION_ACTIONS.map(action => (
              <option key={action.value} value={action.value}>{t(action.labelKey)}</option>
            ))}
          </Select>
        </div>
        <div className="form-group">
          <label htmlFor="resolutionNote">{t('failed.resolve.notes')} *</label>
          <textarea
            id="resolutionNote"
            className="form-control"
            rows="4"
            placeholder={t('failed.resolve.notesPlaceholder')}
            onChange={(e) => { resolutionNoteValue = e.target.value }}
            required
          />
        </div>
      </div>
    )

    const confirmed = await showModal(
      modalContent,
      t('failed.resolve.title', { count: 1 }),
      t('failed.resolve.confirm'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    // Get values from DOM as fallback (in case onChange didn't fire)
    const resolutionActionElement = document.getElementById('resolutionAction')
    const resolutionNoteElement = document.getElementById('resolutionNote')

    const resolutionAction = resolutionActionElement?.value || resolutionActionValue
    const resolutionNote = resolutionNoteElement?.value || resolutionNoteValue

    if (!resolutionNote.trim()) {
      await showError(t('failed.resolve.notesRequired'))
      return
    }

    try {
      const response = await failedOccurrenceService.markAsResolved(id, resolutionNote, resolutionAction)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('failed.resolve.failedOne')
        await showError(message)
        return
      }

      await loadJob()
      await showSuccess(t('failed.resolve.done', { count: 1 }))
    } catch (err) {
      await showError(t('failed.resolve.failed'))
      console.error(err)
    }
  }

  if (loading) return <SkeletonDetail />
  if (error) return <div className="error">{error}</div>
  if (!job) return <div className="error">{t('failed.notFound')}</div>

  const failureTypeInfo = failedOccurrenceService.getFailureTypeInfo(job.failureType)

  // A stored action that is one of the offered ones is shown in the current language; anything else as written.
  const actionLabel = (value) => {
    const known = RESOLUTION_ACTIONS.find(action => action.value === value)
    return known ? t(known.labelKey) : value
  }

  return (
    <div className="page failed-job-detail">
      <Modal {...modalProps} />

      {/* Header */}
      <div className="dtl-header">
        <div className="dtl-header-left">
          <Link to="/failed-executions" className="dtl-back" title={t('failed.back')}>
            <Icon name="arrow_back" size={24} />
          </Link>
          <div className="dtl-title">
            <h1>
              <Icon name="error" size={28} />
              {job.jobDisplayName}
              <span className={`dtl-badge ${job.resolved ? 'dtl-badge--success' : 'dtl-badge--danger'}`}>
                <Icon name={job.resolved ? 'check_circle' : 'pending'} size={14} />
                {job.resolved ? t('failed.resolved') : t('failed.unresolved')}
              </span>
            </h1>
          </div>
        </div>
        <div className="dtl-actions">
          {!job.resolved && (
            <button onClick={handleResolve} className="dtl-btn dtl-btn--success">
              <Icon name="check" size={18} /> {t('failed.markResolvedButton')}
            </button>
          )}
          {/* Silme düğmesi opacity 0.3 ile neredeyse görünmezdi; tıklanabilir bir
              şeyin görünmemesi, yanlışlıkla basılmasını engellemenin yolu değil. */}
          <button onClick={handleDelete} className="dtl-btn dtl-btn--danger">
            <Icon name="delete" size={18} /> {t('common:actions.delete')}
          </button>
        </div>
      </div>

      {/* Özet şeridi: hata türü, ne zaman ve kaç denemeden sonra. Bunlar üç ayrı
          satırda, ilk kartın içindeydi; sayfaya gelen önce bunlara bakıyor. */}
      <div className={`fo-summary fo-summary--${job.resolved ? 'resolved' : 'open'}`}>
        <div className="fo-summary-metric">
          <label>{t('failed.fields.failureType')}</label>
          <span className={`fo-summary-type ${failureTypeInfo.className}`}>
            <Icon name={failureTypeInfo.icon} size={16} />
            {failureTypeInfo.label}
          </span>
        </div>

        <div className="fo-summary-metric">
          <label>{t('failed.fields.failedAt')}</label>
          <span className="fo-summary-value">{formatDateTime(job.failedAt)}</span>
        </div>

        <div className="fo-summary-metric">
          <label>{t('failed.fields.attempts')}</label>
          <span className="fo-summary-value">
            {job.retryCount}
            <span className="fo-summary-unit">{t('failed.tries', { count: job.retryCount })}</span>
          </span>
        </div>

        <div className="fo-summary-metric">
          <label>{t('fields.worker')}</label>
          <span className="fo-summary-value fo-summary-value--text">{job.workerId || '—'}</span>
        </div>
      </div>

      {/* Sayfaya gelinme sebebi bu; en alttaki üçüncü kart yerine burada. */}
      <div className="fo-exception">
        <div className="fo-exception-head">
          <Icon name="bug_report" size={18} />
          <strong>{t('detail.tabs.exception')}</strong>
        </div>
        <pre>{job.exception}</pre>
      </div>

      {/* Main Content Grid */}
      <div className="detail-grid">
        <CollapsibleSection
          className="detail-card"
          storageKey="milvaion.failedDetail.failureOpen"
          icon="error"
          title={t('failed.sections.failure')}
        >
          <div className="card-content">
            <div className="info-row">
              <span className="label">{t('failed.fields.originalExecuteAt')}</span>
              <span className="value">{job.originalExecuteAt ? formatDateTime(job.originalExecuteAt) : t('failed.notAvailable')}</span>
            </div>
            <div className="info-row">
              <span className="label">{t('failed.fields.failureType')}</span>
              <span className={`value failure-type-badge ${failureTypeInfo.className}`}>
                <Icon name={failureTypeInfo.icon} size={18} />
                {failureTypeInfo.label}
              </span>
            </div>
          </div>
        </CollapsibleSection>

        {/* Job Information Card */}
        <CollapsibleSection
          className="detail-card"
          storageKey="milvaion.failedDetail.jobOpen"
          icon="work"
          title={t('failed.sections.job')}
        >
          <div className="card-content">
            <div className="info-row">
              <span className="label">{t('fields.jobId')}</span>
              <span className="value">
                <Link to={`/jobs/${job.jobId}`} className="job-link">
                  <code>{job.jobId}</code>
                  <Icon name="open_in_new" size={16} />
                </Link>
              </span>
            </div>
            <div className="info-row">
              <span className="label">{t('fields.executionId')}</span>
              <span className="value">
                <Link to={`/occurrences/${job.occurrenceId}`} className="job-link">
                  <code>{job.occurrenceId}</code>
                  <Icon name="open_in_new" size={16} />
                </Link>
              </span>
            </div>
            <div className="info-row">
              <span className="label">{t('fields.correlationId')}</span>
              <span className="value"><code>{job.correlationId}</code></span>
            </div>
            <div className="info-row">
              <span className="label">{t('fields.jobType')}</span>
              <span className="value"><code>{job.jobNameInWorker}</code></span>
            </div>
          </div>
        </CollapsibleSection>

        {/* Job Data Card */}
        {job.jobData && (
          <CollapsibleSection
            className="detail-card full-width"
            storageKey="milvaion.failedDetail.dataOpen"
            icon="data_object"
            title={t('fields.jobData')}
          >
            <div className="card-content">
              {/* `JsonView` parses defensively. The previous version called `JSON.parse`
                  inline, so a payload that would not parse threw during render and blanked
                  the page - on the one screen whose whole purpose is to explain a failure,
                  and where "invalid job data" is itself one of the recorded failure
                  types. */}
              <JsonView data={job.jobData} name="jobData" />
            </div>
          </CollapsibleSection>
        )}

        {/* Resolution Information Card */}
        {job.resolved && (
          <CollapsibleSection
            className="detail-card full-width resolution-card"
            storageKey="milvaion.failedDetail.resolutionOpen"
            icon="check_circle"
            title={t('failed.sections.resolution')}
          >
            <div className="card-content">
              <div className="info-row">
                <span className="label">{t('failed.fields.resolvedBy')}</span>
                <span className="value">{job.resolvedBy}</span>
              </div>
              <div className="info-row">
                <span className="label">{t('failed.fields.resolvedAt')}</span>
                <span className="value">{formatDateTime(job.resolvedAt)}</span>
              </div>
              <div className="info-row">
                <span className="label">{t('failed.resolve.action')}</span>
                <span className="value resolution-action">{actionLabel(job.resolutionAction)}</span>
              </div>
              <div className="info-row">
                <span className="label">{t('failed.fields.resolutionNote')}</span>
                <div className="value resolution-notes">
                  <p>{job.resolutionNote}</p>
                </div>
              </div>
            </div>
          </CollapsibleSection>
        )}
      </div>
    </div>
  )
}

export default FailedOccurrenceDetail



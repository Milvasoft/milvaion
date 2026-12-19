import { useState, useEffect, useCallback } from 'react'
import { useParams, useNavigate, Link } from 'react-router-dom'
import failedOccurrenceService from '../../services/failedOccurrenceService'
import { formatDateTime, formatRelativeTime } from '../../utils/dateUtils'
import { copyText } from '../../utils/clipboard'
import { formatNumber } from '../../i18n/format'
import Modal from '../../components/Modal'
import Icon from '../../components/Icon'
import DetailHeader, { DetailBadge } from '../../components/DetailHeader'
import AuditInfoCard from '../../components/AuditInfoCard'
import JsonView from '../../components/JsonView'
import { SkeletonDetail } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import '../Occurrences/OccurrenceView.css'
import './FailedOccurrenceDetail.css'
import Select from '../../components/Select'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import { issueTrackerService } from '../../services/issueTrackerService'
import { JiraIssueAction } from './JiraIssues'
import useDataChanged from '../../hooks/useDataChanged'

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
  const [copiedKey, setCopiedKey] = useState(null)
  const [jiraEnabled, setJiraEnabled] = useState(false)

  useEffect(() => {
    issueTrackerService.getSetting().then(r => setJiraEnabled(!!r?.data?.isEnabled)).catch(() => setJiraEnabled(false))
  }, [])

  const { modalProps, showConfirm, showSuccess, showError, showModal } = useModal()

  const loadJob = useCallback(async ({ silent = false } = {}) => {
    try {
      if (!silent) setLoading(true)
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

  useDataChanged(() => loadJob({ silent: true }))

  useEffect(() => {
    loadJob()

    // Auto-refresh every 30 seconds (seamless data refresh)
    const refreshInterval = setInterval(() => {
      loadJob({ silent: true })
    }, 30000) // 30 seconds

    return () => clearInterval(refreshInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id])

  const copy = async (key, text) => {
    try {
      await copyText(text)
      setCopiedKey(key)
      setTimeout(() => setCopiedKey(null), 1500)
    } catch (err) {
      console.error('Copy failed:', err)
    }
  }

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

      reportToTour('failed execution deleted')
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

      reportToTour('failed execution resolved')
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

  // The first line of the exception is what people scan for; the rest is the stack trace under it.
  const exceptionHead = job.exception ? String(job.exception).split('\n').find(line => line.trim()) : null

  return (
    <div className="page ov fo">
      <Modal {...modalProps} />

      <DetailHeader
        backTo="/failed-executions"
        backLabel={t('failed.back')}
        icon={job.resolved ? 'task_alt' : 'error'}
        tone={job.resolved ? 'good' : 'bad'}
        title={job.jobDisplayName}
        badges={<>
          <DetailBadge tone={job.resolved ? 'good' : 'bad'} icon={job.resolved ? 'check_circle' : 'pending'}>
            {job.resolved ? t('failed.resolved') : t('failed.unresolved')}
          </DetailBadge>
          <DetailBadge icon={failureTypeInfo.icon} title={t('failed.fields.failureType')}>{failureTypeInfo.label}</DetailBadge>
        </>}
        description={t('failed.headline', { count: job.retryCount, time: formatRelativeTime(job.failedAt) })}
        actions={<>
          {job.occurrenceId && (
            <Link to={`/occurrences/${job.occurrenceId}`} className="dtl-btn dtl-btn--secondary" data-tour="failed.open-execution">
              <Icon name="open_in_new" size={17} /> {t('failed.openExecution')}
            </Link>
          )}
          <JiraIssueAction failedOccurrenceId={job.id ?? id} enabled={jiraEnabled && !job.resolved} />
          {!job.resolved && (
            <button type="button" data-tour="failed.resolve" onClick={handleResolve} className="dtl-btn dtl-btn--success">
              <Icon name="check" size={17} /> {t('failed.markResolvedButton')}
            </button>
          )}
          <button type="button" data-tour="failed.delete" onClick={handleDelete} className="dtl-btn dtl-btn--danger dh-icon-btn fo-icon-btn"
            title={t('common:actions.delete')} aria-label={t('common:actions.delete')}>
            <Icon name="delete" size={17} />
          </button>
          {job.auditInfo && <AuditInfoCard auditInfo={job.auditInfo} />}
        </>}
        facts={[
          {
            key: 'job',
            icon: 'work',
            label: t('fields.job'),
            title: job.jobDisplayName,
            value: job.jobId ? <Link to={`/jobs/${job.jobId}`} className="fo-link">{job.jobDisplayName || shortId(job.jobId)}</Link> : (job.jobDisplayName || '—'),
          },
          { key: 'worker', icon: 'dns', label: t('fields.worker'), value: job.workerId || '—', title: job.workerId || undefined },
          { key: 'type', icon: 'code', label: t('fields.jobType'), value: job.jobNameInWorker || '—', mono: true, title: job.jobNameInWorker || undefined },
          {
            key: 'scheduled',
            icon: 'event',
            label: t('failed.fields.originalExecuteAt'),
            value: job.originalExecuteAt ? formatDateTime(job.originalExecuteAt) : <span className="dh-muted">{t('failed.notAvailable')}</span>,
          },
        ]}
      />

      {/* The four things people look at first: what kind of failure, when, after how many tries, and whether it is handled. */}
      <div className="fo-stats">
        <div className="fo-stat fo-stat--bad">
          <div className="fo-stat-l">{t('failed.fields.failureType')}</div>
          <div className="fo-stat-v fo-stat-v--sm" title={failureTypeInfo.label}>
            <Icon name={failureTypeInfo.icon} size={18} />
            <span>{failureTypeInfo.label}</span>
          </div>
        </div>
        <div className="fo-stat">
          <div className="fo-stat-l">{t('failed.fields.failedAt')}</div>
          <div className="fo-stat-v fo-stat-v--sm">{formatRelativeTime(job.failedAt)}</div>
          <div className="fo-stat-s">{formatDateTime(job.failedAt)}</div>
        </div>
        <div className={`fo-stat${job.retryCount > 1 ? ' fo-stat--warn' : ''}`}>
          <div className="fo-stat-l">{t('failed.fields.attempts')}</div>
          <div className="fo-stat-v">{formatNumber(job.retryCount)}</div>
          <div className="fo-stat-s">{t('failed.tries', { count: job.retryCount })}</div>
        </div>
        <div className={`fo-stat ${job.resolved ? 'fo-stat--good' : 'fo-stat--bad'}`}>
          <div className="fo-stat-l">{t('common:fields.status')}</div>
          <div className="fo-stat-v fo-stat-v--sm">{job.resolved ? t('failed.resolved') : t('failed.unresolved')}</div>
          <div className="fo-stat-s">
            {job.resolved
              ? [job.resolvedBy, job.resolvedAt ? formatRelativeTime(job.resolvedAt) : null].filter(Boolean).join(' · ')
              : t('failed.openSince', { time: formatRelativeTime(job.failedAt) })}
          </div>
        </div>
      </div>

      <div className="ov-grid">
        <div className="ov-col">
          {/* The reason anyone opens this page. */}
          <section className="ov-card ov-error">
            <div className="ov-card-h">
              <h3 title={exceptionHead || undefined}>
                <Icon name="bug_report" size={18} />
                <span>{exceptionHead || t('detail.tabs.exception')}</span>
              </h3>
              {job.exception && (
                <button type="button" className="dtl-btn dtl-btn--secondary ov-sm" onClick={() => copy('exception', job.exception)}>
                  <Icon name={copiedKey === 'exception' ? 'check' : 'content_copy'} size={15} />
                  {copiedKey === 'exception' ? t('common:actions.copied') : t('occurrenceView:error.copyStack')}
                </button>
              )}
            </div>
            {job.exception
              ? <pre className="ov-stack fo-stack">{job.exception}</pre>
              : <p className="ov-card-b ov-muted">{t('occurrenceView:error.noException')}</p>}
          </section>

          {job.jobData && (
            <section className="ov-card">
              <div className="ov-card-h">
                <h3><Icon name="data_object" size={18} /><span>{t('fields.jobData')}</span></h3>
              </div>
              <div className="ov-card-b">
                {/* `JsonView` parses defensively: a payload that will not parse must not blank the page,
                    since "invalid job data" is itself one of the recorded failure types. */}
                <JsonView data={job.jobData} name="jobData" />
              </div>
            </section>
          )}
        </div>

        <aside className="ov-col">
          <section className={`ov-card fo-resolution ${job.resolved ? 'is-resolved' : 'is-open'}`}>
            <div className="ov-card-h">
              <h3>
                <Icon name={job.resolved ? 'check_circle' : 'pending'} size={18} />
                <span>{t('failed.sections.resolution')}</span>
              </h3>
            </div>
            {job.resolved ? (
              <dl className="ov-kv ov-card-b">
                <dt>{t('failed.fields.resolvedBy')}</dt>
                <dd>{job.resolvedBy || '—'}</dd>
                <dt>{t('failed.fields.resolvedAt')}</dt>
                <dd>{job.resolvedAt ? formatDateTime(job.resolvedAt) : '—'}</dd>
                <dt>{t('failed.resolve.action')}</dt>
                <dd><span className="fo-action">{actionLabel(job.resolutionAction) || '—'}</span></dd>
                <dt>{t('failed.fields.resolutionNote')}</dt>
                <dd className="fo-note">{job.resolutionNote || '—'}</dd>
              </dl>
            ) : (
              <div className="ov-card-b fo-open">
                <p>{t('failed.notResolvedYet')}</p>
                <button type="button" onClick={handleResolve} className="dtl-btn dtl-btn--success">
                  <Icon name="check" size={17} /> {t('failed.markResolvedButton')}
                </button>
              </div>
            )}
          </section>

          <section className="ov-card">
            <div className="ov-card-h">
              <h3><Icon name="info" size={18} /><span>{t('failed.sections.job')}</span></h3>
            </div>
            <dl className="ov-kv ov-card-b">
              <dt>{t('fields.jobId')}</dt>
              <dd className="ov-mono ov-copyrow">
                <Link to={`/jobs/${job.jobId}`} title={job.jobId} className="fo-idlink">{shortId(job.jobId)}<Icon name="open_in_new" size={13} /></Link>
              </dd>
              <dt>{t('fields.executionId')}</dt>
              <dd className="ov-mono ov-copyrow">
                <Link to={`/occurrences/${job.occurrenceId}`} title={job.occurrenceId} className="fo-idlink">{shortId(job.occurrenceId)}<Icon name="open_in_new" size={13} /></Link>
                <button type="button" className="ov-copy" onClick={() => copy('occurrence', job.occurrenceId)} title={t('fields.copyExecutionId')} aria-label={t('fields.copyExecutionId')}>
                  <Icon name={copiedKey === 'occurrence' ? 'check' : 'content_copy'} size={14} />
                </button>
              </dd>
              {job.correlationId && (
                <>
                  <dt>{t('fields.correlationId')}</dt>
                  <dd className="ov-mono ov-copyrow">
                    <span title={job.correlationId}>{job.correlationId === job.occurrenceId ? t('fields.sameAsExecution') : shortId(job.correlationId)}</span>
                    <button type="button" className="ov-copy" onClick={() => copy('correlation', job.correlationId)} title={t('fields.copyCorrelationId')} aria-label={t('fields.copyCorrelationId')}>
                      <Icon name={copiedKey === 'correlation' ? 'check' : 'content_copy'} size={14} />
                    </button>
                  </dd>
                </>
              )}
              <dt>{t('fields.jobType')}</dt>
              <dd className="ov-mono">{job.jobNameInWorker || '—'}</dd>
              <dt>{t('fields.worker')}</dt>
              <dd>{job.workerId || '—'}</dd>
              <dt>{t('failed.fields.failedAt')}</dt>
              <dd>{formatDateTime(job.failedAt)}</dd>
            </dl>
          </section>
        </aside>
      </div>
    </div>
  )
}

/** As on the execution page: the start and end of a GUID; the full value is in the title and the copy. */
function shortId(value) {
  if (!value) return '—'
  const text = String(value)
  return text.length > 16 ? `${text.slice(0, 8)}…${text.slice(-6)}` : text
}

export default FailedOccurrenceDetail

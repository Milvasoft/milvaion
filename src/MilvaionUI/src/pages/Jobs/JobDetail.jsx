import { useState, useEffect, useRef, useCallback } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import jobService from '../../services/jobService'
import occurrenceService from '../../services/occurrenceService'
import signalRService from '../../services/signalRService'
import { formatDate } from '../../utils/dateUtils'
import { formatInZone, formatUtcOffset, missedRunPolicyLabel } from '../../utils/timeZones'
import Icon from '../../components/Icon'
import JsonView from '../../components/JsonView'
import JsonEditor from '../../components/JsonEditor'
import Modal from '../../components/Modal'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonDetail } from '../../components/Skeleton'
import CollapsibleSection from '../../components/CollapsibleSection'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { useTriggerJob } from '../../hooks/useTriggerJob'
import { useModal } from '../../hooks/useModal'
import './JobDetail.css'
import CronDisplay from '../../components/CronDisplay'
import OccurrenceTable from '../../components/OccurrenceTable'
import AuditInfoCard from '../../components/AuditInfoCard'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import { formatNumber, formatPercent } from '../../i18n/format'
import { useWorkerCoverage } from '../../hooks/useWorkerCoverage'
import { unservedReason } from '../../utils/workerCoverage'
import { UnservedWorkerBanner } from '../../components/UnservedWorkerBadge'

function JobDetail() {
const { t } = useTranslation('jobs')
const { id } = useParams()
const navigate = useNavigate()
const [job, setJob] = useState(null)
// Worker ids no worker of this project serves: this job would stay queued.
const unserved = useWorkerCoverage()
const [occurrences, setOccurrences] = useState([])
// Ids of executions that just streamed in, so their row flashes on arrival.
const [flashIds, setFlashIds] = useState(() => new Set())
const [loading, setLoading] = useState(true)
const [error, setError] = useState(null)
const [signalRConnected, setSignalRConnected] = useState(false)
const [filterStatus, setFilterStatus] = useState(null)
// The occurrences endpoint is cursor paginated: no page numbers and no total count. cursorHistory doubles as the
// page counter and as the way back, since a cursor only ever points forwards.
const [paginationState, setPaginationState] = useState({
  cursor: null,
  cursorHistory: [],
  hasNextPage: false,
  nextCursor: null,
})
const [pageSize, setPageSize] = useState(10)
const [showTriggerModal, setShowTriggerModal] = useState(false)
const [triggerJobData, setTriggerJobData] = useState('')
const [useCustomData, setUseCustomData] = useState(false)
const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => {
  const saved = localStorage.getItem('jobDetail_autoRefresh')
  return saved !== null ? saved === 'true' : true
})
const [lastRefreshTime, setLastRefreshTime] = useState(null)

/* Deleting a job removes every occurrence and log line it ever produced, which on a job
   with a short schedule is a lot of rows and takes real time. Without this the button sat
   there looking untouched and the only honest reading was that the click had not
   registered. */
const [deleting, setDeleting] = useState(false)

const subscribedOccurrences = useRef(new Set())

const { triggerJob, triggering, modalProps } = useTriggerJob()
const { modalProps: versionModalProps, showModal } = useModal()
const { modalProps: deleteModalProps, showConfirm, showSuccess, showError } = useModal()

  const subscribeToPageOccurrences = useCallback(async (pageOccurrences) => {
    if (!signalRService.isConnected()) return

    // Through the service rather than invoke(): it records the subscription, which is what restores it after a reconnect.
    for (const occId of subscribedOccurrences.current) {
      await signalRService.unsubscribeFromOccurrence(occId)
    }
    subscribedOccurrences.current.clear()

    for (const occ of pageOccurrences) {
      await signalRService.subscribeToOccurrence(occ.id)
      subscribedOccurrences.current.add(occ.id)
    }
  }, [])

  const isInitialLoadRef = useRef(true)

  const loadJobDetails = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) {
        setLoading(true)
      }
      setError(null)

      const jobResponse = await jobService.getById(id)

      setJob(prev => {
        if (!prev) return jobResponse.data

        const hasChanges = Object.keys(jobResponse.data).some(
          key => JSON.stringify(prev[key]) !== JSON.stringify(jobResponse.data[key])
        )

        return hasChanges ? { ...prev, ...jobResponse.data } : prev
      })
      
      setLastRefreshTime(new Date())
    } catch (err) {
      setError(getApiErrorMessage(err, translate('jobs:detail.loadFailed')))
      console.error(err)
    } finally {
      if (showLoading) {
        setLoading(false)
      }
    }
  }, [id])

  const loadOccurrences = useCallback(async () => {
    try {
      const response = await jobService.getOccurrences(id, {
        cursor: paginationState.cursor || undefined,
        rowCount: pageSize,
        status: filterStatus
      })

      setOccurrences(response?.data || [])

      // nextCursor is what the following page is fetched with; hasNextPage is what enables the Next button.
      setPaginationState(prev => ({
        ...prev,
        hasNextPage: response?.hasNextPage ?? false,
        nextCursor: response?.nextCursor ?? null,
      }))
    } catch (err) {
      console.error('Failed to load occurrences:', err)
    }
  }, [id, paginationState.cursor, pageSize, filterStatus])

  const handleNextPage = () => {
    setPaginationState(prev => {
      if (!prev.nextCursor) return prev
      return {
        cursor: prev.nextCursor,
        cursorHistory: [...prev.cursorHistory, prev.cursor],
        hasNextPage: false,
        nextCursor: null,
      }
    })
  }

  const handlePreviousPage = () => {
    setPaginationState(prev => {
      if (prev.cursorHistory.length === 0) return prev
      const newHistory = [...prev.cursorHistory]
      const previousCursor = newHistory.pop() ?? null
      return {
        cursor: previousCursor,
        cursorHistory: newHistory,
        hasNextPage: false,
        nextCursor: null,
      }
    })
  }

  const resetPagination = () =>
    setPaginationState({ cursor: null, cursorHistory: [], hasNextPage: false, nextCursor: null })

  useEffect(() => {
    loadJobDetails(isInitialLoadRef.current)
    isInitialLoadRef.current = false

    const pollInterval = setInterval(() => {
      if (autoRefreshEnabled) {
        loadJobDetails(false)
      }
    }, 10000)

    return () => clearInterval(pollInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id, autoRefreshEnabled])

  useEffect(() => {
    loadOccurrences()
  }, [loadOccurrences])

  useEffect(() => {
    let statusCleanup = null

    const connectSignalR = async () => {
      await signalRService.connect()
      setSignalRConnected(signalRService.isConnected())

      if (occurrences.length > 0) {
        await subscribeToPageOccurrences(occurrences)
      }

      const statusInterval = setInterval(() => {
        const connected = signalRService.isConnected()
        setSignalRConnected(connected)
      }, 5000)

      statusCleanup = () => clearInterval(statusInterval)
    }

    connectSignalR()

    const unsubscribeOccurrenceCreated = signalRService.on('OccurrenceCreated', (occurrence) => {
      const jobId = occurrence.jobId || occurrence.scheduledJobId
      if (jobId === id) {
        // Only prepend on the first page. On a later page the list is anchored to a cursor, so injecting a newer
        // row there would show something that does not belong to the window the user is looking at.
        if (paginationState.cursorHistory.length === 0) {
          setOccurrences(prev => {
            const newList = [occurrence, ...prev]
            return newList.slice(0, pageSize)
          })

          // Flash the new row briefly, then clear the marker so it does not replay.
          if (occurrence.id != null) {
            setFlashIds(prev => new Set(prev).add(occurrence.id))
            setTimeout(() => {
              setFlashIds(prev => {
                const next = new Set(prev)
                next.delete(occurrence.id)
                return next
              })
            }, 1200)
          }

          if (signalRService.isConnected()) {
            signalRService.subscribeToOccurrence(occurrence.id)
              .then(() => subscribedOccurrences.current.add(occurrence.id))
              .catch(console.error)
          }
        }
      }
    })

    const unsubscribeOccurrenceUpdated = signalRService.on('OccurrenceUpdated', (updatedOccurrence) => {
      if (subscribedOccurrences.current.has(updatedOccurrence.id)) {
        setOccurrences(prev => prev.map(occ =>
          occ.id === updatedOccurrence.id ? { ...occ, ...updatedOccurrence } : occ
        ))
      }
    })

    return () => {
      unsubscribeOccurrenceCreated()
      unsubscribeOccurrenceUpdated()

      if (statusCleanup) statusCleanup()

      for (const occId of subscribedOccurrences.current) {
        signalRService.unsubscribeFromOccurrence(occId).catch(console.error)
      }
      subscribedOccurrences.current.clear()
    }
  }, [id, paginationState.cursorHistory.length, pageSize, subscribeToPageOccurrences, occurrences])

  useEffect(() => {
    if (occurrences.length > 0 && signalRService.isConnected()) {
      subscribeToPageOccurrences(occurrences)
    }
  }, [occurrences, subscribeToPageOccurrences])

  const handleTrigger = () => {
    // Reset state and show modal
    setTriggerJobData(job?.jobData || '')
    setUseCustomData(false)
    setShowTriggerModal(true)
  }

  const handleTriggerConfirm = async () => {
    setShowTriggerModal(false)
    const customData = useCustomData ? triggerJobData : null
    await triggerJob(id, 'Manual trigger by user', false, customData, () => {
      // Back to the newest page, where the run that was just started will actually be.
      if (paginationState.cursorHistory.length === 0) {
        loadOccurrences()
      } else {
        resetPagination()
      }
    })
  }

  const handleTriggerCancel = () => {
    setShowTriggerModal(false)
    setTriggerJobData('')
    setUseCustomData(false)
  }

  const handleShowVersionHistory = () => {
    if (!job.jobVersions || job.jobVersions.length === 0) {
      showModal({
        title: t('versions.noneTitle'),
        message: t('versions.noneMessage'),
        confirmText: t('versions.ok'),
        showCancel: false
      })
      return
    }

    const versionHistory = job.jobVersions.map((versionJson, index) => {
      try {
        const parsed = JSON.parse(versionJson)
        return {
          version: job.jobVersions.length - index,
          data: parsed,
          error: null
        }
      } catch (err) {
        console.error('Failed to parse version JSON:', err)
        return {
          version: job.jobVersions.length - index,
          data: null,
          error: t('versions.parseError', { message: err.message })
        }
      }
    })

    const modalContent = (
      <div className="version-history-modal">
        <div className="current-version-info">
          <div className="version-badge-large">
            <Icon name="history" size={20} />
            {t('versions.current', { version: job.version || 1 })}
          </div>
          <p className="version-note">
            {t('versions.showingPrevious', { count: versionHistory.length })}
          </p>
        </div>

        <div className="version-list">
          {versionHistory.map((version, index) => (
            <div key={index} className="version-item">
              <div className="version-header">
                <span className="version-number">
                  <Icon name="label" size={16} />
                  {t('versions.item', { version: version.version })}
                </span>
                <span className="version-date">
                  {version.data?.creationDate ? formatDate(version.data.creationDate) : t('versions.unknownDate')}
                </span>
              </div>
              <div className="version-content">
                {version.error ? (
                  <div className="version-error">
                    <Icon name="error" size={20} />
                    <div>
                      <strong>{t('versions.parseFailed')}</strong>
                      <p>{version.error}</p>
                    </div>
                  </div>
                ) : (
                  <JsonView data={version.data} name={`version ${version.version}`} maxHeight={320} />
                )}
              </div>
            </div>
          ))}
        </div>
      </div>
    )

    showModal({
      message: modalContent,
      title: t('versions.title', { name: job.displayName || job.name }),
      confirmText: t('common:actions.close'),
      showCancel: false,
      className: 'modal-large',
      type: 'custom'
    })
  }

  const handleBulkDelete = async (occurrenceIds) => {
    const confirmed = await showConfirm(
      t('executions:bulkDelete.confirm', { count: occurrenceIds.length }),
      t('executions:bulkDelete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = await occurrenceService.delete(occurrenceIds)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('executions:bulkDelete.failed')
        await showError(message)
        return
      }

      await loadOccurrences()
      await showSuccess(t('executions:bulkDelete.success', { count: occurrenceIds.length }))
    } catch (err) {
      await showError(t('executions:bulkDelete.failedRetry'))
      console.error(err)
    }
  }

  const handleDeleteJob = async () => {
    /*
     * The whole flow is guarded, not just the request.
     *
     * Only the `jobService.delete` call used to be inside a `try`, so anything that failed
     * before it - opening the confirmation, resolving it - threw into nothing and the
     * button simply appeared dead: no request, no message, no way to tell whether the
     * click had even registered. A user-facing action should never fail silently.
     */
    try {
      await runDelete()
    } catch (err) {
      console.error('Delete flow failed before the request was sent:', err)
      await showError(t('delete.flowFailed'))
    }
  }

  const runDelete = async () => {
    const confirmed = await showConfirm(
      t('delete.confirmNamed', { name: job.displayName || job.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    setDeleting(true)

    try {
      const response = await jobService.delete(id)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('delete.failed')
        await showError(message)
        return
      }

      await showSuccess(t('delete.success'))
      // Navigate back to jobs list after successful deletion
      navigate('/jobs')
    } catch (err) {
      await showError(t('delete.failedRetry'))
      console.error(err)
    } finally {
      setDeleting(false)
    }
  }

  if (loading) return <SkeletonDetail />
  if (error) return <div className="error">{error}</div>
  if (!job) return <div className="error">{t('detail.notFound')}</div>

  // Başarı oranının rengi. Hiç çalışmamış bir iş nötr kalıyor: %0 başarı ile
  // "henüz veri yok" aynı şey değil ve kırmızı göstermek yanlış alarm veriyor.
  const healthTone = job.totalExecutions > 0
    ? (job.successRate ?? 0) >= 90 ? 'good' : (job.successRate ?? 0) >= 70 ? 'warn' : 'bad'
    : 'idle'

  // Check if job was auto-disabled
  const isAutoDisabled = job.autoDisableSettings?.disabledAt && !job.isActive

  return (
    <div className="page job-detail">
      <Modal {...modalProps} />
      <Modal {...versionModalProps} />
      <Modal {...deleteModalProps} />

      {/* Trigger Job Modal */}
      {showTriggerModal && (
        <Modal
          isOpen={true}
          onClose={handleTriggerCancel}
          title={t('trigger.modalTitle')}
          message={
            <div className="trigger-modal-content">
              <p className="trigger-modal-description">
                <Trans t={t} i18nKey="trigger.about" values={{ name: job.displayName || job.name }} components={{ b: <strong /> }} />
              </p>

              <div className="trigger-option">
                <label className="trigger-checkbox-label">
                  <input
                    type="checkbox"
                    checked={useCustomData}
                    onChange={(e) => setUseCustomData(e.target.checked)}
                  />
                  <span>{t('trigger.useCustomData')}</span>
                </label>
              </div>

              {useCustomData && (
                <div className="trigger-jobdata-input">
                  <JsonEditor
                    name="triggerJobData"
                    value={triggerJobData}
                    onChange={(e) => setTriggerJobData(e.target.value)}
                    rows={8}
                    placeholder='{"key": "value"}'
                    hint={t('trigger.customDataHint')}
                  />
                </div>
              )}

              {!useCustomData && job.jobData && (
                <div className="trigger-current-data">
                  <label>{t('trigger.currentData')}</label>
                  <pre>{JSON.stringify(JSON.parse(job.jobData || '{}'), null, 2)}</pre>
                </div>
              )}
            </div>
          }
          confirmText={triggering ? t('trigger.triggering') : t('trigger.confirm')}
          cancelText={t('common:actions.cancel')}
          showCancel={true}
          onConfirm={handleTriggerConfirm}
          onCancel={handleTriggerCancel}
          type="confirm"
        />
      )}

      {/* Auto-Disabled Warning Banner */}
      {isAutoDisabled && (
        <div className="auto-disabled-warning">
          <div className="warning-icon">
            <Icon name="warning" size={24} />
          </div>
          <div className="warning-content">
            <h3>{t('autoDisable.bannerTitle')}</h3>
            <p>
              {t('autoDisable.bannerText', { count: job.autoDisableSettings.consecutiveFailureCount || 0 })}
              {job.autoDisableSettings.disabledAt && (
                <> {t('autoDisable.bannerDisabledAt', { date: formatDate(job.autoDisableSettings.disabledAt) })}</>
              )}
            </p>
          </div>
          <Link to={`/jobs/${id}/edit`} className="warning-action">
            {t('autoDisable.reEnable')}
          </Link>
        </div>
      )}

      {/* Header Section */}
      <div className="dtl-header">
        <div className="dtl-header-left">
          <Link to="/jobs" className="dtl-back" title={t('detail.back')}>
            <Icon name="arrow_back" size={24} />
          </Link>

          <div className="dtl-title">
            <h1>
              <Icon name="work" size={28} />
              {/* The name in its own element so it can be told to take the rest of the
                  title row and wrap inside itself, keeping it beside the icon rather than
                  breaking onto a line of its own on a phone. */}
              <span className="dtl-title-text">{job.displayName || job.name}</span>
              <span className={`job-status-badge ${job.isActive ? 'active' : 'inactive'} ${isAutoDisabled ? 'auto-disabled' : ''}`}>
                <Icon name={job.isActive ? 'check_circle' : isAutoDisabled ? 'power_off' : 'pause_circle'} size={16} />
                {isAutoDisabled ? t('autoDisable.badge') : job.isActive ? t('common:values.active') : t('common:values.inactive')}
              </span>
              {/* Ayrı bir rozet: job hâlâ aktif, sadece çalışacak bir şeyi kalmadı.
                  İkisini tek rozette birleştirmek "kullanıcı kapattı" ile "bitti"yi
                  aynı şey gibi gösterirdi. */}
              {job.completedAt && (
                <span
                  className="job-status-badge completed"
                  title={t('badges.completedAtTitle', { date: formatDate(job.completedAt) })}
                >
                  <Icon name="task_alt" size={16} />
                  {t('badges.completed')}
                </span>
              )}
            </h1>

            <div className="title-content">
              {job.tags && (
                <div className="job-tags">
                  {job.tags.split(',').map((tag, index) => (
                    <Link
                      key={index}
                      to="/jobs"
                      state={{ filterByTag: tag.trim() }}
                      className="tag-badge"
                    >
                      <Icon name="label" size={14} />
                      {tag.trim()}
                    </Link>
                  ))}
                </div>
              )}

              {job.externalJobInfo && (
                <div className="external-job-info">
                  <span className="external-badge-large" title={t('badges.externalManagedTitle')}>
                    <Icon name="cloud_sync" size={16} />
                    {t('badges.externalJob')}
                  </span>
                  <span className="external-id">{t('detail.externalId', { id: job.externalJobInfo.externalJobId })}</span>
                </div>
              )}
            </div>
          </div>
        </div>

        <div className="dtl-actions">
          <Link to={`/jobs/${id}/edit`} className="dtl-btn dtl-btn--secondary">
            <Icon name="edit" size={18} /> {t('detail.edit')}
          </Link>
          <button
            onClick={handleTrigger}
            className="dtl-btn dtl-btn--primary"
            disabled={!job.isActive || triggering || job.externalJobInfo}
            title={job.externalJobInfo ? t('actions.externalNoTrigger') : t('actions.triggerJobNow')}
          >
            <Icon name="play_arrow" size={18} /> {triggering ? t('trigger.triggering') : t('actions.triggerNowButton')}
          </button>
          <button
            onClick={handleDeleteJob}
            className="dtl-btn dtl-btn--danger"
            disabled={!!job.externalJobInfo || deleting}
            title={job.externalJobInfo ? t('actions.externalNoDelete') : t('actions.deleteJob')}
          >
            {deleting
              ? <><Icon name="progress_activity" size={18} className="dtl-spin" /> {t('common:state.deleting')}</>
              : <><Icon name="delete" size={18} /> {t('common:actions.delete')}</>}
          </button>
          <AuditInfoCard auditInfo={job.auditInfo} />
        </div>
      </div>

      {/* Sağlık özeti: bir işe bakan önce "sağlıklı mı, ne zaman çalışacak" diye
          soruyor. Bu üç sayı grid'in üçüncü kartında gömülüydü. */}
      {!job.isExternal && <UnservedWorkerBanner item={unservedReason(unserved, job.workerId)} />}

      <div className="jd-summary">
        <div className={`jd-summary-metric jd-summary-metric--${healthTone}`}>
          <label>{t('summary.successRate')}</label>
          <span className="jd-summary-value">
            {job.successRate != null ? formatPercent(job.successRate / 100) : '—'}
          </span>
          <span className="jd-summary-note">
            {job.totalExecutions > 0
              ? t('summary.overRuns', { count: job.totalExecutions })
              : t('summary.noRuns')}
          </span>
        </div>

        <div className="jd-summary-metric">
          <label>{t('summary.averageDuration')}</label>
          <span className="jd-summary-value">
            {job.avarageDuration != null
              ? job.avarageDuration >= 1000
                ? t('common:time.units.sDecimal', { value: formatNumber(job.avarageDuration / 1000, { minimumFractionDigits: 1, maximumFractionDigits: 1 }) })
                : t('common:time.units.ms', { count: Math.round(job.avarageDuration) })
              : '—'}
          </span>
          <span className="jd-summary-note">{t('summary.perExecution')}</span>
        </div>

        <div className="jd-summary-metric">
          <label>{job.cronExpression ? t('summary.nextRun') : t('summary.scheduledFor')}</label>
          <span className="jd-summary-value jd-summary-value--time">
            {job.executeAt ? formatDate(job.executeAt) : '—'}
          </span>
          <span className="jd-summary-note">
            {job.isActive
              ? (job.cronExpression ? t('summary.recurring') : t('summary.oneTime'))
              : t('summary.paused')}
          </span>
        </div>

        <div className="jd-summary-metric">
          <label>{t('filters.worker')}</label>
          <span className="jd-summary-value jd-summary-value--time">{job.workerId || '—'}</span>
          <span className="jd-summary-note">{job.jobType || t('summary.noJobType')}</span>
        </div>
      </div>

      {/* Main Content Grid */}
      <div className="content-grid">
        {/* Job Configuration Card */}
        <CollapsibleSection
          className="info-card config-card"
          storageKey="milvaion.jobDetail.configOpen"
          icon="settings"
          title={t('detail.configuration')}
        >
          <div className="card-body">
            <div className="info-row">
              <span className="info-label">{t('fields.jobType')}</span>
              <span className="info-value code">{job.jobType}</span>
            </div>

            <div className="info-row">
              <span className="info-label">{t('fields.version')}</span>
              <span className="info-value">
                <span className="version-badge">
                  <Icon name="history" size={14} />
                  v{job.version || 1}
                </span>
                {job.jobVersions && job.jobVersions.length > 0 && (
                  <button
                    onClick={handleShowVersionHistory}
                    className="version-history-btn"
                    title={t('versions.view')}
                  >
                    <Icon name="visibility" size={14} />
                    {t('versions.count', { count: job.jobVersions.length })}
                  </button>
                )}
              </span>
            </div>

            {job.workerId && (
              <div className="info-row">
                <span className="info-label">{t('filters.worker')}</span>
                <span className="info-value worker-badge">{job.workerId}</span>
              </div>
            )}

            <div className="info-row">
              <span className="info-label">{t('fields.scheduleType')}</span>
              <span className="info-value">
                {job.cronExpression ? (
                  <span className="schedule-type-badge recurring">
                    <Icon name="repeat" size={16} />
                    {t('filters.recurring')}
                  </span>
                ) : (
                  <span className="schedule-type-badge one-time">
                    <Icon name="event" size={16} />
                    {t('filters.oneTime')}
                  </span>
                )}
              </span>
            </div>

            {job.cronExpression && (
              <div className="info-row">
                <span className="info-label">{t('filters.schedule')}</span>
                <div className="info-value">
                  <CronDisplay expression={job.cronExpression} showTooltip={true} />
                </div>
              </div>
            )}

            {job.cronExpression && (
              <div className="info-row">
                <span className="info-label">{t('fields.timeZone')}</span>
                <span className="info-value">
                  <Icon name="public" size={16} />
                  {job.timeZoneId || 'UTC'}
                  <span className="info-muted"> ({formatUtcOffset(job.timeZoneId || 'UTC')})</span>
                </span>
              </div>
            )}

            {job.executeAt && (
              <div className="info-row">
                <span className="info-label">{job.cronExpression ? t('fields.nextExecution') : t('fields.executeAt')}</span>
                <span className="info-value">
                  {formatDate(job.executeAt)}
                  {job.cronExpression && job.timeZoneId && job.timeZoneId !== 'UTC' && (
                    <span className="info-muted"> · {formatInZone(job.executeAt, job.timeZoneId)} {job.timeZoneId}</span>
                  )}
                </span>
              </div>
            )}

            <div className="info-row">
              <span className="info-label">{t('fields.priority')}</span>
              <span className="info-value">{job.priority ?? 0}{(job.priority ?? 0) === 0 ? ` ${t('detail.priorityDefault')}` : ''}</span>
            </div>

            {job.cronExpression && (
              <div className="info-row">
                <span className="info-label">{t('fields.missedRuns')}</span>
                <span className="info-value">
                  {missedRunPolicyLabel(job.missedRunPolicy)}
                  {(job.missedRunPolicy === 2 || job.missedRunPolicy === 'RunAll') && ` ${t('detail.upTo', { max: job.maxCatchUpRuns })}`}
                </span>
              </div>
            )}

            <div className="info-row">
              <span className="info-label">{t('fields.exclusionCalendars')}</span>
              <span className="info-value">
                {job.exclusionCalendars?.length
                  ? job.exclusionCalendars.map((c, i) => (
                    <span key={c.id}>{i > 0 && ', '}<Link to="/calendars">{c.name}</Link></span>
                  ))
                  : t('common:state.none')}
              </span>
            </div>

            <div className="info-row">
              <span className="info-label">{t('list.concurrentPolicy')}</span>
              <span className="info-value">
                {job.concurrentExecutionPolicy === 0 && (
                  <>
                    <Icon name="block" size={16} />
                    {t('policy.skip')}
                  </>
                )}
                {job.concurrentExecutionPolicy === 1 && (
                  <>
                    <Icon name="schedule" size={16} />
                    {t('policy.queue')}
                  </>
                )}
                {job.concurrentExecutionPolicy === 2 && (
                  <>
                    <Icon name="check" size={16} />
                    {t('policy.allow')}
                  </>
                )}
              </span>
            </div>

            {job.description && (
              <div className="info-row full-width">
                <span className="info-label">{t('common:fields.description')}</span>
                <p className="info-value description">{job.description}</p>
              </div>
            )}

            {job.zombieTimeoutMinutes && (
              <div className="info-row">
                <span className="info-label">{t('fields.zombieTimeout')}</span>
                <span className="info-value">{t('common:time.minutes', { count: job.zombieTimeoutMinutes })}</span>
              </div>
            )}

            {job.executionTimeoutSeconds && (
              <div className="info-row">
                <span className="info-label">{t('fields.executionTimeout')}</span>
                <span className="info-value">{t('common:time.seconds', { count: job.executionTimeoutSeconds })}</span>
              </div>
            )}

            {job.jobData && (
              <div className="info-row full-width">
                <JsonView data={job.jobData} name="jobData" />
              </div>
            )}
          </div>
        </CollapsibleSection>

        {/* Auto-Disable Settings Card */}
        {job.autoDisableSettings && (
          <CollapsibleSection
            className="info-card auto-disable-card"
            storageKey="milvaion.jobDetail.autoDisableOpen"
            icon="power_off"
            title={t('autoDisable.sectionTitle')}
          >
            <div className="card-body">
              <div className="info-row">
                <span className="info-label">{t('common:fields.status')}</span>
                <span className={`info-value badge ${job.autoDisableSettings.enabled !== false ? 'enabled' : 'disabled'}`}>
                  <Icon name={job.autoDisableSettings.enabled !== false ? 'check_circle' : 'cancel'} size={16} />
                  {job.autoDisableSettings.enabled !== false ? t('common:values.enabled') : t('common:values.disabled')}
                </span>
              </div>

              {job.autoDisableSettings.enabled !== false && (
                <>
                  <div className="info-row">
                    <span className="info-label">{t('autoDisable.threshold')}</span>
                    <span className="info-value">
                      {job.autoDisableSettings.threshold || t('autoDisable.thresholdDefault')}
                    </span>
                  </div>

                  <div className="info-row">
                    <span className="info-label">{t('autoDisable.window')}</span>
                    <span className="info-value">
                      {job.autoDisableSettings.failureWindowMinutes ? t('autoDisable.windowMinutes', { count: job.autoDisableSettings.failureWindowMinutes }) : t('autoDisable.windowDefault')}
                    </span>
                  </div>

                  <div className="info-row">
                    <span className="info-label">{t('autoDisable.currentCount')}</span>
                    <span className={`info-value ${job.autoDisableSettings.consecutiveFailureCount > 0 ? 'warning' : ''}`}>
                      {job.autoDisableSettings.consecutiveFailureCount || 0}
                    </span>
                  </div>

                  {job.autoDisableSettings.lastFailureTime && (
                    <div className="info-row">
                      <span className="info-label">{t('autoDisable.lastFailure')}</span>
                      <span className="info-value">
                        {formatDate(job.autoDisableSettings.lastFailureTime)}
                      </span>
                    </div>
                  )}

                  {job.autoDisableSettings.disabledAt && (
                    <div className="info-row">
                      <span className="info-label">{t('autoDisable.disabledAt')}</span>
                      <span className="info-value danger">
                        {formatDate(job.autoDisableSettings.disabledAt)}
                      </span>
                    </div>
                  )}
                </>
              )}
            </div>
          </CollapsibleSection>
        )}

      </div>

      {/* Occurrences Section */}
      <CollapsibleSection
        className="occurrences-card"
        storageKey="milvaion.jobDetail.historyOpen"
        icon="history"
        title={t('detail.history')}
        actions={
          <div className={`signalr-indicator ${signalRConnected ? 'connected' : 'disconnected'}`}>
            <span className="indicator-dot"></span>
            <span>{signalRConnected ? t('detail.live') : t('detail.reconnecting')}</span>
          </div>
        }
      >

        <OccurrenceTable
          occurrences={occurrences}
          flashIds={flashIds}
          loading={false}
          currentPage={paginationState.cursorHistory.length + 1}
          pageSize={pageSize}
          filterStatus={filterStatus}
          onFilterChange={(status) => {
            setFilterStatus(status)
            resetPagination()
          }}
          onPageSizeChange={(newSize) => {
            setPageSize(newSize)
            resetPagination()
          }}
          useCursorPagination={true}
          hasNextPage={paginationState.hasNextPage}
          hasPreviousPage={paginationState.cursorHistory.length > 0}
          onNextPage={handleNextPage}
          onPreviousPage={handlePreviousPage}
          showJobName={false}
          onBulkDelete={handleBulkDelete}
        />
      </CollapsibleSection>

      {/* Auto-refresh indicator */}
      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          localStorage.setItem('jobDetail_autoRefresh', newValue.toString())
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={10}
      />
    </div>
  )
}

export default JobDetail

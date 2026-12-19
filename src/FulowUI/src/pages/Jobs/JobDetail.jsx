import { useState, useEffect, useRef, useCallback } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import jobService from '../../services/jobService'
import occurrenceService from '../../services/occurrenceService'
import signalRService from '../../services/signalRService'
import { formatDate } from '../../utils/dateUtils'
import { formatUtcOffset, missedRunPolicyLabel } from '../../utils/timeZones'
import DetailHeader, { DetailBadge } from '../../components/DetailHeader'
import Icon from '../../components/Icon'
import JsonView from '../../components/JsonView'
import JsonEditor from '../../components/JsonEditor'
import Modal from '../../components/Modal'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonDetail } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { useTriggerJob } from '../../hooks/useTriggerJob'
import { useModal } from '../../hooks/useModal'
import useRecordVisit from '../../hooks/useRecordVisit'
import './JobDetail.css'
import OccurrenceTable from '../../components/OccurrenceTable'
import AuditInfoCard from '../../components/AuditInfoCard'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import { describeCron, formatDateTimeIntl, formatNumber, formatPercent, formatRelativeIntl } from '../../i18n/format'
import { formatDurationMs } from '../../utils/dateUtils'
import { getNextOccurrences } from '../../utils/cronBuilder'
import { occurrenceDurationMs, statusOf } from '../../utils/occurrenceStatus'
import { useWorkerCoverage } from '../../hooks/useWorkerCoverage'
import { unservedReason } from '../../utils/workerCoverage'
import { UnservedWorkerBanner } from '../../components/UnservedWorkerBadge'
import useDataChanged from '../../hooks/useDataChanged'

const STRIP_SIZE = 60

function JobDetail() {
const { t } = useTranslation('jobs')
const { id } = useParams()
const navigate = useNavigate()
const [job, setJob] = useState(null)
// The command palette lists the jobs opened last.
useRecordVisit(job && { type: 'job', id, name: job.displayName || job.name, subtitle: job.jobType || '', url: `/jobs/${id}` })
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

// The strip of the last runs, fetched on its own so the paged table's filter does not change it.
const [recentRuns, setRecentRuns] = useState([])
const [tab, setTab] = useState('overview')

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

      const [jobResponse, runsResponse] = await Promise.all([
        jobService.getById(id),
        jobService.getOccurrences(id, { rowCount: STRIP_SIZE }).catch(() => null),
      ])
      if (runsResponse) setRecentRuns(runsResponse.data || [])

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

  useDataChanged(() => { loadJobDetails(); loadOccurrences() })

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
    const started = await triggerJob(id, 'Manual trigger by user', false, customData, () => {
      // Back to the newest page, where the run that was just started will actually be.
      if (paginationState.cursorHistory.length === 0) {
        loadOccurrences()
      } else {
        resetPagination()
      }
    })
    if (started) reportToTour('job run started')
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
      className: 'modal-large mv-panel mv-panel--wide',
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

      reportToTour('job deleted')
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

  let scheduleText = job.cronExpression ? job.cronExpression : t('summary.oneTime')
  if (job.cronExpression) {
    try { scheduleText = describeCron(job.cronExpression) } catch { /* the raw expression stays */ }
  } else if (job.executeAt) {
    scheduleText = `${t('summary.oneTime')} · ${formatDate(job.executeAt)}`
  }

  // getNextOccurrences reads the expression in UTC; for another zone only the server's next run is certain.
  const zone = job.timeZoneId || 'UTC'
  const nextRuns = job.isActive && job.cronExpression
    ? (zone === 'UTC' || zone === 'Etc/UTC' ? getNextOccurrences(job.cronExpression, 4) : (job.executeAt ? [new Date(job.executeAt)] : []))
    : []

  const lastRun = recentRuns[0] ?? null
  const nextIsFuture = job.executeAt && new Date(job.executeAt).getTime() > Date.now()
  const maxDuration = recentRuns.reduce((max, run) => Math.max(max, occurrenceDurationMs(run) ?? 0), 0)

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
          className="mv-panel"
          message={
            <div className="trigger-modal-content">
              <p className="trigger-modal-description">
                <Trans t={t} i18nKey="trigger.about" values={{ name: job.displayName || job.name }} components={{ b: <strong /> }} />
              </p>

              <div className="trigger-option">
                <label className="trigger-checkbox-label mv-switch">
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

      <DetailHeader
        backTo="/jobs"
        backLabel={t('detail.back')}
        icon="work"
        tone={isAutoDisabled ? 'bad' : job.isActive ? 'good' : 'idle'}
        title={job.displayName || job.name}
        badges={<>
          <DetailBadge tone={isAutoDisabled ? 'bad' : job.isActive ? 'good' : 'idle'} dot>
            {isAutoDisabled ? t('autoDisable.badge') : job.isActive ? t('common:values.active') : t('common:values.inactive')}
          </DetailBadge>
          <span className="dh-badge is-version" title={t('fields.version')}>v{job.version || 1}</span>
          {job.completedAt && (
            <DetailBadge icon="task_alt" title={t('badges.completedAtTitle', { date: formatDate(job.completedAt) })}>{t('badges.completed')}</DetailBadge>
          )}
          {job.externalJobInfo && (
            <DetailBadge tone="accent" icon="cloud_sync" title={t('badges.externalManagedTitle')}>{t('badges.externalJob')}</DetailBadge>
          )}
          {job.ownerWorkflowId && (
            <DetailBadge tone="accent" icon="account_tree" title={t('inlineTasks:jobs.badgeTitle')}>{t('inlineTasks:jobs.badge')}</DetailBadge>
          )}
        </>}
        description={(job.description || job.externalJobInfo) && <>
          {job.description}
          {job.externalJobInfo && <div className="dh-muted">{t('detail.externalId', { id: job.externalJobInfo.externalJobId })}</div>}
        </>}
        actions={<>
          {/* The job behind an inline workflow step changes with its workflow. */}
          {job.ownerWorkflowId ? (
            <Link to={`/workflows/${job.ownerWorkflowId}/builder`} className="dtl-btn dtl-btn--secondary" title={t('inlineTasks:jobs.editInWorkflowTitle')}>
              <Icon name="account_tree" size={17} /> {t('inlineTasks:jobs.editInWorkflow')}
            </Link>
          ) : (
            <Link to={`/jobs/${id}/edit`} className="dtl-btn dtl-btn--secondary" data-tour="jobs.edit">
              <Icon name="edit" size={17} /> {t('detail.edit')}
            </Link>
          )}
          <button
            onClick={handleTrigger}
            data-tour="jobs.run"
            className="dtl-btn dtl-btn--primary"
            disabled={!job.isActive || triggering || job.externalJobInfo}
            title={job.externalJobInfo ? t('actions.externalNoTrigger') : t('actions.triggerJobNow')}
          >
            <Icon name="play_arrow" size={17} /> {triggering ? t('trigger.triggering') : t('actions.triggerNowButton')}
          </button>
          <button
            onClick={handleDeleteJob}
            data-tour="jobs.delete"
            className="dtl-btn dtl-btn--danger jv-icon-btn"
            disabled={!!job.externalJobInfo || !!job.ownerWorkflowId || deleting}
            title={job.externalJobInfo ? t('actions.externalNoDelete') : t('actions.deleteJob')}
            aria-label={t('actions.deleteJob')}
          >
            {deleting ? <Icon name="progress_activity" size={17} className="dtl-spin" /> : <Icon name="delete" size={17} />}
          </button>
          <AuditInfoCard auditInfo={job.auditInfo} />
        </>}
        facts={[
          { icon: 'dns', label: t('jobView:facts.worker'), value: job.workerId || '—', title: job.workerId || undefined },
          { icon: 'code', label: t('jobView:facts.type'), value: job.jobType || '—', mono: true, title: job.jobType || undefined },
          {
            icon: 'schedule',
            label: t('jobView:facts.schedule'),
            value: scheduleText,
            sub: job.cronExpression && job.timeZoneId ? job.timeZoneId : null,
            title: job.cronExpression || undefined,
          },
          {
            icon: 'event_upcoming',
            label: t('jobView:facts.next'),
            value: job.executeAt && job.isActive
              ? (nextIsFuture ? formatRelativeIntl(job.executeAt) : formatDate(job.executeAt))
              : <span className="dh-muted">{t('jobView:facts.notScheduled')}</span>,
            sub: job.executeAt && job.isActive && nextIsFuture ? formatDate(job.executeAt) : null,
          },
          job.tags && {
            icon: 'sell',
            label: t('jobView:facts.tags'),
            wide: true,
            wrap: true,
            value: <span className="dh-tags">
              {job.tags.split(',').map(tag => tag.trim()).filter(Boolean).map(tag => (
                <Link key={tag} to="/jobs" state={{ filterByTag: tag }} className="dh-tag">{tag}</Link>
              ))}
            </span>,
          },
        ]}
      />

      {!job.isExternal && <UnservedWorkerBanner item={unservedReason(unserved, job.workerId)} />}

      {/* Numbers */}
      <div className="jv-stats">
        <div className={`jv-stat jv-stat--${healthTone}`}>
          <div className="jv-stat-l">{t('summary.successRate')}</div>
          <div className="jv-stat-v">{job.successRate != null ? formatPercent(job.successRate / 100) : '—'}</div>
          <div className="jv-stat-s">{job.totalExecutions > 0 ? t('summary.overRuns', { count: job.totalExecutions }) : t('summary.noRuns')}</div>
        </div>
        <div className="jv-stat">
          <div className="jv-stat-l">{t('summary.averageDuration')}</div>
          <div className="jv-stat-v">{job.avarageDuration != null ? formatDurationMs(job.avarageDuration) : '—'}</div>
          <div className="jv-stat-s">{t('summary.perExecution')}</div>
        </div>
        <div className="jv-stat">
          <div className="jv-stat-l">{t('jobView:stats.lastRun')}</div>
          {lastRun ? (
            <>
              <div className={`jv-stat-v tone-${statusOf(lastRun.status).tone}`}>{statusOf(lastRun.status).label}</div>
              <div className="jv-stat-s">
                <Link to={`/occurrences/${lastRun.id}`}>{formatRelativeIntl(lastRun.startTime || lastRun.createdAt)}</Link>
                {occurrenceDurationMs(lastRun) != null && ` · ${formatDurationMs(occurrenceDurationMs(lastRun))}`}
              </div>
            </>
          ) : (
            <><div className="jv-stat-v">—</div><div className="jv-stat-s">{t('summary.noRuns')}</div></>
          )}
        </div>
        <div className="jv-stat">
          <div className="jv-stat-l">{job.cronExpression ? t('summary.nextRun') : t('summary.scheduledFor')}</div>
          <div className="jv-stat-v jv-stat-v--sm">{job.executeAt && job.isActive ? (nextIsFuture ? formatRelativeIntl(job.executeAt) : formatDate(job.executeAt)) : '—'}</div>
          <div className="jv-stat-s">{job.isActive ? (job.cronExpression ? t('summary.recurring') : t('summary.oneTime')) : t('summary.paused')}</div>
        </div>
        <div className="jv-stat">
          <div className="jv-stat-l">{t('fields.version')}</div>
          <div className="jv-stat-v">v{job.version || 1}</div>
          <div className="jv-stat-s">
            {job.jobVersions?.length > 0
              ? <button type="button" className="jv-link" data-tour="jobs.versions" onClick={handleShowVersionHistory}>{t('versions.count', { count: job.jobVersions.length })}</button>
              : t('jobView:stats.noVersions')}
          </div>
        </div>
      </div>

      {/* The last runs as one strip: failures and gaps show at a glance, a bar opens its run. */}
      <div className="jv-card jv-strip-card">
        <div className="jv-card-h">
          <h3>{t('jobView:strip.title', { count: STRIP_SIZE })}</h3>
          <div className="jv-legend">
            <span><i className="tone-success" />{t('shared:occurrenceStatus.completed')}</span>
            <span><i className="tone-danger" />{t('shared:occurrenceStatus.failed')}</span>
            <span><i className="tone-warning" />{t('shared:occurrenceStatus.timedOut')}</span>
            <span><i className="tone-active" />{t('shared:occurrenceStatus.running')}</span>
            <span><i className="tone-idle" />{t('jobView:strip.other')}</span>
          </div>
        </div>
        <div className="jv-card-b">
          {recentRuns.length === 0 ? (
            <div className="jv-muted">{t('summary.noRuns')}</div>
          ) : (
            <>
              <div className="jv-strip">
                {Array.from({ length: STRIP_SIZE - recentRuns.length }, (_, i) => <span key={`e${i}`} className="jv-bar is-empty" />)}
                {[...recentRuns].reverse().map(run => {
                  const st = statusOf(run.status)
                  const ms = occurrenceDurationMs(run)
                  const h = maxDuration > 0 && ms != null ? Math.max(28, Math.round((ms / maxDuration) * 100)) : 70
                  return (
                    <Link
                      key={run.id}
                      to={`/occurrences/${run.id}`}
                      className={`jv-bar tone-${st.tone}`}
                      style={{ height: `${h}%` }}
                      title={`${st.label} · ${formatDate(run.startTime || run.createdAt)}${ms != null ? ` · ${formatDurationMs(ms)}` : ''}`}
                    />
                  )
                })}
              </div>
              <div className="jv-strip-axis">
                <span>{formatDate(recentRuns[recentRuns.length - 1].startTime || recentRuns[recentRuns.length - 1].createdAt)}</span>
                <span>{t('jobView:strip.now')}</span>
              </div>
            </>
          )}
        </div>
      </div>

      <div className="jv-tabs" role="tablist">
        <button type="button" role="tab" data-tour="jobs.overview" aria-selected={tab === 'overview'} className={tab === 'overview' ? 'on' : ''} onClick={() => setTab('overview')}>
          {t('jobView:tabs.overview')}
        </button>
        <button type="button" role="tab" data-tour="jobs.runs" aria-selected={tab === 'runs'} className={tab === 'runs' ? 'on' : ''} onClick={() => setTab('runs')}>
          {t('jobView:tabs.runs')}
          {job.totalExecutions > 0 && <span className="jv-n">{formatNumber(job.totalExecutions)}</span>}
        </button>
        <span className={`jv-live ${signalRConnected ? 'is-on' : ''}`}>
          <span className="jv-dot" />{signalRConnected ? t('detail.live') : t('detail.reconnecting')}
        </span>
      </div>

      {tab === 'overview' && (
        <div className="jv-grid">
          <div className="jv-col">

            <div className="jv-card">
              <div className="jv-card-h">
                <h3>{t('jobView:cards.jobData')}</h3>
              </div>
              <div className="jv-card-b">
                {job.jobData ? <JsonView data={job.jobData} name="jobData" /> : <div className="jv-muted">{t('jobView:cards.noJobData')}</div>}
              </div>
            </div>

            <div className="jv-card">
              <div className="jv-card-h">
                <h3>{t('jobView:cards.recent')}</h3>
                <button type="button" className="jv-link" onClick={() => setTab('runs')}>{t('jobView:cards.viewAll')} →</button>
              </div>
              {recentRuns.length === 0 ? (
                <div className="jv-card-b jv-muted">{t('summary.noRuns')}</div>
              ) : (
                <table className="jv-table">
                  <thead>
                    <tr>
                      <th>{t('common:fields.status')}</th>
                      <th>{t('jobView:columns.started')}</th>
                      <th>{t('jobView:columns.duration')}</th>
                      <th>{t('filters.worker')}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {recentRuns.slice(0, 6).map(run => {
                      const st = statusOf(run.status)
                      const ms = occurrenceDurationMs(run)
                      return (
                        <tr key={run.id} onClick={() => navigate(`/occurrences/${run.id}`)}>
                          <td><span className={`jv-status tone-${st.tone}`}><Icon name={st.icon} size={14} />{st.label}</span></td>
                          <td>{formatDate(run.startTime || run.createdAt)}</td>
                          <td>{ms != null ? formatDurationMs(ms) : '—'}</td>
                          <td className="jv-mono jv-muted">{run.workerId || '—'}</td>
                        </tr>
                      )
                    })}
                  </tbody>
                </table>
              )}
            </div>
          </div>

          <div className="jv-col">
            <div className="jv-card">
              <div className="jv-card-h">
                <h3>{t('jobView:cards.schedule')}</h3>
                <span className="jv-badge is-accent">{job.cronExpression ? 'cron' : t('summary.oneTime')}</span>
              </div>
              <div className="jv-card-b">
                <div className="jv-cron-human">{scheduleText}</div>
                {job.cronExpression && (
                  <div className="jv-mono jv-muted">
                    {job.cronExpression} · {job.timeZoneId || 'UTC'} ({formatUtcOffset(job.timeZoneId || 'UTC')})
                  </div>
                )}
                {nextRuns.length > 0 && (
                  <>
                    <div className="jv-divider" />
                    <div className="jv-sub">{t('jobView:schedule.nextRuns')}</div>
                    <div className="jv-next">
                      {nextRuns.map((at, i) => (
                        <div key={i}>
                          <span>{formatDateTimeIntl(at, { weekday: 'short', day: 'numeric', month: 'short' })}</span>
                          <b className="jv-mono">{formatDateTimeIntl(at, { timeStyle: 'short' })}</b>
                        </div>
                      ))}
                    </div>
                  </>
                )}
              </div>
            </div>

            <div className="jv-card">
              <div className="jv-card-h"><h3>{t('jobView:cards.reliability')}</h3></div>
              <div className="jv-card-b">
                <dl className="jv-kv">
                  {job.cronExpression && (
                    <>
                      <dt>{t('fields.missedRuns')}</dt>
                      <dd>
                        {missedRunPolicyLabel(job.missedRunPolicy)}
                        {(job.missedRunPolicy === 2 || job.missedRunPolicy === 'RunAll') && ` ${t('detail.upTo', { max: job.maxCatchUpRuns })}`}
                      </dd>
                    </>
                  )}
                  <dt>{t('list.concurrentPolicy')}</dt>
                  <dd>{[t('policy.skip'), t('policy.queue'), t('policy.allow')][job.concurrentExecutionPolicy] ?? '—'}</dd>
                  <dt>{t('fields.priority')}</dt>
                  <dd>{job.priority ?? 0}</dd>
                  <dt>{t('fields.exclusionCalendars')}</dt>
                  <dd>
                    {job.exclusionCalendars?.length
                      ? job.exclusionCalendars.map(c => <Link key={c.id} to="/calendars" className="jv-tag">{c.name}</Link>)
                      : t('common:state.none')}
                  </dd>
                  {job.executionTimeoutSeconds && (<><dt>{t('fields.executionTimeout')}</dt><dd>{t('common:time.seconds', { count: job.executionTimeoutSeconds })}</dd></>)}
                  {job.zombieTimeoutMinutes && (<><dt>{t('fields.zombieTimeout')}</dt><dd>{t('common:time.minutes', { count: job.zombieTimeoutMinutes })}</dd></>)}
                  {job.autoDisableSettings && (
                    <>
                      <dt>{t('autoDisable.sectionTitle')}</dt>
                      <dd>
                        {job.autoDisableSettings.enabled === false
                          ? t('common:values.disabled')
                          : t('jobView:reliability.autoDisable', {
                            threshold: job.autoDisableSettings.threshold || 5,
                            minutes: job.autoDisableSettings.failureWindowMinutes || 60,
                          })}
                        {job.autoDisableSettings.consecutiveFailureCount > 0 && (
                          <span className="jv-warn"> · {t('jobView:reliability.failuresNow', { count: job.autoDisableSettings.consecutiveFailureCount })}</span>
                        )}
                      </dd>
                    </>
                  )}
                </dl>
              </div>
            </div>

            <div className="jv-card">
              <div className="jv-card-h">
                <h3>{t('jobView:cards.worker')}</h3>
                <Link to="/workers" className="jv-link">{t('jobView:cards.allWorkers')} →</Link>
              </div>
              <div className="jv-card-b">
                <dl className="jv-kv">
                  <dt>{t('filters.worker')}</dt>
                  <dd className="jv-mono">{job.workerId || '—'}</dd>
                  <dt>{t('fields.jobType')}</dt>
                  <dd className="jv-mono">{job.jobType || '—'}</dd>
                </dl>
              </div>
            </div>
          </div>
        </div>
      )}

      {tab === 'runs' && (
        <div className="jv-card jv-runs">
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
        </div>
      )}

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

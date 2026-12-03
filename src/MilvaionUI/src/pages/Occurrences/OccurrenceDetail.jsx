import { useState, useEffect, useRef, useCallback, useMemo } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import occurrenceService from '../../services/occurrenceService'
import jobService from '../../services/jobService'
import signalRService from '../../services/signalRService'
import { formatDurationMs, formatRelativeTime, parseApiInstant } from '../../utils/dateUtils'
import Icon from '../../components/Icon'
import JsonView from '../../components/JsonView'
import Modal from '../../components/Modal'
import { SkeletonDetail } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import FailureAnalysis from './FailureAnalysis'
import './OccurrenceDetail.css'
import './OccurrenceView.css'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import { formatDateTimeIntl, formatNumber, formatTimeIntl } from '../../i18n/format'

function OccurrenceDetail() {
const { t } = useTranslation('executions')
const { id } = useParams()
const navigate = useNavigate()
const [occurrence, setOccurrence] = useState(null)
const [logs, setLogs] = useState([])
const [loading, setLoading] = useState(true)
const [error, setError] = useState(null)
const [signalRConnected, setSignalRConnected] = useState(false)
const [deleting, setDeleting] = useState(false)
const logsContainerRef = useRef(null)
// Client-side markers for logs that just streamed in, so they can flash on arrival.
const [flashLogKeys, setFlashLogKeys] = useState(() => new Set())
const flashIdRef = useRef(0)
const [autoScroll, setAutoScroll] = useState(true)
const [showCancelModal, setShowCancelModal] = useState(false)
const [cancelReason, setCancelReason] = useState('')
const [lastRefreshTime, setLastRefreshTime] = useState(null)
const [logLevelFilter, setLogLevelFilter] = useState('all')
const [logSearch, setLogSearch] = useState('')

const { modalProps, showModal } = useModal()

  // Ref to track if initial load has been done
  const initialLoadDoneRef = useRef(false)

  // Helper function to check if status is final (component scope)
  const isFinalStatus = useCallback((status) => {
    // 2: Completed, 3: Failed, 4: Cancelled, 5: Timed Out
    return status === 2 || status === 3 || status === 4 || status === 5 || status === 6
  }, [])

  useEffect(() => {
    if (autoScroll && logsContainerRef.current) {
      logsContainerRef.current.scrollTop = logsContainerRef.current.scrollHeight
    }
  }, [logs, autoScroll])

  // Detect manual scroll to disable auto-scroll
  const handleScroll = useCallback(() => {
    if (logsContainerRef.current) {
      const { scrollTop, scrollHeight, clientHeight } = logsContainerRef.current
      const isAtBottom = Math.abs(scrollHeight - clientHeight - scrollTop) < 50
      setAutoScroll(isAtBottom)
    }
  }, [])

  const loadOccurrenceDetails = useCallback(async () => {
    // Prevent duplicate calls
    if (initialLoadDoneRef.current) {
      return
    }
    initialLoadDoneRef.current = true

    try {
      setLoading(true)
      setError(null)

      const occurrenceResponse = await occurrenceService.getById(id)

      // Backend returns Response with data property
      const occurrenceData = occurrenceResponse.data

      // Guard against null/undefined data
      if (!occurrenceData) {
        setError(translate('executions:detail.notFound'))
        setOccurrence(null)
        return
      }

      setOccurrence(occurrenceData)

      // Update last refresh time
      setLastRefreshTime(new Date())

      // Logs are already in the occurrence data from backend
      if (occurrenceData?.logs && Array.isArray(occurrenceData.logs)) {
        // Sort logs by timestamp (ascending - oldest first)
        const sortedLogs = [...occurrenceData.logs].sort((a, b) => {
          // Support both PascalCase (from C#) and camelCase
          const timeA = new Date(a.timestamp || a.Timestamp  || 0).getTime()
          const timeB = new Date(b.timestamp || b.Timestamp  || 0).getTime()
          return timeA - timeB
        })
        setLogs(sortedLogs)
      } else {
        setLogs([])
      }

      // Check if occurrence has final status on initial load
      if (occurrenceData.status !== undefined && isFinalStatus(occurrenceData.status)) {
        setSignalRConnected(false)
      }
    } catch (err) {
      setError(getApiErrorMessage(err, translate('executions:detail.loadFailed')))
      setOccurrence(null)
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [id, isFinalStatus])

  /*
   * The OccurrenceUpdated event carries only the status and timings. The status history, the result and the
   * exception details live on the occurrence itself, so they are fetched again whenever the status changes.
   * Without this the page kept the history it loaded with ("Queued -> Running") and showed no result until
   * it was reloaded.
   */
  const refreshTimersRef = useRef([])
  const statusRef = useRef(null)

  useEffect(() => {
    if (occurrence?.status !== undefined) statusRef.current = occurrence.status
  }, [occurrence?.status])

  const refreshOccurrence = useCallback(async () => {
    try {
      const response = await occurrenceService.getById(id)
      const fresh = response?.data
      if (!fresh) return

      setOccurrence(prev => (prev ? { ...prev, ...fresh } : fresh))
      setLastRefreshTime(new Date())

      if (Array.isArray(fresh.logs)) {
        const sorted = [...fresh.logs].sort((a, b) => new Date(a.timestamp || a.Timestamp || 0).getTime() - new Date(b.timestamp || b.Timestamp || 0).getTime())
        // Logs streamed over SignalR can be ahead of the database; never replace them with a shorter list.
        setLogs(prev => (sorted.length >= prev.length ? sorted : prev))
      }
    } catch (err) {
      console.error('Failed to refresh occurrence:', err)
    }
  }, [id])

  const scheduleRefresh = useCallback((delays) => {
    for (const delay of delays) refreshTimersRef.current.push(setTimeout(refreshOccurrence, delay))
  }, [refreshOccurrence])

  useEffect(() => () => {
    refreshTimersRef.current.forEach(clearTimeout)
    refreshTimersRef.current = []
  }, [id])

  useEffect(() => {
    // Reset ref when id changes
    initialLoadDoneRef.current = false
    loadOccurrenceDetails()
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id])

  // Ref to track if SignalR has been initialized for this occurrence
  const signalRInitializedRef = useRef(false)
  const occurrenceStatusRef = useRef(null)

  // Update status ref when occurrence changes
  useEffect(() => {
    if (occurrence?.status !== undefined) {
      occurrenceStatusRef.current = occurrence.status
    }
  }, [occurrence?.status])

  useEffect(() => {
    let statusCleanup = null
    let isComponentMounted = true

    // Connect to SignalR and check initial status
    const connectSignalR = async () => {
      // Already initialized for this id
      if (signalRInitializedRef.current) {
        return
      }

      // Wait for occurrence to load (check via ref)
      if (occurrenceStatusRef.current === null) {
        return
      }

      // Don't connect if already in final status
      if (isFinalStatus(occurrenceStatusRef.current)) {
        setSignalRConnected(false)
        return
      }

      signalRInitializedRef.current = true

      // Connect to SignalR
      console.log('🔌 Connecting to SignalR for live updates...')
      await signalRService.connect()

      if (!isComponentMounted) return

      const isConnected = signalRService.isConnected()
      setSignalRConnected(isConnected)

      if (!isConnected) {
        console.warn('⚠️ SignalR connection failed')
        return
      }

      // Subscribe to occurrence updates
      if (id) {
        await signalRService.subscribeToOccurrence(id)
      }

      // Check connection status periodically
      const statusInterval = setInterval(() => {
        if (isComponentMounted) {
          const currentStatus = signalRService.isConnected()
          setSignalRConnected(currentStatus)
        }
      }, 5000)

      statusCleanup = () => {
        clearInterval(statusInterval)
      }
    }

    // Try to connect when occurrence is loaded
    if (occurrence) {
      connectSignalR()
    }

    // Subscribe to occurrence updated event
    const unsubscribeOccurrenceUpdated = signalRService.on('OccurrenceUpdated', (updatedOccurrence) => {
      if (updatedOccurrence && updatedOccurrence.id === id) {

        // Read from a ref: a state updater may run later, after this handler has returned.
        const previousStatus = statusRef.current
        const statusChanged = updatedOccurrence.status !== undefined && previousStatus !== updatedOccurrence.status
        if (updatedOccurrence.status !== undefined) statusRef.current = updatedOccurrence.status

        setOccurrence(prev => prev ? ({ ...prev, ...updatedOccurrence }) : updatedOccurrence)

        // Pick up the status history and, once finished, the result. A final status is fetched twice: the
        // result and the last logs can be written a moment after the status.
        if (updatedOccurrence.status !== undefined && isFinalStatus(updatedOccurrence.status)) {
          scheduleRefresh([300, 2500])
        } else if (statusChanged) {
          scheduleRefresh([300])
        }

        // Update logs if they exist in the update
        if (updatedOccurrence.logs && Array.isArray(updatedOccurrence.logs)) {
          // Sort logs by timestamp (ascending - oldest first)
          const sortedLogs = [...updatedOccurrence.logs].sort((a, b) => {
            // Support both PascalCase (from C#) and camelCase
            const timeA = new Date(a.timestamp || a.Timestamp || a.createdAt || a.CreatedAt || 0).getTime()
            const timeB = new Date(b.timestamp || b.Timestamp || b.createdAt || b.CreatedAt || 0).getTime()
            return timeA - timeB
          })
          setLogs(sortedLogs)
        }

        // If final status reached, disconnect SignalR after delay to receive remaining logs
        if (updatedOccurrence.status !== undefined && isFinalStatus(updatedOccurrence.status)) {
          console.log('✅ Final status reached, waiting 3 seconds for remaining logs before disconnecting SignalR...')

          // Delay disconnect to allow final logs to arrive
          setTimeout(() => {
            console.log('🔌 Disconnecting SignalR after final status delay...')
            setSignalRConnected(false)
            if (statusCleanup) statusCleanup()
            signalRService.unsubscribeFromOccurrence(id).catch(console.error)
          }, 3000) // 3 second delay
        }
      }
    })

    // Subscribe to new log event
    const unsubscribeLogAdded = signalRService.on('OccurrenceLogAdded', (logData) => {
      if (logData && logData.occurrenceId === id) {
        console.log('🔔 OccurrenceLogAdded event:', logData)

        // Tag the incoming log so it can be flagged as "new" and flash on arrival, regardless
        // of where it lands after sorting.
        const flashKey = `rt-${Date.now()}-${flashIdRef.current++}`
        const incoming = { ...logData.log, __flashKey: flashKey }

        setLogs(prev => {
          const newLogs = [...prev, incoming]
          // Sort logs by timestamp (ascending - oldest first)
          return newLogs.sort((a, b) => {
            const timeA = new Date(a.timestamp || a.Timestamp || 0).getTime()
            const timeB = new Date(b.timestamp || b.Timestamp || 0).getTime()
            return timeA - timeB
          })
        })

        setFlashLogKeys(prev => new Set(prev).add(flashKey))
        // Clear the marker once the animation has played, so it does not replay on re-render.
        setTimeout(() => {
          setFlashLogKeys(prev => {
            const next = new Set(prev)
            next.delete(flashKey)
            return next
          })
        }, 1200)
      }
    })

    // Cleanup on unmount
    return () => {
      isComponentMounted = false
      signalRInitializedRef.current = false
      unsubscribeOccurrenceUpdated()
      unsubscribeLogAdded()

      if (statusCleanup) statusCleanup()

      // Unsubscribe from occurrence updates
      if (id) {
        signalRService.unsubscribeFromOccurrence(id).catch(console.error)
      }
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id, isFinalStatus, occurrence?.id])

  const handleCancel = async () => {
    if (deleting) return

    if (occurrence.status === 0) {
      showModal({
        title: t('cancel.cannotTitle'),
        message: t('cancel.queued'),
        confirmText: t('detail.ok')
      })
      return
    }

    if (occurrence.status !== 1) {
      showModal({
        title: t('cancel.cannotTitle'),
        message: t('cancel.onlyRunning'),
        confirmText: t('detail.ok')
      })
      return
    }

    // Show cancel modal with reason input
    setShowCancelModal(true)
    setCancelReason('')
  }

  const handleCancelConfirm = async () => {
    setDeleting(true)
    try {
      await occurrenceService.cancel(id, cancelReason || null)
      setShowCancelModal(false)
      setCancelReason('')
      showModal({
        title: t('cancel.requestedTitle'),
        message: t('cancel.requested'),
        confirmText: t('detail.ok'),
        onConfirm: () => {
          initialLoadDoneRef.current = false
          loadOccurrenceDetails()
        }
      })
    } catch (err) {
      console.error('Cancel error:', err)
      const errorMessage = err.response?.data?.message || t('cancel.failed')
      showModal({
        title: t('cancel.failedTitle'),
        message: errorMessage,
        confirmText: t('detail.ok')
      })
    } finally {
      setDeleting(false)
    }
  }

  const handleCancelModalClose = () => {
    setShowCancelModal(false)
    setCancelReason('')
  }

  const handleDelete = async () => {
    if (deleting) return

    const currentStatus = statusInfo(occurrence.status).label

    if (occurrence.status === 0) {
      showModal({
        title: t('delete.cannotTitle'),
        message: t('delete.queued'),
        confirmText: t('detail.ok')
      })
      return
    }

    if (occurrence.status === 1) {
      showModal({
        title: t('delete.cannotTitle'),
        message: t('delete.running'),
        confirmText: t('detail.ok')
      })
      return
    }

    showModal({
      title: t('delete.title'),
      message: t('delete.confirm', { status: currentStatus }),
      confirmText: t('delete.yes'),
      cancelText: t('common:values.no'),
      showCancel: true,
      onConfirm: async () => {
        setDeleting(true)
        try {
          const response = await occurrenceService.delete(id)

          if (response?.isSuccess === false) {
            const errorMessage = response.messages?.[0]?.message || t('delete.failed')
            showModal({
              title: t('delete.failedTitle'),
              message: errorMessage,
              confirmText: t('detail.ok')
            })
            return
          }

          showModal({
            title: t('delete.successTitle'),
            message: t('delete.success'),
            confirmText: t('detail.ok'),
            onConfirm: () => {
              if (occurrence.jobId) {
                navigate(`/jobs/${occurrence.jobId}`)
              } else {
                navigate('/executions')
              }
            }
          })
        } catch (err) {
          console.error('Delete error:', err)
          const errorMessage = err.response?.data?.message || t('delete.failed')
          showModal({
            title: t('delete.failedTitle'),
            message: errorMessage,
            confirmText: t('detail.ok')
          })
        } finally {
          setDeleting(false)
        }
      }
    })
  }

  // Seviye başına kayıt sayısı. Filtre düğmelerinde gösteriliyor ve sıfır olan
  // seviyenin düğmesi hiç çizilmiyor - tıklanınca boş liste veren bir filtre,
  // filtrenin bozuk olduğunu düşündürüyor.
  const logCounts = useMemo(() => {
    const counts = {}

    for (const log of logs) {
      const level = (log.level || 'information').toLowerCase()

      // Backend bazı yerlerde 'Info', bazı yerlerde 'Information' yazıyor.
      const key = level === 'info' ? 'information' : level

      counts[key] = (counts[key] ?? 0) + 1
    }

    return counts
  }, [logs])

  const visibleLogs = useMemo(() => {
    const search = logSearch.trim().toLowerCase()

    return logs.filter(log => {
      if (logLevelFilter !== 'all') {
        const level = (log.level || 'information').toLowerCase()
        const key = level === 'info' ? 'information' : level

        if (key !== logLevelFilter) return false
      }

      if (search && !(log.message || '').toLowerCase().includes(search)) return false

      return true
    })
  }, [logs, logLevelFilter, logSearch])

  // Everything the page derives from the occurrence: the lifecycle steps, the numbers in the summary and the
  // shape of the result. Recomputed when a live update arrives.
  const view = useMemo(() => {
    if (!occurrence) return null

    const toMs = (value) => {
      const date = parseApiInstant(value)
      return date ? date.getTime() : null
    }

    const createdMs = toMs(occurrence.createdAt)
    const changes = [...(occurrence.statusChangeLogs || [])]
      .map(change => ({ ...change, at: toMs(change.timestamp) }))
      .sort((a, b) => (a.at ?? 0) - (b.at ?? 0))

    // The history records transitions; the first state (Queued) is when the occurrence was created.
    const steps = [{ status: changes[0]?.from ?? 0, at: createdMs }]
    for (const change of changes) steps.push({ status: change.to, at: change.at })

    const current = occurrence.status
    if (steps[steps.length - 1].status !== current) steps.push({ status: current, at: null })

    const attempts = Math.max(1, steps.filter(step => step.status === 1).length)
    const startedMs = toMs(occurrence.startTime)
    const endedMs = toMs(occurrence.endTime)
    const final = isFinalStatus(current)

    let result = null
    let resultText = null
    if (occurrence.result) {
      try {
        result = typeof occurrence.result === 'string' ? JSON.parse(occurrence.result) : occurrence.result
      } catch {
        resultText = String(occurrence.result)
      }
    }

    const pick = (obj, key) => (obj && typeof obj === 'object' ? obj[key] ?? obj[key.charAt(0).toUpperCase() + key.slice(1)] : undefined)
    const ai = result && pick(result, 'model') !== undefined && pick(result, 'outputTokens') !== undefined
      ? {
          model: pick(result, 'model'),
          provider: pick(result, 'provider'),
          configName: pick(result, 'configName'),
          stopReason: pick(result, 'stopReason'),
          inputTokens: pick(result, 'inputTokens'),
          outputTokens: pick(result, 'outputTokens'),
          durationMs: pick(result, 'durationMs')
        }
      : null
    const text = typeof pick(result, 'text') === 'string' ? pick(result, 'text') : resultText

    return { steps, attempts, startedMs, endedMs, createdMs, final, result, text, ai }
  }, [occurrence, isFinalStatus])

  // Ticks once a second while the run is in progress, so durations count up live.
  const [nowMs, setNowMs] = useState(() => Date.now())
  useEffect(() => {
    if (!occurrence || isFinalStatus(occurrence.status)) return
    const timer = setInterval(() => setNowMs(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [occurrence, isFinalStatus])

  // The last runs of the same job, for the side panel and the average duration.
  const [recentRuns, setRecentRuns] = useState([])
  const jobIdForRuns = occurrence?.jobId
  const finishedForRuns = occurrence ? isFinalStatus(occurrence.status) : false
  useEffect(() => {
    if (!jobIdForRuns) return
    let cancelled = false
    occurrenceService.getByJobId(jobIdForRuns, { rowCount: 6 })
      .then(response => {
        if (!cancelled) setRecentRuns(response?.data?.data || response?.data || [])
      })
      .catch(() => {})
    return () => { cancelled = true }
  }, [jobIdForRuns, finishedForRuns])

  const [activeTab, setActiveTab] = useState(null)
  const [resultMode, setResultMode] = useState('json')
  const [relativeTime, setRelativeTime] = useState(true)
  const [copiedKey, setCopiedKey] = useState(null)
  const [rerunning, setRerunning] = useState(false)

  const copy = async (key, text) => {
    try {
      await copyText(text)
      setCopiedKey(key)
      setTimeout(() => setCopiedKey(null), 1500)
    } catch (err) {
      console.error('Copy failed:', err)
    }
  }

  const handleRunAgain = () => {
    if (!occurrence?.jobId || rerunning) return

    showModal({
      title: t('runAgain.title'),
      message: t('runAgain.message', { name: occurrence.jobDisplayName || occurrence.jobName }),
      confirmText: t('runAgain.confirm'),
      cancelText: t('common:actions.cancel'),
      showCancel: true,
      onConfirm: async () => {
        setRerunning(true)
        try {
          const response = await jobService.trigger(occurrence.jobId, 'Run again from execution page')
          const newId = typeof response?.data === 'string' ? response.data : response?.data?.occurrenceId
          if (response?.isSuccess === false || !newId) {
            showModal({ title: t('runAgain.failedTitle'), message: response?.messages?.[0]?.message || t('runAgain.failed'), confirmText: t('detail.ok') })
            return
          }
          navigate(`/occurrences/${newId}`)
        } catch (err) {
          showModal({ title: t('runAgain.failedTitle'), message: getApiErrorMessage(err, t('runAgain.failed')), confirmText: t('detail.ok') })
        } finally {
          setRerunning(false)
        }
      }
    })
  }

  const downloadResult = () => {
    if (!occurrence?.result) return
    const pretty = view?.result ? JSON.stringify(view.result, null, 2) : String(occurrence.result)
    const blob = new Blob([pretty], { type: view?.result ? 'application/json' : 'text/plain' })
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = `result-${occurrence.id}.${view?.result ? 'json' : 'txt'}`
    link.click()
    URL.revokeObjectURL(url)
  }

  if (loading) return <SkeletonDetail />
  if (error) return <div className="error">{error}</div>
  if (!occurrence || !view) return <div className="error">{t('detail.notFound')}</div>

  const status = statusInfo(occurrence.status)
  const running = occurrence.status === 1
  const queued = occurrence.status === 0
  const final = view.final

  const durationMs = occurrence.durationMs ?? (view.startedMs ? (view.endedMs ?? nowMs) - view.startedMs : null)
  const queueWaitMs = view.startedMs && view.createdMs ? Math.max(0, view.startedMs - view.createdMs) : (queued && view.createdMs ? nowMs - view.createdMs : null)

  const finishedRuns = recentRuns.filter(run => run.id !== occurrence.id && run.status === 2 && run.durationMs)
  const averageMs = finishedRuns.length > 0 ? finishedRuns.reduce((sum, run) => sum + run.durationMs, 0) / finishedRuns.length : null

  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone?.split('/').pop()?.replace(/_/g, ' ')

  const subtitle = queued
    ? t('detail.waitingForWorker')
    : running
      ? (occurrence.workerId ? t('detail.runningOn', { worker: occurrence.workerId }) : t('detail.runningOnAny'))
      : view.endedMs
        ? (view.attempts === 1
          ? t('detail.finishedFirstAttempt', { time: formatRelativeTime(new Date(view.endedMs)) })
          : t('detail.finishedAttempt', { time: formatRelativeTime(new Date(view.endedMs)), attempt: view.attempts }))
        : status.label

  const tabs = [
    { key: 'result', icon: 'output', label: t('detail.tabs.result'), available: !!occurrence.result },
    { key: 'exception', icon: 'bug_report', label: t('detail.tabs.exception'), available: !!occurrence.exception }
  ]
  const shownTab = activeTab && tabs.find(tab => tab.key === activeTab && tab.available)
    ? activeTab
    : (occurrence.exception && !occurrence.result ? 'exception' : occurrence.result ? 'result' : occurrence.exception ? 'exception' : 'result')

  const firstLogMs = view.createdMs ?? (logs[0] ? parseApiInstant(logs[0].timestamp)?.getTime() : null)
  const liveState = signalRConnected ? 'live' : final ? 'ended' : 'reconnecting'

  return (
    <div className="page ox">
      <Modal {...modalProps} />

      {showCancelModal && (
        <Modal
          isOpen={true}
          onClose={handleCancelModalClose}
          title={t('cancel.modalTitle')}
          message={
            <div className="cancel-modal-content">
              <p>{t('cancel.confirm')}</p>
              <p className="cancel-warning">{t('cancel.warning')}</p>
              <div className="form-group" style={{ marginTop: '1rem' }}>
                <label htmlFor="cancelReason">{t('cancel.reason')}</label>
                <textarea
                  id="cancelReason"
                  value={cancelReason}
                  onChange={(e) => setCancelReason(e.target.value)}
                  placeholder={t('cancel.reasonPlaceholder')}
                  rows={3}
                  style={{ width: '100%', marginTop: '0.5rem' }}
                />
              </div>
            </div>
          }
          confirmText={deleting ? t('cancel.cancelling') : t('cancel.yes')}
          cancelText={t('cancel.keepRunning')}
          showCancel={true}
          onConfirm={handleCancelConfirm}
          onCancel={handleCancelModalClose}
          type="confirm"
        />
      )}

      <nav className="ox-crumbs" aria-label={t('detail.breadcrumb')}>
        <Link to="/executions">{t('detail.crumb')}</Link>
        <Icon name="chevron_right" size={15} />
        {occurrence.jobId ? <Link to={`/jobs/${occurrence.jobId}`}>{occurrence.jobDisplayName || occurrence.jobName}</Link> : <span>{occurrence.jobName}</span>}
        <Icon name="chevron_right" size={15} />
        <span className="ox-mono">{String(occurrence.id).slice(-8)}</span>
      </nav>

      <header className="ox-head">
        <Link to={occurrence.jobId ? `/jobs/${occurrence.jobId}` : '/executions'} className="ox-back" title={t('detail.backToJob')}>
          <Icon name="arrow_back" size={20} />
        </Link>
        <h1 className="ox-title">
          <Icon name="play_circle" size={24} filled />
          <span>{occurrence.jobDisplayName || occurrence.jobName || t('detail.fallbackTitle')}</span>
        </h1>
        <span className="ox-chip ox-mono">{occurrence.jobName}{occurrence.workerId ? ` · ${occurrence.workerId}` : ''}</span>
        <div className="ox-spacer" />

        <span className={`ox-live is-${liveState}`} title={lastRefreshTime ? t('detail.updatedAt', { time: formatTimeIntl(lastRefreshTime) }) : undefined}>
          <span className="ox-live-dot" />
          {liveState === 'live' ? t('detail.live') : liveState === 'ended' ? t('detail.ended') : t('detail.reconnecting')}
        </span>

        {(queued || running) && (
          <button type="button" className="ox-btn ox-btn--warn" onClick={handleCancel} disabled={deleting || !!occurrence.externalJobId}
            title={occurrence.externalJobId ? t('cancel.externalTitle') : t('cancel.buttonTitle')}>
            <Icon name="cancel" size={18} />{deleting ? t('cancel.cancelling') : t('common:actions.cancel')}
          </button>
        )}
        {final && occurrence.jobId && !occurrence.externalJobId && (
          <button type="button" className="ox-btn" onClick={handleRunAgain} disabled={rerunning}>
            <Icon name="replay" size={18} />{rerunning ? t('runAgain.starting') : t('runAgain.button')}
          </button>
        )}
        {occurrence.jobId && (
          <Link to={`/jobs/${occurrence.jobId}`} className="ox-btn">
            <Icon name="open_in_new" size={18} />{t('detail.openJob')}
          </Link>
        )}
        {final && (
          <button type="button" className="ox-btn ox-btn--danger ox-btn--icon" onClick={handleDelete} disabled={deleting} title={t('delete.buttonTitle')} aria-label={t('delete.buttonTitle')}>
            <Icon name="delete" size={18} />
          </button>
        )}
      </header>

      <section className={`ox-hero tone-${status.tone}`}>
        <div className="ox-hero-top">
          <div className="ox-status">
            <div className="ox-status-icon"><Icon name={status.icon} size={26} filled={final} /></div>
            <div>
              <div className="ox-status-name">{status.label}</div>
              <div className="ox-status-sub">{subtitle}</div>
            </div>
          </div>

          <div className="ox-kpis">
            <div className="ox-kpi">
              <div className="ox-kpi-label">{t('common:fields.duration')}</div>
              <div className={`ox-kpi-value tone-text-${status.tone}`}>{durationMs != null ? formatDurationMs(durationMs) : '—'}</div>
              <div className="ox-kpi-hint">{averageMs ? t('kpi.average', { duration: formatDurationMs(averageMs), count: finishedRuns.length }) : running ? t('kpi.counting') : ' '}</div>
            </div>
            <div className="ox-kpi">
              <div className="ox-kpi-label">{t('kpi.waited')}</div>
              <div className="ox-kpi-value">{queueWaitMs != null ? formatDurationMs(queueWaitMs) : '—'}</div>
              <div className="ox-kpi-hint">{queued ? t('kpi.stillWaiting') : queueWaitMs != null && queueWaitMs < 2000 ? t('kpi.pickedUp') : ' '}</div>
            </div>
            <div className="ox-kpi">
              <div className="ox-kpi-label">{t('kpi.attempt')}</div>
              <div className="ox-kpi-value">{view.attempts}</div>
              <div className="ox-kpi-hint">{view.attempts > 1 ? t('kpi.retries', { count: view.attempts - 1 }) : t('kpi.noRetries')}</div>
            </div>
            <div className="ox-kpi">
              <div className="ox-kpi-label">{t('common:fields.startedAt')}</div>
              <div className="ox-kpi-value ox-kpi-value--time">{view.startedMs ? formatClock(view.startedMs) : '—'}</div>
              <div className="ox-kpi-hint">{view.startedMs ? `${formatDay(view.startedMs)}${zone ? ` · ${zone}` : ''}` : ' '}</div>
            </div>
            <div className="ox-kpi">
              <div className="ox-kpi-label">{t('kpi.finished')}</div>
              <div className="ox-kpi-value ox-kpi-value--time">{view.endedMs ? formatClock(view.endedMs) : '—'}</div>
              <div className="ox-kpi-hint">{view.endedMs ? `${formatDay(view.endedMs)}${zone ? ` · ${zone}` : ''}` : ' '}</div>
            </div>
          </div>
        </div>

        {/* The status history, as a timeline. It updates live and is the only place the history is shown. */}
        <ol className="ox-life" style={{ '--steps': view.steps.length }}>
          {view.steps.map((step, index) => {
            const info = statusInfo(step.status)
            const next = view.steps[index + 1]
            const last = index === view.steps.length - 1
            const pending = step.at == null
            const gapMs = next ? ((next.at ?? nowMs) - (step.at ?? nowMs)) : null
            const isCurrent = last && !final

            return (
              <li key={`${step.status}-${index}`} className={`ox-step tone-${info.tone}${pending ? ' is-pending' : ''}${isCurrent ? ' is-current' : ''}`}>
                {!last && (
                  <div className="ox-step-line">
                    <span className={next?.at == null ? 'is-active' : ''} />
                    {gapMs != null && gapMs >= 0 && <em className={step.status === 1 ? 'is-run' : ''}>{formatDurationMs(gapMs)}</em>}
                  </div>
                )}
                <div className="ox-step-dot"><Icon name={info.icon} size={15} filled={last && final} /></div>
                <div className="ox-step-name">{info.label}</div>
                <div className="ox-step-time">
                  {step.at ? formatClock(step.at, true) : t('detail.now')}
                  {step.status === 1 && occurrence.workerId ? ` · ${occurrence.workerId}` : ''}
                </div>
              </li>
            )
          })}
        </ol>
      </section>

      <div className="ox-grid">
        <div className="ox-col">
          <section className="ox-card">
            <div className="ox-card-head">
              <div className="ox-tabs" role="tablist">
                {tabs.map(tab => (
                  <button
                    key={tab.key}
                    type="button"
                    role="tab"
                    aria-selected={shownTab === tab.key}
                    className={`ox-tab${shownTab === tab.key ? ' is-active' : ''}${tab.key === 'exception' && tab.available ? ' is-error' : ''}`}
                    onClick={() => setActiveTab(tab.key)}
                    disabled={!tab.available}
                  >
                    <Icon name={tab.icon} size={17} />{tab.label}
                    {!tab.available && <span className="ox-badge">—</span>}
                  </button>
                ))}
              </div>
              <div className="ox-spacer" />
              {shownTab === 'result' && occurrence.result && (
                <>
                  {view.result && view.text && (
                    <div className="ox-seg">
                      <button type="button" className={resultMode === 'text' ? 'is-active' : ''} onClick={() => setResultMode('text')}><Icon name="text_fields" size={15} />{t('detail.text')}</button>
                      <button type="button" className={resultMode === 'json' ? 'is-active' : ''} onClick={() => setResultMode('json')}><Icon name="data_object" size={15} />JSON</button>
                    </div>
                  )}
                  <button type="button" className="ox-tool" onClick={downloadResult} title={t('detail.downloadResult')}><Icon name="download" size={16} /></button>
                </>
              )}
              {shownTab === 'exception' && occurrence.exception && (
                <button type="button" className="ox-tool" onClick={() => copy('exception', occurrence.exception)}>
                  <Icon name={copiedKey === 'exception' ? 'check' : 'content_copy'} size={15} />{copiedKey === 'exception' ? t('common:actions.copied') : t('common:actions.copy')}
                </button>
              )}
            </div>

            {shownTab === 'result' && (
              occurrence.result ? (
                <div className="ox-result">
                  {view.ai && (
                    <>
                      <div className="ox-chips">
                        <span className="ox-pill is-accent"><Icon name="smart_toy" size={14} /><b>{view.ai.model}</b>{view.ai.provider ? ` · ${view.ai.provider}` : ''}</span>
                        {view.ai.configName && <span className="ox-pill"><Trans t={t} i18nKey="ai.config" values={{ name: view.ai.configName }} components={{ b: <b /> }} /></span>}
                        {view.ai.stopReason && <span className={`ox-pill${view.ai.stopReason === 'max_tokens' ? ' is-warn' : ''}`}><Trans t={t} i18nKey="ai.stop" values={{ reason: view.ai.stopReason }} components={{ b: <b /> }} /></span>}
                        {view.ai.durationMs != null && <span className="ox-pill"><Trans t={t} i18nKey="ai.call" values={{ duration: formatDurationMs(view.ai.durationMs) }} components={{ b: <b /> }} /></span>}
                      </div>
                      {(view.ai.inputTokens != null || view.ai.outputTokens != null) && (
                        <div className="ox-tokens">
                          <div className="ox-tokbar">
                            <span style={{ flexGrow: Math.max(1, view.ai.inputTokens || 0) }} />
                            <span style={{ flexGrow: Math.max(1, view.ai.outputTokens || 0) }} />
                          </div>
                          <div className="ox-tokleg">
                            <span>{t('ai.inputTokens', { value: formatNumber(view.ai.inputTokens ?? 0) })}</span>
                            <span>{t('ai.outputTokens', { value: formatNumber(view.ai.outputTokens ?? 0) })}</span>
                          </div>
                        </div>
                      )}
                      {view.ai.stopReason === 'max_tokens' && (
                        <div className="ox-warnbox">
                          <Icon name="warning" size={18} filled />
                          <div><Trans t={t} i18nKey="ai.cutOff" components={{ b: <b />, code: <code /> }} /></div>
                        </div>
                      )}
                    </>
                  )}

                  {resultMode === 'text' && view.text ? (
                    <div className="ox-text">{view.text}</div>
                  ) : view.result ? (
                    <JsonView data={view.result} name="result" maxHeight={520} />
                  ) : (
                    <div className="ox-text">{view.text}</div>
                  )}
                </div>
              ) : (
                <div className="ox-empty">
                  <Icon name={final ? 'inbox' : 'hourglass_top'} size={28} />
                  <span>{final ? t('detail.noResult') : t('detail.resultPending')}</span>
                </div>
              )
            )}

            {shownTab === 'exception' && occurrence.exception && (
              <pre className="ox-exception">{occurrence.exception}</pre>
            )}
          </section>

          {(occurrence.status === 3 || occurrence.status === 5 || occurrence.status === 6) && (
            <FailureAnalysis key={occurrence.id} occurrenceId={occurrence.id} />
          )}

          <section className="ox-card">
            <div className="ox-card-head">
              <div className="ox-card-title"><Icon name="receipt_long" size={19} />{t('logs.title')} <span className="ox-count">{logs.length}</span></div>
              <div className="ox-spacer" />
              <button type="button" className={`ox-tool${relativeTime ? ' is-on' : ''}`} onClick={() => setRelativeTime(v => !v)} title={t('logs.relativeTitle')}>
                <Icon name="schedule" size={15} />{t('logs.relative')}
              </button>
              <button type="button" className={`ox-tool${autoScroll ? ' is-on' : ''}`} onClick={() => setAutoScroll(v => !v)} title={t('logs.followTitle')}>
                <Icon name="vertical_align_bottom" size={15} />{t('logs.follow')}
              </button>
            </div>

            {logs.length > 0 && (
              <div className="ox-log-tools">
                <button type="button" className={`ox-lvl${logLevelFilter === 'all' ? ' is-on' : ''}`} onClick={() => setLogLevelFilter('all')}>
                  {t('logs.all', { total: logs.length })}
                </button>
                {['error', 'warning', 'information', 'debug'].map(level => {
                  const count = logCounts[level] ?? 0
                  if (count === 0) return null
                  return (
                    <button key={level} type="button" className={`ox-lvl lvl-${level}${logLevelFilter === level ? ' is-on' : ''}`} onClick={() => setLogLevelFilter(level)}>
                      {t(`logs.levels.${level}`, { total: count })}
                    </button>
                  )
                })}
                <div className="ox-search">
                  <Icon name="search" size={16} />
                  <input type="text" value={logSearch} onChange={e => setLogSearch(e.target.value)} placeholder={t('logs.filterPlaceholder')} aria-label={t('logs.filterLabel')} />
                  {logSearch && (
                    <button type="button" onClick={() => setLogSearch('')} aria-label={t('logs.clearFilter')}><Icon name="close" size={14} /></button>
                  )}
                </div>
              </div>
            )}

            {logs.length === 0 ? (
              <div className="ox-empty"><Icon name="receipt_long" size={28} /><span>{final ? t('logs.none') : t('logs.pending')}</span></div>
            ) : visibleLogs.length === 0 ? (
              <p className="ox-empty">
                {t('logs.noMatch')}{' '}
                <button type="button" className="ox-linkbtn" onClick={() => { setLogLevelFilter('all'); setLogSearch('') }}>{t('logs.clearIt')}</button>
              </p>
            ) : (
              <div className="ox-logs" onScroll={handleScroll} ref={logsContainerRef}>
                {visibleLogs.map((log, index) => {
                  const level = (log.level || 'information').toLowerCase()
                  const key = level === 'info' ? 'information' : level
                  const at = parseApiInstant(log.timestamp || log.createdAt)
                  const isNew = log.__flashKey && flashLogKeys.has(log.__flashKey)
                  const rel = at && firstLogMs ? `+${formatDurationMs(Math.max(0, at.getTime() - firstLogMs))}` : null
                  const success = key === 'information' && /completed|received|succeeded|success/i.test(log.message || '')

                  return (
                    <div key={log.__flashKey || `${log.timestamp || 0}-${index}`} className={`ox-log lvl-${key}${success ? ' is-success' : ''}${isNew ? ' is-new' : ''}`}>
                      <div className="ox-log-time">
                        {relativeTime && rel ? <><b>{rel}</b>{at ? formatClock(at.getTime()) : ''}</> : <b>{at ? formatClock(at.getTime(), true) : '—'}</b>}
                      </div>
                      <div className="ox-log-icon">
                        <Icon name={LOG_ICON[success ? 'success' : key] || 'info'} size={17} filled={key !== 'information' || success} />
                      </div>
                      <div className="ox-log-body">
                        <div className="ox-log-msg">{log.message || t('logs.noMessage')}</div>
                        {log.data && (typeof log.data === 'object' || typeof log.data === 'string') && (
                          <JsonView data={log.data} name="log data" maxHeight={260} collapsible />
                        )}
                      </div>
                    </div>
                  )
                })}
              </div>
            )}

            <div className="ox-log-foot">
              {final
                ? <><Icon name="done_all" size={15} className="tone-text-success" />{t('logs.finished', { count: logs.length })}</>
                : signalRConnected
                  ? <><span className="ox-live-dot" />{t('logs.streaming')}</>
                  : <><Icon name="sync_problem" size={15} />{t('logs.waitingConnection')}</>}
            </div>
          </section>
        </div>

        <aside className="ox-col">
          <section className="ox-card">
            <div className="ox-card-head"><div className="ox-card-title"><Icon name="info" size={19} />{t('common:fields.details')}</div></div>
            <dl className="ox-dl">
              <div className="ox-row">
                <dt><Icon name="settings_suggest" size={16} />{t('fields.job')}</dt>
                <dd>{occurrence.jobId ? <Link to={`/jobs/${occurrence.jobId}`}>{occurrence.jobDisplayName || occurrence.jobName} <Icon name="arrow_forward" size={13} /></Link> : '—'}</dd>
              </div>
              <div className="ox-row">
                <dt><Icon name="memory" size={16} />{t('fields.worker')}</dt>
                <dd>{occurrence.workerId || '—'}</dd>
              </div>
              <div className="ox-row">
                <dt><Icon name="history_edu" size={16} />{t('fields.jobVersion')}</dt>
                <dd><span className="ox-ver">v{occurrence.jobVersion || 1}</span></dd>
              </div>
              <div className="ox-row">
                <dt><Icon name="fingerprint" size={16} />{t('fields.executionId')}</dt>
                <dd className="ox-mono">
                  <span title={occurrence.id}>{shortId(occurrence.id)}</span>
                  <button type="button" className="ox-copy" onClick={() => copy('id', occurrence.id)} title={t('fields.copyExecutionId')}><Icon name={copiedKey === 'id' ? 'check' : 'content_copy'} size={15} /></button>
                </dd>
              </div>
              {occurrence.correlationId && (
                <div className="ox-row">
                  <dt><Icon name="link" size={16} />{t('fields.correlationId')}</dt>
                  <dd className="ox-mono">
                    <span title={occurrence.correlationId}>{occurrence.correlationId === occurrence.id ? t('fields.sameAsExecution') : shortId(occurrence.correlationId)}</span>
                    <button type="button" className="ox-copy" onClick={() => copy('corr', occurrence.correlationId)} title={t('fields.copyCorrelationId')}><Icon name={copiedKey === 'corr' ? 'check' : 'content_copy'} size={15} /></button>
                  </dd>
                </div>
              )}
              {occurrence.externalJobId && (
                <div className="ox-row">
                  <dt><Icon name="cloud_sync" size={16} />{t('fields.externalId')}</dt>
                  <dd className="ox-mono">{occurrence.externalJobId}</dd>
                </div>
              )}
              <div className="ox-row">
                <dt><Icon name="add_circle" size={16} />{t('common:fields.created')}</dt>
                <dd>{view.createdMs ? `${formatDay(view.createdMs)} ${formatClock(view.createdMs)}` : '—'}</dd>
              </div>
              {occurrence.lastHeartbeat && !final && (
                <div className="ox-row">
                  <dt><Icon name="monitor_heart" size={16} />{t('fields.lastHeartbeat')}</dt>
                  <dd>{formatRelativeTime(parseApiInstant(occurrence.lastHeartbeat))}</dd>
                </div>
              )}
            </dl>
          </section>

          {recentRuns.length > 0 && (
            <section className="ox-card">
              <div className="ox-card-head"><div className="ox-card-title"><Icon name="timeline" size={19} />{t('detail.recentRuns')}</div></div>
              <div className="ox-runs">
                {recentRuns.slice(0, 6).map(run => {
                  const info = STATUS[run.status] ? statusInfo(run.status) : { tone: 'idle', label: '' }
                  const created = parseApiInstant(run.createdAt)
                  const isThis = run.id === occurrence.id
                  return (
                    <Link key={run.id} to={`/occurrences/${run.id}`} className={`ox-run${isThis ? ' is-current' : ''}`}>
                      <span className={`ox-run-dot tone-bg-${info.tone}`} title={info.label} />
                      <span className="ox-run-when">{created ? `${formatDay(created.getTime())} ${formatClock(created.getTime())}` : '—'}{isThis ? ` · ${t('detail.thisRun')}` : ''}</span>
                      <span className="ox-run-dur">{run.durationMs != null ? formatDurationMs(run.durationMs) : info.label}</span>
                      <Icon name="chevron_right" size={16} />
                    </Link>
                  )
                })}
              </div>
            </section>
          )}
        </aside>
      </div>
    </div>
  )
}

const STATUS = {
  0: { icon: 'schedule', labelKey: 'executions:status.queued', tone: 'queued' },
  1: { icon: 'sync', labelKey: 'executions:status.running', tone: 'running' },
  2: { icon: 'check_circle', labelKey: 'executions:status.completed', tone: 'success' },
  3: { icon: 'cancel', labelKey: 'executions:status.failed', tone: 'danger' },
  4: { icon: 'block', labelKey: 'executions:status.cancelled', tone: 'idle' },
  5: { icon: 'timer_off', labelKey: 'executions:status.timedOut', tone: 'warning' },
  6: { icon: 'help', labelKey: 'executions:status.unknown', tone: 'idle' },
  7: { icon: 'skip_next', labelKey: 'executions:status.skipped', tone: 'idle' }
}

/** The status with its label in the current language; an unknown code gets a generic label. */
function statusInfo(code) {
  const info = STATUS[code]
  return info
    ? { ...info, label: translate(info.labelKey) }
    : { icon: 'help', label: translate('executions:status.code', { code }), tone: 'idle' }
}

const LOG_ICON = { error: 'error', warning: 'warning', information: 'info', debug: 'bug_report', success: 'check_circle' }

const pad2 = (n) => String(n).padStart(2, '0')

function formatClock(ms, withMillis = false) {
  const d = new Date(ms)
  const base = `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`
  return withMillis ? `${base}.${String(d.getMilliseconds()).padStart(3, '0')}` : base
}

function formatDay(ms) {
  const d = new Date(ms)
  const today = new Date()
  const yesterday = new Date(today.getFullYear(), today.getMonth(), today.getDate() - 1)
  if (d.toDateString() === today.toDateString()) return translate('executions:detail.today')
  if (d.toDateString() === yesterday.toDateString()) return translate('executions:detail.yesterday')
  return formatDateTimeIntl(d, { month: 'short', day: 'numeric', year: d.getFullYear() === today.getFullYear() ? undefined : 'numeric' })
}

function shortId(value) {
  const text = String(value || '')
  return text.length > 16 ? `${text.slice(0, 8)}…${text.slice(-6)}` : text
}

// navigator.clipboard needs a secure origin; the dashboard often runs over plain HTTP on a local network.
async function copyText(text) {
  if (navigator.clipboard?.writeText) {
    await navigator.clipboard.writeText(text)
    return
  }
  const field = document.createElement('textarea')
  field.value = text
  field.setAttribute('readonly', '')
  field.style.position = 'fixed'
  field.style.opacity = '0'
  document.body.appendChild(field)
  field.select()
  document.execCommand('copy')
  document.body.removeChild(field)
}

export default OccurrenceDetail

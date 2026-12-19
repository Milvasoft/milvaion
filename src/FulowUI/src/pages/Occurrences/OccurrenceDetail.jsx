import { Fragment, useState, useEffect, useRef, useCallback, useMemo } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import occurrenceService from '../../services/occurrenceService'
import jobService from '../../services/jobService'
import signalRService from '../../services/signalRService'
import { formatDurationMs, formatRelativeTime, parseApiInstant } from '../../utils/dateUtils'
import { statusOf, occurrenceDurationMs } from '../../utils/occurrenceStatus'
import Icon from '../../components/Icon'
import DetailHeader from '../../components/DetailHeader'
import JsonView from '../../components/JsonView'
import Modal from '../../components/Modal'
import { SkeletonDetail } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import AskAiButton from '../../components/AskAiButton'
import DurableTimeline from './DurableTimeline'
import FileList from '../../components/FileList/FileList'
import './OccurrenceDetail.css'
import './OccurrenceView.css'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import { formatDateTimeIntl, formatNumber, formatTimeIntl } from '../../i18n/format'

/** How many runs of the same job the side panel strip shows. */
const RECENT_RUNS = 20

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

    // 8: Suspended - durable code waits for a timer or an event; cancelling it sends nothing to a worker.
    if (occurrence.status !== 1 && occurrence.status !== 8) {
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
      reportToTour('execution cancelled')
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

    const currentStatus = statusOf(occurrence.status).label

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

          reportToTour('execution deleted')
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
    occurrenceService.getByJobId(jobIdForRuns, { rowCount: RECENT_RUNS })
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
          reportToTour('job run started')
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

  const status = statusOf(occurrence.status)
  const running = occurrence.status === 1
  const queued = occurrence.status === 0
  const suspended = occurrence.status === 8
  const final = view.final
  const failed = occurrence.status === 3 || occurrence.status === 5 || occurrence.status === 6
  const showError = !!occurrence.exception || failed

  const durationMs = occurrenceDurationMs(occurrence, nowMs)
  const queueWaitMs = view.startedMs && view.createdMs ? Math.max(0, view.startedMs - view.createdMs) : (queued && view.createdMs ? nowMs - view.createdMs : null)

  const finishedRuns = recentRuns.filter(run => run.id !== occurrence.id && run.status === 2 && run.durationMs)
  const averageMs = finishedRuns.length > 0 ? finishedRuns.reduce((sum, run) => sum + run.durationMs, 0) / finishedRuns.length : null

  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone?.split('/').pop()?.replace(/_/g, ' ')
  const jobTitle = occurrence.jobDisplayName || occurrence.jobName || t('detail.fallbackTitle')

  const subtitle = queued
    ? t('detail.waitingForWorker')
    : suspended
      ? t('detail.suspended')
    : running
      ? (occurrence.workerId ? t('detail.runningOn', { worker: occurrence.workerId }) : t('detail.runningOnAny'))
      : view.endedMs
        ? (view.attempts === 1
          ? t('detail.finishedFirstAttempt', { time: formatRelativeTime(new Date(view.endedMs)) })
          : t('detail.finishedAttempt', { time: formatRelativeTime(new Date(view.endedMs)), attempt: view.attempts }))
        : status.label

  // Logs first, as in the design; a finished run that returned something opens on its output instead.
  const tabs = [
    { key: 'logs', tour: 'executions.logs', label: t('logs.title'), count: logs.length },
    { key: 'output', tour: 'executions.output', label: t('occurrenceView:tabs.output'), count: null, empty: !occurrence.result },
    { key: 'raw', tour: 'executions.raw', label: t('occurrenceView:tabs.raw'), count: null }
  ]
  const shownTab = tabs.some(tab => tab.key === activeTab)
    ? activeTab
    : (occurrence.status === 2 && occurrence.result ? 'output' : 'logs')

  const firstLogMs = view.createdMs ?? (logs[0] ? parseApiInstant(logs[0].timestamp)?.getTime() : null)
  const liveState = signalRConnected ? 'live' : final ? 'ended' : 'reconnecting'

  // The phase strip: queued -> started -> finished, each with the time it took to get there.
  const endMs = view.endedMs ?? (final ? view.steps[view.steps.length - 1]?.at : null)
  const phases = [
    {
      key: 'queued',
      title: t('occurrenceView:phase.queued'),
      at: view.createdMs,
      took: queued ? queueWaitMs : null,
      sub: view.createdMs ? `${formatDay(view.createdMs)}${zone ? ` · ${zone}` : ''}` : null,
      state: queued ? 'cur' : 'done'
    },
    {
      key: 'started',
      title: t('occurrenceView:phase.started'),
      at: view.startedMs,
      took: view.startedMs ? queueWaitMs : null,
      sub: view.startedMs
        ? (occurrence.workerId || null)
        : (final ? t('occurrenceView:phase.neverStarted') : t('occurrenceView:phase.notYet')),
      state: queued ? 'pending' : running ? 'cur' : view.startedMs ? 'done' : 'skip'
    },
    {
      key: 'finished',
      title: final ? t('occurrenceView:phase.finished', { status: status.label }) : t('occurrenceView:phase.end'),
      at: final ? endMs : null,
      took: durationMs,
      sub: averageMs
        ? t('kpi.average', { duration: formatDurationMs(averageMs), count: finishedRuns.length })
        : running ? t('kpi.counting') : (!final ? t('occurrenceView:phase.notYet') : null),
      state: !final ? 'pending' : `tone-${status.tone}`
    }
  ]

  const exceptionHead = occurrence.exception ? String(occurrence.exception).split('\n').find(line => line.trim()) : null

  let lastDay = null

  return (
    <div className="page ov">
      <Modal {...modalProps} />

      {showCancelModal && (
        <Modal
          isOpen={true}
          onClose={handleCancelModalClose}
          title={t('cancel.modalTitle')}
          message={
            <div className="cancel-modal-content">
              <p>{t('cancel.confirm')}</p>
              <p className="cancel-warning">{suspended ? t('cancel.suspendedWarning') : t('cancel.warning')}</p>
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

      <nav className="ov-crumbs" aria-label={t('detail.breadcrumb')}>
        <Link to="/executions">{t('detail.crumb')}</Link>
        <Icon name="chevron_right" size={15} />
        {occurrence.jobId ? <Link to={`/jobs/${occurrence.jobId}`}>{jobTitle}</Link> : <span>{jobTitle}</span>}
        <Icon name="chevron_right" size={15} />
        <span className="ov-mono">{String(occurrence.id).slice(-8)}</span>
      </nav>

      <DetailHeader
        backTo={occurrence.jobId ? `/jobs/${occurrence.jobId}` : '/executions'}
        backLabel={t('detail.backToJob')}
        icon={status.icon}
        tone={TONE[status.tone] ?? 'idle'}
        title={jobTitle}
        badges={<>
          <span className={`ov-badge is-${status.tone}`}>
            {running ? <span className="ov-dot is-pulse" /> : <span className="ov-dot" />}
            {view.attempts > 1 ? t('occurrenceView:header.statusAttempt', { status: status.label, attempt: view.attempts }) : status.label}
          </span>
          <span className={`ov-live is-${liveState}`} title={lastRefreshTime ? t('detail.updatedAt', { time: formatTimeIntl(lastRefreshTime) }) : undefined}>
            <span className="ov-dot" />
            {liveState === 'live' ? t('detail.live') : liveState === 'ended' ? t('detail.ended') : t('detail.reconnecting')}
          </span>
        </>}
        description={subtitle}
        actions={<>
          {(queued || running || suspended) && (
            <button type="button" className="dtl-btn dtl-btn--warning" data-tour="executions.cancel" onClick={handleCancel} disabled={deleting || !!occurrence.externalJobId}
              title={occurrence.externalJobId ? t('cancel.externalTitle') : t('cancel.buttonTitle')}>
              <Icon name="cancel" size={17} />{deleting ? t('cancel.cancelling') : t('common:actions.cancel')}
            </button>
          )}
          {occurrence.jobId && (
            <Link to={`/jobs/${occurrence.jobId}`} className="dtl-btn dtl-btn--secondary" data-tour="executions.open-job">
              <Icon name="open_in_new" size={17} />{t('detail.openJob')}
            </Link>
          )}
          {final && occurrence.jobId && !occurrence.externalJobId && (
            <button type="button" className="dtl-btn dtl-btn--primary" data-tour="executions.run-again" onClick={handleRunAgain} disabled={rerunning}>
              <Icon name="replay" size={17} />{rerunning ? t('runAgain.starting') : t('runAgain.button')}
            </button>
          )}
          {final && (
            <button type="button" className="dtl-btn dtl-btn--danger ov-icon-btn dh-icon-btn" data-tour="executions.delete" onClick={handleDelete} disabled={deleting} title={t('delete.buttonTitle')} aria-label={t('delete.buttonTitle')}>
              <Icon name="delete" size={17} />
            </button>
          )}
        </>}
        facts={[
          { key: 'worker', icon: 'memory', label: t('fields.worker'), value: occurrence.workerId || '—', title: occurrence.workerId || undefined },
          occurrence.jobName && occurrence.jobName !== jobTitle && { key: 'job', icon: 'work', label: t('fields.job'), value: occurrence.jobName, mono: true, title: occurrence.jobName },
          {
            key: 'start',
            icon: 'schedule',
            label: view.startedMs ? t('common:fields.startedAt') : t('common:fields.created'),
            value: (view.startedMs || view.createdMs)
              ? formatDateTimeIntl(new Date(view.startedMs || view.createdMs), { dateStyle: 'medium', timeStyle: 'medium' })
              : '—',
          },
          { key: 'duration', icon: 'timer', label: t('common:fields.duration'), value: durationMs != null ? formatDurationMs(durationMs) : '—' },
          {
            key: 'id',
            icon: 'tag',
            label: t('fields.executionId'),
            mono: true,
            title: occurrence.id,
            value: <span className="ov-copyrow">
              {shortId(occurrence.id)}
              <button type="button" className="ov-copy" onClick={() => copy('hid', occurrence.id)} title={t('fields.copyExecutionId')} aria-label={t('fields.copyExecutionId')}>
                <Icon name={copiedKey === 'hid' ? 'check' : 'content_copy'} size={14} />
              </button>
            </span>,
          },
        ]}
      />

      <ol className="ov-phase">
        {phases.map(phase => (
          <li key={phase.key} className={`ov-phase-cell is-${phase.state}`}>
            <span className="ov-phase-t">{phase.title}</span>
            <div className="ov-phase-v ov-mono">{phase.at ? formatClock(phase.at, true) : '—'}</div>
            {phase.sub && <div className="ov-phase-s">{phase.sub}</div>}
            {phase.took != null && phase.took >= 0 && (
              <span className="ov-phase-d" title={t('occurrenceView:phase.tookTitle')}>
                {phase.key === 'queued' ? '' : '+'}{formatDurationMs(phase.took)}
              </span>
            )}
          </li>
        ))}
      </ol>

      <div className="ov-grid">
        <div className="ov-col">
          {showError && (
            <section className="ov-card ov-error">
              <div className="ov-card-h">
                <h3 title={exceptionHead || undefined}>
                  <Icon name={occurrence.status === 5 ? 'timer_off' : 'error'} size={18} filled />
                  <span>{exceptionHead || status.label}</span>
                </h3>
                {failed && (
                  <AskAiButton
                    className="dtl-btn dtl-btn--secondary ov-sm"
                    iconSize={15}
                    subject={{ kind: 'execution', title: t('assistant:subject.executionTitle', { name: jobTitle }), id: occurrence.id }}
                    text={t('assistant:subject.executionAsk', { name: jobTitle })}
                    label={t('assistant:subject.analyze')}
                    data-tour="occurrence.analyze"
                  />
                )}
                {occurrence.exception && (
                  <button type="button" className="dtl-btn dtl-btn--secondary ov-sm" onClick={() => copy('exception', occurrence.exception)}>
                    <Icon name={copiedKey === 'exception' ? 'check' : 'content_copy'} size={15} />
                    {copiedKey === 'exception' ? t('common:actions.copied') : t('occurrenceView:error.copyStack')}
                  </button>
                )}
              </div>
              {occurrence.exception
                ? <pre className="ov-stack">{occurrence.exception}</pre>
                : <p className="ov-card-b ov-muted">{t('occurrenceView:error.noException')}</p>}
            </section>
          )}

          <DurableTimeline occurrenceId={occurrence.id} status={occurrence.status} onChanged={refreshOccurrence} />

          <div>
            <div className="ov-tabs" role="tablist">
              {tabs.map(tab => (
                <button
                  key={tab.key}
                  type="button"
                  role="tab"
                  data-tour={tab.tour}
                  aria-selected={shownTab === tab.key}
                  className={shownTab === tab.key ? 'on' : ''}
                  onClick={() => setActiveTab(tab.key)}
                >
                  {tab.label}
                  {tab.count != null && <span className="ov-n">{formatNumber(tab.count)}</span>}
                  {tab.empty && <span className="ov-n">—</span>}
                </button>
              ))}
            </div>

            {shownTab === 'logs' && (
              <>
                <div className="ov-log-tools">
                  <div className="ov-seg" role="group" aria-label={t('logs.filterLabel')}>
                    <button type="button" className={logLevelFilter === 'all' ? 'on' : ''} onClick={() => setLogLevelFilter('all')}>
                      {t('logs.all', { total: logs.length })}
                    </button>
                    {['information', 'warning', 'error', 'debug'].map(level => {
                      const count = logCounts[level] ?? 0
                      if (count === 0) return null
                      return (
                        <button key={level} type="button" className={`lvl-${level}${logLevelFilter === level ? ' on' : ''}`} onClick={() => setLogLevelFilter(level)}>
                          {t(`logs.levels.${level}`, { total: count })}
                        </button>
                      )
                    })}
                  </div>
                  <div className="ov-search">
                    <Icon name="search" size={16} />
                    <input type="text" value={logSearch} onChange={e => setLogSearch(e.target.value)} placeholder={t('logs.filterPlaceholder')} aria-label={t('logs.filterLabel')} />
                    {logSearch && (
                      <button type="button" onClick={() => setLogSearch('')} aria-label={t('logs.clearFilter')}><Icon name="close" size={14} /></button>
                    )}
                  </div>
                  <div className="ov-spacer" />
                  <button type="button" className={`ov-toggle${relativeTime ? ' on' : ''}`} onClick={() => setRelativeTime(v => !v)} title={t('logs.relativeTitle')} aria-pressed={relativeTime}>
                    <span className="ov-switch" />{t('logs.relative')}
                  </button>
                  <button type="button" className={`ov-toggle${autoScroll ? ' on' : ''}`} onClick={() => setAutoScroll(v => !v)} title={t('logs.followTitle')} aria-pressed={autoScroll}>
                    <span className="ov-switch" />{t('logs.follow')}
                  </button>
                </div>

                {logs.length === 0 ? (
                  <div className="ov-console ov-empty"><Icon name="receipt_long" size={26} /><span>{final ? t('logs.none') : t('logs.pending')}</span></div>
                ) : visibleLogs.length === 0 ? (
                  <div className="ov-console ov-empty">
                    <span>
                      {t('logs.noMatch')}{' '}
                      <button type="button" className="ov-link" onClick={() => { setLogLevelFilter('all'); setLogSearch('') }}>{t('logs.clearIt')}</button>
                    </span>
                  </div>
                ) : (
                  <div className="ov-console" onScroll={handleScroll} ref={logsContainerRef}>
                    {visibleLogs.map((log, index) => {
                      const level = (log.level || 'information').toLowerCase()
                      const key = level === 'info' ? 'information' : level
                      const at = parseApiInstant(log.timestamp || log.createdAt)
                      const isNew = log.__flashKey && flashLogKeys.has(log.__flashKey)
                      const rel = at && firstLogMs ? `+${formatDurationMs(Math.max(0, at.getTime() - firstLogMs))}` : null
                      const day = at ? at.toDateString() : null
                      const dayRow = day && day !== lastDay
                      if (day) lastDay = day

                      return (
                        <Fragment key={log.__flashKey || `${log.timestamp || 0}-${index}`}>
                          {dayRow && <div className="ov-day">{formatDateTimeIntl(at, { dateStyle: 'full' })}</div>}
                          <div className={`ov-ln lvl-${key}${isNew ? ' is-new' : ''}`}>
                            <span className="ov-ln-t" title={at ? formatClock(at.getTime(), true) : undefined}>
                              {relativeTime && rel ? rel : (at ? formatClock(at.getTime(), true) : '—')}
                            </span>
                            <span className="ov-ln-lv">{LEVEL_CODE[key] || key.slice(0, 3).toUpperCase()}</span>
                            <div className="ov-ln-m">
                              {log.category && <span className="ov-ln-cat">[{log.category}]</span>}
                              {log.exceptionType && <span className="ov-ln-ex">{log.exceptionType}</span>}
                              <span>{log.message || t('logs.noMessage')}</span>
                              {log.data && (typeof log.data === 'object' || typeof log.data === 'string') && (
                                <div className="ov-ln-data"><JsonView data={log.data} name="log data" maxHeight={260} collapsible /></div>
                              )}
                            </div>
                          </div>
                        </Fragment>
                      )
                    })}
                  </div>
                )}

                <div className="ov-log-foot">
                  {final
                    ? <><Icon name="done_all" size={15} className="ov-good" />{t('logs.finished', { count: logs.length })}</>
                    : signalRConnected
                      ? <><span className="ov-dot is-pulse ov-good" />{t('logs.streaming')}</>
                      : <><Icon name="sync_problem" size={15} />{t('logs.waitingConnection')}</>}
                </div>
              </>
            )}

            {shownTab === 'output' && (
              <section className="ov-card">
                {occurrence.result ? (
                  <>
                    <div className="ov-card-h">
                      <h3><Icon name="output" size={17} />{t('detail.tabs.result')}</h3>
                      <div className="ov-row">
                        {view.result && view.text && (
                          <div className="ov-seg">
                            <button type="button" className={resultMode === 'text' ? 'on' : ''} onClick={() => setResultMode('text')}><Icon name="text_fields" size={15} />{t('detail.text')}</button>
                            <button type="button" className={resultMode === 'json' ? 'on' : ''} onClick={() => setResultMode('json')}><Icon name="data_object" size={15} />JSON</button>
                          </div>
                        )}
                        <button type="button" className="dtl-btn dtl-btn--secondary ov-sm ov-icon-btn" data-tour="executions.download-result" onClick={downloadResult} title={t('detail.downloadResult')} aria-label={t('detail.downloadResult')}><Icon name="download" size={16} /></button>
                      </div>
                    </div>
                    <div className="ov-card-b ov-result">
                      {view.ai && (
                        <>
                          <div className="ov-chips">
                            <span className="ov-badge is-active"><Icon name="smart_toy" size={14} /><b>{view.ai.model}</b>{view.ai.provider ? ` · ${view.ai.provider}` : ''}</span>
                            {view.ai.configName && <span className="ov-badge"><Trans t={t} i18nKey="ai.config" values={{ name: view.ai.configName }} components={{ b: <b /> }} /></span>}
                            {view.ai.stopReason && <span className={`ov-badge${view.ai.stopReason === 'max_tokens' ? ' is-warning' : ''}`}><Trans t={t} i18nKey="ai.stop" values={{ reason: view.ai.stopReason }} components={{ b: <b /> }} /></span>}
                            {view.ai.durationMs != null && <span className="ov-badge"><Trans t={t} i18nKey="ai.call" values={{ duration: formatDurationMs(view.ai.durationMs) }} components={{ b: <b /> }} /></span>}
                          </div>
                          {(view.ai.inputTokens != null || view.ai.outputTokens != null) && (
                            <div className="ov-tokens">
                              <div className="ov-tokbar">
                                <span style={{ flexGrow: Math.max(1, view.ai.inputTokens || 0) }} />
                                <span style={{ flexGrow: Math.max(1, view.ai.outputTokens || 0) }} />
                              </div>
                              <div className="ov-tokleg">
                                <span>{t('ai.inputTokens', { value: formatNumber(view.ai.inputTokens ?? 0) })}</span>
                                <span>{t('ai.outputTokens', { value: formatNumber(view.ai.outputTokens ?? 0) })}</span>
                              </div>
                            </div>
                          )}
                          {view.ai.stopReason === 'max_tokens' && (
                            <div className="ov-callout is-warning">
                              <Icon name="warning" size={18} filled />
                              <div><Trans t={t} i18nKey="ai.cutOff" components={{ b: <b />, code: <code /> }} /></div>
                            </div>
                          )}
                        </>
                      )}

                      {resultMode === 'text' && view.text ? (
                        <div className="ov-text">{view.text}</div>
                      ) : view.result ? (
                        <JsonView data={view.result} name="result" maxHeight={520} />
                      ) : (
                        <div className="ov-text">{view.text}</div>
                      )}
                    </div>
                  </>
                ) : (
                  <div className="ov-empty">
                    <Icon name={final ? 'inbox' : 'hourglass_top'} size={26} />
                    <span>{final ? t('detail.noResult') : t('detail.resultPending')}</span>
                  </div>
                )}
              </section>
            )}

            {/* Files the job wrote; nothing is shown while there are none. */}
            {shownTab === 'output' && <FileList occurrenceId={occurrence.id} refreshKey={`${occurrence.status}-${final}`} />}

            {shownTab === 'raw' && (
              <section className="ov-card">
                <div className="ov-card-h">
                  <h3><Icon name="data_object" size={17} />{t('occurrenceView:tabs.raw')}</h3>
                  <span className="ov-muted ov-small">{t('occurrenceView:raw.note')}</span>
                </div>
                <div className="ov-card-b">
                  <JsonView data={rawRecord(occurrence)} name="occurrence" maxHeight={560} />
                </div>
              </section>
            )}
          </div>
        </div>

        <aside className="ov-col">
          <section className="ov-card">
            <div className="ov-card-h"><h3>{t('common:fields.details')}</h3></div>
            <dl className="ov-kv ov-card-b">
              <dt>{t('fields.job')}</dt>
              <dd>
                {occurrence.jobId ? <Link to={`/jobs/${occurrence.jobId}`}>{jobTitle}</Link> : (jobTitle || '—')}
                {' '}<span className="ov-muted">v{occurrence.jobVersion || 1}</span>
              </dd>

              <dt>{t('fields.worker')}</dt>
              <dd className="ov-mono">{occurrence.workerId || '—'}</dd>

              <dt>{t('fields.executionId')}</dt>
              <dd className="ov-mono ov-copyrow">
                <span title={occurrence.id}>{shortId(occurrence.id)}</span>
                <button type="button" className="ov-copy" onClick={() => copy('id', occurrence.id)} title={t('fields.copyExecutionId')} aria-label={t('fields.copyExecutionId')}><Icon name={copiedKey === 'id' ? 'check' : 'content_copy'} size={14} /></button>
              </dd>

              {occurrence.correlationId && (
                <>
                  <dt>{t('fields.correlationId')}</dt>
                  <dd className="ov-mono ov-copyrow">
                    <span title={occurrence.correlationId}>{occurrence.correlationId === occurrence.id ? t('fields.sameAsExecution') : shortId(occurrence.correlationId)}</span>
                    <button type="button" className="ov-copy" onClick={() => copy('corr', occurrence.correlationId)} title={t('fields.copyCorrelationId')} aria-label={t('fields.copyCorrelationId')}><Icon name={copiedKey === 'corr' ? 'check' : 'content_copy'} size={14} /></button>
                  </dd>
                </>
              )}

              {occurrence.externalJobId && (
                <>
                  <dt>{t('fields.externalId')}</dt>
                  <dd className="ov-mono">{occurrence.externalJobId}</dd>
                </>
              )}

              <dt>{t('common:fields.created')}</dt>
              <dd>{view.createdMs ? `${formatDay(view.createdMs)} ${formatClock(view.createdMs)}` : '—'}</dd>

              <dt>{t('kpi.attempt')}</dt>
              <dd>{view.attempts} <span className="ov-muted">· {view.attempts > 1 ? t('kpi.retries', { count: view.attempts - 1 }) : t('kpi.noRetries')}</span></dd>

              {occurrence.lastHeartbeat && !final && (
                <>
                  <dt>{t('fields.lastHeartbeat')}</dt>
                  <dd>{formatRelativeTime(parseApiInstant(occurrence.lastHeartbeat))}</dd>
                </>
              )}
            </dl>
          </section>

          {/* The status history. It updates live and is the only place every transition is shown. */}
          <section className="ov-card">
            <div className="ov-card-h"><h3>{t('occurrenceView:history.title')}</h3></div>
            <ol className="ov-history">
              {(() => {
                let attempt = 0
                return view.steps.map((step, index) => {
                  const info = statusOf(step.status)
                  const next = view.steps[index + 1]
                  const last = index === view.steps.length - 1
                  const gapMs = step.at != null && (next || !final) ? ((next?.at ?? nowMs) - step.at) : null
                  if (step.status === 1) attempt += 1

                  return (
                    <li key={`${step.status}-${index}`} className={`ov-hist${last && !final ? ' is-current' : ''}`}>
                      <span className={`ov-hist-ico is-${info.tone}`}><Icon name={info.icon} size={14} filled={last && final} /></span>
                      <span className="ov-hist-name">
                        {info.label}
                        {step.status === 1 && view.attempts > 1 && <span className="ov-muted"> · {t('occurrenceView:history.attempt', { attempt })}</span>}
                      </span>
                      <span className="ov-hist-time ov-mono">
                        {step.at ? formatClock(step.at, true) : t('detail.now')}
                        {gapMs != null && gapMs >= 0 && <em>{formatDurationMs(gapMs)}</em>}
                      </span>
                    </li>
                  )
                })
              })()}
            </ol>
          </section>

          {recentRuns.length > 0 && (
            <section className="ov-card">
              <div className="ov-card-h"><h3>{t('occurrenceView:recent.title', { count: recentRuns.length })}</h3></div>
              <div className="ov-card-b">
                <div className="ov-strip">
                  {[...recentRuns].reverse().map(run => {
                    const info = statusOf(run.status)
                    const ms = occurrenceDurationMs(run, nowMs)
                    const created = parseApiInstant(run.startTime || run.createdAt)
                    return (
                      <Link
                        key={run.id}
                        to={`/occurrences/${run.id}`}
                        className={`ov-bar is-${info.tone}${run.id === occurrence.id ? ' is-this' : ''}`}
                        title={`${info.label}${created ? ` · ${formatDay(created.getTime())} ${formatClock(created.getTime())}` : ''}${ms != null ? ` · ${formatDurationMs(ms)}` : ''}`}
                        aria-label={info.label}
                      />
                    )
                  })}
                </div>
              </div>
              <div className="ov-runs">
                {recentRuns.slice(0, 6).map(run => {
                  const info = statusOf(run.status)
                  const created = parseApiInstant(run.createdAt)
                  const isThis = run.id === occurrence.id
                  const ms = occurrenceDurationMs(run, nowMs)
                  return (
                    <Link key={run.id} to={`/occurrences/${run.id}`} className={`ov-run${isThis ? ' is-current' : ''}`}>
                      <span className={`ov-dot is-${info.tone}`} title={info.label} />
                      <span className="ov-run-when">{created ? `${formatDay(created.getTime())} ${formatClock(created.getTime())}` : '—'}{isThis ? ` · ${t('detail.thisRun')}` : ''}</span>
                      <span className="ov-run-dur">{ms != null ? formatDurationMs(ms) : info.label}</span>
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

/** Three-letter level codes of the log console, the way log viewers print them. */
const LEVEL_CODE = { information: 'INF', warning: 'WRN', error: 'ERR', debug: 'DBG', trace: 'TRC', critical: 'CRT', fatal: 'FTL' }

/** The occurrence as the API returned it, without the logs (they have their own tab). */
function rawRecord(occurrence) {
  // eslint-disable-next-line no-unused-vars
  const { logs, ...rest } = occurrence
  return rest
}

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

/** The shared status tones as the detail header names them. */
const TONE = { success: 'good', danger: 'bad', warning: 'warn', active: 'run', idle: 'idle' }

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

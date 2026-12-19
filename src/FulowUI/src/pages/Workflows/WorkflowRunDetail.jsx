import { useState, useEffect, useCallback, useRef } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import workflowService from '../../services/workflowService'
import occurrenceService from '../../services/occurrenceService'
import signalRService from '../../services/signalRService'
import Icon from '../../components/Icon'
import { reportToTour } from '../../utils/tour'
import DetailHeader from '../../components/DetailHeader'
import Modal from '../../components/Modal'
import RescheduleRunModal from './RescheduleRunModal'
import RerunDialog from './RerunDialog'
import SendEventDialog from './SendEventDialog'
import { WAIT_FOR_EVENT, isWaitingForEvent, wakeDescription, waitOutcome } from './workflowEvents'
import { APPROVAL, approvalsByStepKey, isWaitingNode } from './approvals'
import RunApprovalPanel from './RunApprovalPanel'
import { agentWaits, stepStatusColor, stepStatusLabel } from './stepStatus'
import AgentRunPanel from './AgentRunPanel'
import { AGENT } from './agents'
import { ForEachPanel, ParentRunBanner, SubRunPanel } from './SubRunParts'
import { FOR_EACH, SUB_WORKFLOW, iterationProgress, runPath } from './subWorkflows'
import { notifyApprovalsChanged } from '../Approvals/approvalCount'
import { userCan } from '../../utils/permissions'
import { isScheduledForLater } from './runSchedule'
import RunTimeline from './RunTimeline'
import WorkflowCanvas from './WorkflowCanvas'
import { useModal } from '../../hooks/useModal'
import JsonView from '../../components/JsonView'
import { formatDate, formatDurationMs, parseApiInstant } from '../../utils/dateUtils'
import { formatTimeIntl } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import { RUN_TONE, STEP_TONE, stepProgress } from './workflowView'
import { RunStatusBadge, StepStatusBadge } from './WorkflowViewParts'
import './WorkflowRunDetail.css'
import './WorkflowView.css'
import { SkeletonDetail } from '../../components/Skeleton'
import FileList from '../../components/FileList/FileList'
import useDataChanged from '../../hooks/useDataChanged'


const EMPTY_GUID = '00000000-0000-0000-0000-000000000000'

// Nodes without a job report an empty job id.
const hasJob = (stepRun) => !!stepRun.jobId && stepRun.jobId !== EMPTY_GUID

const FINAL_RUN_STATUS = new Set([2, 3, 4, 5])   // Completed, Failed, Cancelled, PartiallyCompleted
const STEP_RUNNING = 1
const STEP_FAILED = 3

// SignalR reports steps that are on a worker. While it does, the page is only reloaded this
// often as a safety net.
const SAFETY_RELOAD_MS = 30000
// While the engine decides (no step on a worker) the run is read this often; it is also how soon a new
// step's events are subscribed to.
const TICK_MS = 1500

const VIEWS = ['gantt', 'flow', 'list']
// How often the logs of a running step are read again.
const LOG_POLL_MS = 3000
// When the logs of a step that has ended are read again, for the lines its worker sent last.
const LOG_TAIL_DELAYS_MS = [2000, 5000, 10000]
const VIEW_KEY = 'fulow.workflowRun.view'
const RUN_ICON = { good: 'check_circle', bad: 'error', warn: 'warning', run: 'sync', idle: 'schedule' }

/**
 * The engine's own decisions (a condition taken, a step skipped or delayed, an event received,
 * the run finishing) send no event. They can only be happening while no step is on a worker; a
 * node that waits for an event runs on none.
 */
function waitsForEngine(run) {
  return !isScheduledForLater(run) && !(run.stepRuns ?? []).some(step => step.status === STEP_RUNNING && step.occurrenceId)
}


/** The event a WaitForEvent node waits for, or got, and when it goes on by itself. */
function WaitDetails({ stepRun }) {
  const { t } = useTranslation('workflows')
  const outcome = waitOutcome(stepRun)
  const waiting = isWaitingForEvent(stepRun)

  return (
    <dl className="wfr-wait">
      <dt>{t('run.wait.event')}</dt>
      <dd><code>{stepRun.eventName}</code></dd>
      <dt>{t('run.wait.correlation')}</dt>
      <dd>{stepRun.correlation ? <code>{stepRun.correlation}</code> : t('run.wait.any')}</dd>
      {stepRun.startTime && (
        <>
          <dt>{waiting ? t('run.wait.waitingSince') : t('run.wait.waitedFrom')}</dt>
          <dd>{formatDate(stepRun.startTime)}</dd>
        </>
      )}
      {waiting && stepRun.wakeAt && (
        <>
          <dt>{t('run.wait.timesOut')}</dt>
          <dd>{formatDate(stepRun.wakeAt)}</dd>
        </>
      )}
      {outcome && (
        <>
          <dt>{t('run.wait.outcome')}</dt>
          <dd>{stepRun.endTime ? t('run.wait.outcomeAt', { outcome, date: formatDate(stepRun.endTime) }) : outcome}</dd>
        </>
      )}
      {waiting && <span className="wfr-wait-note">{wakeDescription(stepRun)}</span>}
      {stepRun.port === 'received' && !stepRun.outputData && <span className="wfr-wait-note">{t('run.wait.noPayload')}</span>}
    </dl>
  )
}

/** The step a run is most likely opened for: the first that failed, then one that waits, then one running. */
function stepToShow(run, nodeTypeById) {
  const stepRuns = [...(run.stepRuns ?? [])].sort((a, b) => (a.order ?? 0) - (b.order ?? 0))
  const pick = stepRuns.find(s => s.status === 3)
    ?? stepRuns.find(s => isWaitingNode(s, nodeTypeById.get(s.workflowStepId)) || agentWaits(s))
    ?? stepRuns.find(s => s.status === STEP_RUNNING)

  return pick ? (run.steps ?? []).find(s => s.id === pick.workflowStepId) ?? null : null
}

/** `embedded`: shown inside the workspace, whose own bar and run list lead back. */
function WorkflowRunDetail({ embedded = false }) {
  const { t } = useTranslation('workflows')
  const { t: tv } = useTranslation('workflowView')
  const { id, runId } = useParams()
  const navigate = useNavigate()
  const [run, setRun] = useState(null)
  const [loading, setLoading] = useState(true)
  const [signalRActive, setSignalRActive] = useState(false)
  const [copiedId, setCopiedId] = useState(false)
  const [rescheduling, setRescheduling] = useState(false)
  // `{ fromStep }` while the dialog is open; fromStep null reruns the whole run.
  const [rerun, setRerun] = useState(null)
  // The waiting step run an event is being sent to.
  const [eventFor, setEventFor] = useState(null)
  const canSendEvents = userCan('WorkflowManagement.Trigger')
  const canFixWithAi = userCan('AiAssistantManagement.Use') && userCan('WorkflowManagement.Update')
  // The approvals of this run that the user may answer, by step key.
  const [approvals, setApprovals] = useState(new Map())

  // How the steps are drawn: on a time axis, as the flow, or as a table.
  const [view, setView] = useState(() => VIEWS.includes(localStorage.getItem(VIEW_KEY)) ? localStorage.getItem(VIEW_KEY) : 'gantt')

  // The selected step and its logs. Seeing the log of a step that broke used to mean going to
  // another page, a needless jump when that is what one came for.
  const [selectedStep, setSelectedStep] = useState(null)
  const [stepLogs, setStepLogs] = useState({ loading: false, lines: [], error: null })
  const [logTick, setLogTick] = useState(0)
  const autoSelectedRef = useRef(null)

  const runRef = useRef(null)
  const loadSeqRef = useRef(0)
  const shownSeqRef = useRef(0)
  const lastLoadRef = useRef(0)
  const reloadTimerRef = useRef(null)
  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const changeView = (next) => {
    setView(next)
    localStorage.setItem(VIEW_KEY, next)
  }

  const handleCancelRun = async () => {
    const confirmed = await showConfirm(
      t('run.cancel.confirm'),
      t('run.cancel.title'),
      t('run.cancelRun'),
      t('run.cancel.keepRunning')
    )

    if (!confirmed) return

    try {
      const response = await workflowService.cancelRun(runId, 'Manual cancellation from UI')

      if (response?.isSuccess) {
        reportToTour('workflow run cancelled')
        await showSuccess(t('run.cancel.done'))
        loadRun(false)
      } else {
        await showError(response?.message || t('run.cancel.failed'))
      }
    } catch (err) {
      await showError(t('run.cancel.failedRetry'))
      console.error(err)
    }
  }

  const handleStepClick = useCallback((step) => {
    setSelectedStep(step)
  }, [])

  // Read from the run every time, so the panel follows the step while it runs.
  const selectedRun = selectedStep ? run?.stepRuns?.find(s => s.workflowStepId === selectedStep.id) ?? null : null
  const selectedOccurrenceId = selectedRun?.occurrenceId ?? null
  const selectedStatus = selectedRun?.status ?? null

  useEffect(() => {
    if (!selectedOccurrenceId) {
      setStepLogs({ loading: false, lines: [], error: null })
      return
    }

    let cancelled = false

    // A status change reloads the logs in place; only another step starts from empty.
    setStepLogs(prev => prev.occurrenceId === selectedOccurrenceId
      ? prev
      : { occurrenceId: selectedOccurrenceId, loading: true, lines: [], error: null })

    occurrenceService.getById(selectedOccurrenceId)
      .then(response => {
        if (cancelled) return

        setStepLogs({
          occurrenceId: selectedOccurrenceId,
          loading: false,
          lines: response?.data?.logs ?? [],
          error: response?.isSuccess ? null : translate('workflows:run.logs.loadFailed'),
        })
      })
      .catch(() => {
        if (!cancelled) setStepLogs({ occurrenceId: selectedOccurrenceId, loading: false, lines: [], error: translate('workflows:run.logs.loadFailed') })
      })

    return () => { cancelled = true }
  }, [selectedOccurrenceId, selectedStatus, logTick])

  // A worker sends its log lines apart from the status, in batches, so the last of them reach the server after the step
  // has finished. The logs are read again every few seconds while the step runs, and a few times after it has ended.
  useEffect(() => {
    if (!selectedOccurrenceId || selectedStatus == null) return undefined

    const bump = () => setLogTick(tick => tick + 1)

    if (selectedStatus === STEP_RUNNING) {
      const timer = setInterval(bump, LOG_POLL_MS)
      return () => clearInterval(timer)
    }

    const timers = LOG_TAIL_DELAYS_MS.map(delay => setTimeout(bump, delay))
    return () => timers.forEach(clearTimeout)
  }, [selectedOccurrenceId, selectedStatus])

  const loadRun = useCallback(async (showSpinner = false) => {
    // Answers can arrive out of order; one older than what is shown is dropped.
    const seq = ++loadSeqRef.current

    lastLoadRef.current = Date.now()

    try {
      if (showSpinner) setLoading(true)
      const response = await workflowService.getRunDetail(runId)
      if (response?.isSuccess && seq > shownSeqRef.current) {
        shownSeqRef.current = seq
        setRun(response.data)
      }
    } catch (err) {
      console.error('Failed to load workflow run:', err)
    } finally {
      if (showSpinner) setLoading(false)
    }
  }, [runId])

  useDataChanged(() => loadRun())

  // Several steps often change together; they share one reload.
  const reloadSoon = useCallback(() => {
    if (reloadTimerRef.current) return

    // Read at once for the step that changed, and once more when the engine has had time to start the next.
    reloadTimerRef.current = setTimeout(() => {
      reloadTimerRef.current = null
      loadRun(false)
      setTimeout(() => loadRun(false), 900)
    }, 250)
  }, [loadRun])

  useEffect(() => {
    runRef.current = run
  }, [run])

  useEffect(() => () => {
    clearTimeout(reloadTimerRef.current)
    reloadTimerRef.current = null
  }, [runId])

  // Initial load
  useEffect(() => {
    loadRun(true)
  }, [loadRun])

  const loadedRunId = run?.id
  const isFinal = !!run && FINAL_RUN_STATUS.has(run.status)

  // Which approvals of the run wait for this user. Asked again whenever the run changes; one that
  // was answered is kept, so its title stays as it was asked.
  const nodeTypeById = new Map((run?.steps ?? []).map(s => [s.id, s.nodeType]))
  const stepById = new Map((run?.steps ?? []).map(s => [s.id, s]))
  const waitingApprovals = (run?.stepRuns ?? []).filter(s => isWaitingNode(s, nodeTypeById.get(s.workflowStepId)) && nodeTypeById.get(s.workflowStepId) === APPROVAL).length

  // Another run: its own approvals.
  useEffect(() => { setApprovals(new Map()) }, [loadedRunId])

  // A run opens on the step it is most likely opened for, once; after that the choice is the user's.
  useEffect(() => {
    if (!run || autoSelectedRef.current === run.id) return

    autoSelectedRef.current = run.id

    const step = stepToShow(run, new Map((run.steps ?? []).map(s => [s.id, s.nodeType])))

    if (step) setSelectedStep(step)
  }, [run])

  useEffect(() => {
    if (!loadedRunId || waitingApprovals === 0) return

    let active = true

    workflowService.getApprovals({ runId: loadedRunId })
      .then(response => { if (active) setApprovals(prev => new Map([...prev, ...approvalsByStepKey(response?.data)])) })
      .catch(() => { /* not an approver of any: the steps show their settings */ })

    return () => { active = false }
  }, [loadedRunId, waitingApprovals, run])

  // Live updates until the run ends: events while connected, polling when they cannot tell.
  useEffect(() => {
    if (!loadedRunId || isFinal) return

    const subscribed = new Set()
    let connectedBefore = false
    let stopped = false

    const tick = () => {
      if (stopped || !runRef.current) return

      const connected = signalRService.isConnected()
      const justConnected = connected && !connectedBefore

      connectedBefore = connected
      setSignalRActive(connected)

      if (connected) {
        for (const { occurrenceId } of runRef.current.stepRuns ?? []) {
          if (!occurrenceId || subscribed.has(occurrenceId)) continue

          subscribed.add(occurrenceId)
          signalRService.subscribeToOccurrence(occurrenceId)
        }
      }

      // Events sent while there was no connection are lost, so a new connection reloads.
      const overdue = Date.now() - lastLoadRef.current >= SAFETY_RELOAD_MS

      if (!connected || justConnected || overdue || waitsForEngine(runRef.current)) loadRun(false)
    }

    signalRService.connect().finally(tick)

    const timer = setInterval(tick, TICK_MS)

    return () => {
      stopped = true
      clearInterval(timer)
      setSignalRActive(false)

      for (const occurrenceId of subscribed) signalRService.unsubscribeFromOccurrence(occurrenceId)
    }
  }, [loadedRunId, isFinal, loadRun])

  // A step reached a worker, or changed there: patch its row at once, then reload for what
  // the engine does next.
  useEffect(() => {
    const patchStep = (occurrenceId, changes) => {
      const step = runRef.current?.stepRuns?.find(s => s.occurrenceId === occurrenceId)

      if (!step) return

      setRun(prev => prev && {
        ...prev,
        stepRuns: prev.stepRuns.map(s => s.occurrenceId === occurrenceId ? { ...s, ...changes } : s),
      })

      if (changes.status !== undefined && changes.status !== step.status) reloadSoon()
    }

    const offCreated = signalRService.on('OccurrenceCreated', created => patchStep(created.id, { status: STEP_RUNNING }))

    const offUpdated = signalRService.on('OccurrenceUpdated', updated => patchStep(updated.id, {
      ...(updated.stepStatus != null && { status: updated.stepStatus }),
      ...(updated.startTime  != null && { startTime: updated.startTime }),
      ...(updated.endTime    != null && { endTime: updated.endTime }),
      ...(updated.durationMs != null && { durationMs: updated.durationMs }),
      ...(updated.exception  != null && { error: updated.exception }),
    }))

    // The engine's own decisions (a condition taken, a wait begun or ended, a branch skipped) have no
    // occurrence: the engine says the run changed, and the run is read again.
    const offRun = signalRService.on('WorkflowRunUpdated', update => {
      if (update?.runId && update.runId === runRef.current?.id) reloadSoon()
    })

    return () => {
      offCreated()
      offUpdated()
      offRun()
    }
  }, [reloadSoon])

  if (loading) return <SkeletonDetail />

  if (!run) {
    return <div className="wfr-loading">{t('run.notFound')}</div>
  }

  /*
   * The full id is what gets pasted into a query or a ticket, and the header can only show
   * the first eight characters without dominating the line. Copy bridges the two.
   *
   * The textarea fallback is there because `navigator.clipboard` needs a secure origin and
   * this dashboard is routinely served over plain HTTP on an internal network.
   */
  const copyRunId = async (value) => {
    if (!value) return

    try {
      if (navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(value)
      } else {
        const field = document.createElement('textarea')

        field.value = value
        field.style.position = 'fixed'
        field.style.opacity = '0'
        document.body.appendChild(field)
        field.select()
        document.execCommand('copy')
        document.body.removeChild(field)
      }

      setCopiedId(true)
      setTimeout(() => setCopiedId(false), 1600)
    } catch (err) {
      console.error('Copy failed:', err)
    }
  }

  const colorOf = (stepRun) => stepStatusColor(stepRun, nodeTypeById.get(stepRun.workflowStepId))
  const labelOf = (stepRun) => stepStatusLabel(stepRun, nodeTypeById.get(stepRun.workflowStepId))
  const runTone = RUN_TONE[run.status] ?? 'idle'
  const progress = stepProgress(run.stepRuns)
  const sortedStepRuns = [...(run.stepRuns || [])].sort((a, b) => (a.order ?? 0) - (b.order ?? 0))

  // Steps that wait for an event; the header sends one to the first of them.
  const waitingForEvent = sortedStepRuns.filter(isWaitingForEvent)

  // The loop whose items are listed: the selected one, or the first of the run.
  const loopStep = selectedStep?.nodeType === FOR_EACH && selectedRun
    ? selectedStep
    : (run.steps ?? []).filter(s => s.nodeType === FOR_EACH).sort((a, b) => a.order - b.order).find(s => run.stepRuns?.some(r => r.workflowStepId === s.id)) ?? null
  const loopRun = loopStep ? run.stepRuns.find(r => r.workflowStepId === loopStep.id) : null

  // How many steps are in each colour, for the panel while no step is selected.
  const colorCounts = sortedStepRuns.reduce((counts, step) => {
    const color = colorOf(step)
    counts.set(color, (counts.get(color) ?? 0) + 1)
    return counts
  }, new Map())

  const selectStep = (workflowStepId) => setSelectedStep(run.steps?.find(s => s.id === workflowStepId) ?? null)

  return (
    <div className="page wv-page wfr-page">
      <DetailHeader
        backTo={embedded ? undefined : `/workflows/${id}`}
        backLabel={t('run.back')}
        icon={RUN_ICON[runTone]}
        tone={runTone}
        // In the workspace its bar names the workflow and its version: the run is named by its id here.
        title={embedded
          ? (
            <button type="button" className="wv-copy wfr-title-id" title={t('run.info.copyTitle', { id: run.id })} onClick={() => copyRunId(run.id)}>
              {t('run.embeddedTitle', { id: run.id?.substring(0, 8) })}
              <Icon name={copiedId ? 'check' : 'content_copy'} size={15} />
            </button>
          )
          : run.workflowName || t('run.defaultTitle')}
        badges={<>
          <RunStatusBadge status={run.status}>
            {progress.total > 0 && !isFinal && <span> · {tv('run.stepsDone', { done: progress.done, total: progress.total })}</span>}
          </RunStatusBadge>
          {!embedded && <Link to={`/workflows/${id}?tab=versions`} className="wv-badge is-accent" title={t('run.info.version')}>v{run.workflowVersion}</Link>}
          {signalRActive && (
            <span className="wv-badge is-good" title={t('run.liveTitle')}>
              <Icon name="sensors" size={13} /> {t('run.live')}
            </span>
          )}
        </>}
        actions={<>
          {canSendEvents && waitingForEvent.length > 0 && (
            <button className="dtl-btn dtl-btn--secondary" data-tour="runs.send-event" onClick={() => setEventFor(waitingForEvent[0])} title={t('run.inspector.sendEventTitle')}>
              <Icon name="send" size={18} /> {t('sendEvent.title')}
            </button>
          )}
          {isScheduledForLater(run) && (
            <button className="dtl-btn dtl-btn--secondary" data-tour="runs.reschedule" onClick={() => setRescheduling(true)}>
              <Icon name="schedule" size={18} /> {t('reschedule.action')}
            </button>
          )}
          {(run.status === 0 || run.status === 1) && (
            <button className="dtl-btn dtl-btn--danger" data-tour="runs.cancel" onClick={handleCancelRun}>
              <Icon name="cancel" size={18} /> {t('run.cancelRun')}
            </button>
          )}
          {FINAL_RUN_STATUS.has(run.status) && (
            <button className="dtl-btn dtl-btn--secondary" data-tour="runs.rerun" onClick={() => setRerun({ fromStep: null })}>
              <Icon name="replay" size={18} /> {t('run.runAgain')}
            </button>
          )}
          {/* The workspace follows the run live; a refresh button would only repeat that. */}
          {!embedded && (
            <button className="dtl-btn dtl-btn--secondary wv-icon-btn dh-icon-btn" onClick={() => loadRun(false)} title={t('common:actions.refresh')} aria-label={t('common:actions.refresh')}>
              <Icon name="refresh" size={18} />
            </button>
          )}
        </>}
        facts={[
          !embedded && {
            key: 'id',
            icon: 'tag',
            label: t('run.info.runId'),
            mono: true,
            value: (
              <button type="button" className="wv-copy" title={t('run.info.copyTitle', { id: run.id })} onClick={() => copyRunId(run.id)}>
                <code className="wv-mono">{run.id?.substring(0, 8)}</code>
                <Icon name={copiedId ? 'check' : 'content_copy'} size={13} />
              </button>
            ),
          },
          {
            key: 'trigger',
            icon: 'bolt',
            label: t('run.info.triggeredBy'),
            value: run.triggerReason || <span className="dh-muted">{t('run.info.notRecorded')}</span>,
            title: run.triggerReason || undefined,
          },
          run.scheduledAt && { key: 'scheduled', icon: 'event', label: t('run.info.scheduledFor'), value: formatDate(run.scheduledAt) },
          { key: 'started', icon: 'play_circle', label: t('run.info.started'), value: run.startTime ? formatDate(run.startTime) : '—' },
          {
            key: 'ended',
            icon: 'timer',
            label: run.endTime ? t('run.info.ended') : t('common:fields.duration'),
            value: run.endTime ? formatDate(run.endTime) : (run.durationMs ? formatDurationMs(run.durationMs) : '—'),
            sub: run.endTime && run.durationMs ? formatDurationMs(run.durationMs) : null,
          },
          run.rerunOfRunId && {
            key: 'rerun',
            icon: 'replay',
            label: t('run.info.rerunOf'),
            mono: true,
            value: <Link to={`/workflows/${id}/runs/${run.rerunOfRunId}`} className="wv-link">{run.rerunOfRunId.substring(0, 8)}</Link>,
          },
          run.input != null && {
            key: 'input',
            icon: 'input',
            label: t('run.info.input'),
            mono: true,
            wide: true,
            title: JSON.stringify(run.input, null, 2),
            value: JSON.stringify(run.input),
          },
        ]}
      />

      {run.parentRunId && <ParentRunBanner run={run} />}

      {run.error && (
        <div className="wv-callout is-bad wv-run-error" role="alert">
          <Icon name="error" size={16} />
          <div><b>{t('common:fields.error')}</b><br />{run.error}</div>
        </div>
      )}

      <div className="wv-run-grid">
        <div className="wv-col">
          {/* Steps: on a time axis, as the flow, or as a table */}
          <div className="wv-card">
            <div className="wv-card-h">
              <h3>{tv('run.steps')}</h3>
              <div className="wv-seg" role="group" aria-label={tv('run.viewLabel')}>
                {VIEWS.map(key => (
                  <button key={key} type="button" className={view === key ? 'on' : ''} aria-pressed={view === key} onClick={() => changeView(key)}>
                    {tv(`run.views.${key}`)}
                  </button>
                ))}
              </div>
            </div>

            {view === 'gantt' && (
              <RunTimeline
                run={run}
                colorOf={colorOf}
                labelOf={labelOf}
                selectedStepId={selectedStep?.id ?? null}
                onSelect={selectStep}
              />
            )}

            {view === 'flow' && (
              run.steps?.length > 0
                ? (
                  <div className="wv-flow">
                    <WorkflowCanvas
                      steps={run.steps || []}
                      edges={run.edges || []}
                      stepRuns={run.stepRuns || []}
                      selectedStepId={selectedStep?.id ?? null}
                      onStepClick={handleStepClick}
                      height={480}
                    />
                  </div>
                )
                : <div className="wv-empty">{tv('detail.noSteps')}</div>
            )}

            {view === 'list' && (
              <div className="wv-table-scroll">
                <table className="wv-table">
                  <thead>
                    <tr>
                      <th className="is-tight">#</th>
                      <th>{t('detail.stepsTable.step')}</th>
                      <th className="is-tight">{t('common:fields.status')}</th>
                      <th className="is-tight">{t('common:fields.startedAt')}</th>
                      <th className="is-tight">{t('common:fields.duration')}</th>
                      <th className="is-tight">{t('run.stepRuns.retries')}</th>
                      <th>{t('common:fields.error')}</th>
                      <th className="is-actions">{t('common:fields.actions')}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {sortedStepRuns.map(step => (
                      // The row opens the step in the panel beside the table; the link at the end
                      // goes to the execution behind it, where there is one.
                      <tr
                        key={step.id}
                        className={'is-clickable' + (step.workflowStepId === selectedStep?.id ? ' is-selected' : '')}
                        onClick={() => selectStep(step.workflowStepId)}
                        onKeyDown={(e) => {
                          if (e.key === 'Enter' || e.key === ' ') {
                            e.preventDefault()
                            selectStep(step.workflowStepId)
                          }
                        }}
                        tabIndex={0}
                        aria-label={step.stepName}
                      >
                        <td className="is-tight wv-dim">{step.order ?? '-'}</td>
                        <td>
                          {/* The job runs the step, so it belongs with its name rather than in a
                              column of its own. */}
                          <span className="wv-cell-primary">{step.stepName}</span>
                          {hasJob(step) ? (
                            <Link to={`/jobs/${step.jobId}`} className="wv-cell-sub" onClick={(e) => e.stopPropagation()}>
                              {step.jobDisplayName || step.jobId.substring(0, 8)}
                            </Link>
                          ) : step.eventName ? (
                            <span className="wv-cell-sub">{t('run.stepRuns.event', { name: step.eventName })}{step.port ? ` · ${step.port}` : ''}</span>
                          ) : step.iterations?.length > 0 ? (
                            <span className="wv-cell-sub">
                              {(p => t(p.failed ? 'run.stepRuns.itemsEndedFailed' : 'run.stepRuns.itemsEnded', { done: p.done, total: p.total, failed: p.failed }))(iterationProgress(step.iterations))}
                            </span>
                          ) : step.childRunId ? (
                            <Link to={runPath(stepById.get(step.workflowStepId)?.config?.workflowId, step.childRunId)} className="wv-cell-sub" onClick={e => e.stopPropagation()}>
                              {t('run.stepRuns.startedRun', { id: step.childRunId.substring(0, 8) })}
                            </Link>
                          ) : nodeTypeById.get(step.workflowStepId) === APPROVAL && (
                            <span className="wv-cell-sub">{t('run.stepRuns.approval')}{step.port ? ` · ${step.port}` : ''}</span>
                          )}
                        </td>
                        <td className="is-tight"><StepStatusBadge color={colorOf(step)} label={labelOf(step)} /></td>
                        <td className="is-tight">{step.startTime ? formatDate(step.startTime) : <span className="wv-dim">—</span>}</td>
                        <td className="is-tight">{step.durationMs ? formatDurationMs(step.durationMs) : <span className="wv-dim">—</span>}</td>
                        <td className="is-tight">{step.retryCount > 0 ? step.retryCount : <span className="wv-dim">—</span>}</td>
                        <td className="wv-error-cell" title={step.error || undefined}>{step.error || <span className="wv-dim">—</span>}</td>
                        <td className="is-actions" onClick={(e) => e.stopPropagation()}>
                          {step.occurrenceId ? (
                            <TableActions>
                              <ActionButton
                                intent="primary"
                                icon="open_in_new"
                                title={t('run.stepRuns.openExecution')}
                                to={`/occurrences/${step.occurrenceId}`}
                              />
                            </TableActions>
                          ) : <span className="wv-dim">—</span>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {/* Items of a ForEach step */}
          {loopStep && loopRun && (
            <div className="wv-card wv-foreach">
              <div className="wv-card-h">
                <h3><Icon name="repeat" size={16} /> {tv('items.title', { step: loopStep.stepName || t('run.unnamedStep') })}</h3>
                <StepStatusBadge color={colorOf(loopRun)} label={labelOf(loopRun)} />
              </div>
              <ForEachPanel step={loopStep} stepRun={loopRun} />
            </div>
          )}

          {/* Files the steps wrote; nothing is shown while there are none. */}
          <FileList
            workflowRunId={run.id}
            refreshKey={run.status}
            stepNames={Object.fromEntries((run.steps ?? []).map(s => [s.id, s.stepName || t('run.unnamedStep')]))}
            title={translate('files:runTitle')}
          />
        </div>

        {/* The selected step */}
        <aside className="wv-card wv-aside" aria-label={tv('run.panelLabel')}>
          <div className="wv-card-h">
            <h3>{selectedStep ? (selectedStep.stepName || t('run.unnamedStep')) : tv('run.panelTitle')}</h3>
            {selectedStep && (
              <span className="wv-actions">
                {selectedRun && <StepStatusBadge color={colorOf(selectedRun)} label={labelOf(selectedRun)} />}
                <button
                  type="button"
                  className="wv-close"
                  onClick={() => setSelectedStep(null)}
                  title={t('run.inspector.clearSelection')}
                  aria-label={t('run.inspector.clearSelection')}
                >
                  <Icon name="close" size={16} />
                </button>
              </span>
            )}
          </div>

          <div className="wv-card-b">
            {!selectedStep ? (
              <>
                <div className="wv-muted">{t('run.logs.selectStep')}</div>
                {colorCounts.size > 0 && (
                  <div className="wv-counts">
                    {[...colorCounts].map(([color, count]) => (
                      <span key={color} className={`wv-badge is-${STEP_TONE[color] ?? 'idle'}`}>
                        {count} · {t(`stepStatus.${color}`)}
                      </span>
                    ))}
                  </div>
                )}
              </>
            ) : (
              <>
                {(selectedRun?.childRunId || (canSendEvents && isWaitingForEvent(selectedRun)) || FINAL_RUN_STATUS.has(run.status) || selectedRun?.occurrenceId) && (
                  <div className="wv-aside-actions">
                    {selectedRun?.childRunId && (
                      <Link to={runPath(selectedStep.config?.workflowId, selectedRun.childRunId)} className="dtl-btn dtl-btn--secondary dtl-btn--sm" title={t('run.inspector.openChildRunTitle')}>
                        <Icon name="account_tree" size={14} /> {t('run.inspector.openChildRun')}
                      </Link>
                    )}
                    {canSendEvents && isWaitingForEvent(selectedRun) && (
                      <button className="dtl-btn dtl-btn--primary dtl-btn--sm" onClick={() => setEventFor(selectedRun)} title={t('run.inspector.sendEventTitle')}>
                        <Icon name="send" size={14} /> {t('sendEvent.title')}
                      </button>
                    )}
                    {FINAL_RUN_STATUS.has(run.status) && (
                      <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" data-tour="runs.rerun-from-step" onClick={() => setRerun({ fromStep: selectedStep })} title={t('run.inspector.runAgainFromHereTitle')}>
                        <Icon name="replay" size={14} /> {t('run.inspector.runAgainFromHere')}
                      </button>
                    )}
                    {selectedRun?.reusedFromOccurrenceId && (
                      <Link to={`/occurrences/${selectedRun.reusedFromOccurrenceId}`} className="dtl-btn dtl-btn--secondary dtl-btn--sm" title={t('run.inspector.keptResultTitle')}>
                        <Icon name="history" size={14} /> {t('run.inspector.keptResult')}
                      </Link>
                    )}
                    {canFixWithAi && selectedRun?.occurrenceId && !selectedRun?.reusedFromOccurrenceId && selectedRun.status === STEP_FAILED && selectedStep.key && (
                      <button
                        className="dtl-btn dtl-btn--secondary dtl-btn--sm"
                        data-tour="runs.fix-with-ai"
                        onClick={() => navigate(`/workflows/${run.workflowId ?? id}/builder`, { state: { aiFix: { occurrenceId: selectedRun.occurrenceId, stepKey: selectedStep.key } } })}
                        title={t('aiDraft:fixTitle')}
                      >
                        <Icon name="auto_awesome" size={14} /> {t('aiDraft:fix')}
                      </button>
                    )}
                    {selectedRun?.occurrenceId && !selectedRun?.reusedFromOccurrenceId && (
                      <Link to={`/occurrences/${selectedRun.occurrenceId}`} className="dtl-btn dtl-btn--secondary dtl-btn--sm">
                        <Icon name="open_in_new" size={14} /> {t('run.inspector.occurrence')}
                      </Link>
                    )}
                  </div>
                )}

                {selectedRun ? (
                  <dl className="wv-kv wv-kv--narrow">
                    <dt>{t('run.info.started')}</dt>
                    <dd>{selectedRun.startTime ? formatDate(selectedRun.startTime) : '—'}</dd>
                    <dt>{t('common:fields.duration')}</dt>
                    <dd>{selectedRun.durationMs ? formatDurationMs(selectedRun.durationMs) : '—'}</dd>
                    {selectedRun.retryCount > 0 && (
                      <>
                        <dt>{t('run.stepRuns.retries')}</dt>
                        <dd>{selectedRun.retryCount}</dd>
                      </>
                    )}
                    {hasJob(selectedRun) && (
                      <>
                        <dt>{t('detail.stepsTable.job')}</dt>
                        <dd><Link to={`/jobs/${selectedRun.jobId}`} className="wv-link">{selectedRun.jobDisplayName || selectedRun.jobId.substring(0, 8)}</Link></dd>
                      </>
                    )}
                    {selectedRun.port && (
                      <>
                        <dt>{tv('run.port')}</dt>
                        <dd className="wv-mono">{selectedRun.port}</dd>
                      </>
                    )}
                  </dl>
                ) : (
                  <div className="wv-muted">{t('run.logs.didNotRun')}</div>
                )}

                {selectedRun?.error && (
                  <div className="wv-callout is-bad"><div>{selectedRun.error}</div></div>
                )}

                {selectedRun && selectedStep.nodeType === WAIT_FOR_EVENT && selectedRun.eventName && <WaitDetails stepRun={selectedRun} />}

                {selectedRun && selectedStep.nodeType === SUB_WORKFLOW && <SubRunPanel step={selectedStep} stepRun={selectedRun} />}

                {selectedRun && selectedStep.nodeType === FOR_EACH && (
                  <div className="wv-muted">
                    {(p => tv('run.loopNote', { done: p.done, total: p.total }))(iterationProgress(selectedRun.iterations))}
                  </div>
                )}

                {selectedRun && selectedStep.nodeType === AGENT && (
                  <AgentRunPanel
                    stepRun={selectedRun}
                    onDecided={async approve => {
                      await showSuccess(approve ? t('run.toast.agentApproved') : t('run.toast.agentRefused'))
                      reloadSoon()
                    }}
                  />
                )}

                {selectedRun && selectedStep.nodeType === APPROVAL && (
                  <RunApprovalPanel
                    step={selectedStep}
                    stepRun={selectedRun}
                    approval={approvals.get(selectedStep.key) ?? null}
                    onAnswered={async approved => {
                      notifyApprovalsChanged()
                      await showSuccess(approved ? t('run.toast.approved') : t('run.toast.rejected'))
                      reloadSoon()
                    }}
                  />
                )}

                {selectedRun && (
                  <div>
                    <div className="wv-label">{t('run.tabs.logs')}</div>
                    <div className="wv-console">
                      {!selectedRun.occurrenceId
                        ? <div className="wv-empty">{t('run.logs.noJob')}</div>
                        : stepLogs.loading
                          ? <div className="wv-empty">{t('run.logs.loading')}</div>
                          : stepLogs.error
                            ? <div className="wv-empty">{stepLogs.error}</div>
                            : stepLogs.lines.length === 0
                              ? <div className="wv-empty">{t('run.logs.empty')}</div>
                              : stepLogs.lines.map((line, index) => (
                                <div key={line.id ?? index} className={`wfr-log-line wfr-log-line--${(line.level || 'information').toLowerCase()}`}>
                                  <span className="wfr-log-time" title={line.timestamp ? formatDate(line.timestamp) : undefined}>{line.timestamp ? formatTimeIntl(parseApiInstant(line.timestamp)) : ''}</span>
                                  <span className="wfr-log-level">{line.level}</span>
                                  <span className="wfr-log-message">{line.message}</span>
                                </div>
                              ))}
                    </div>
                  </div>
                )}

                {selectedRun?.outputData && (
                  <div>
                    <div className="wv-label">{tv('run.output')}</div>
                    <JsonView key={selectedRun.id} data={selectedRun.outputData} name="output" maxHeight={360} collapsible />
                  </div>
                )}
              </>
            )}
          </div>
        </aside>
      </div>

      {rerun && (
        <RerunDialog
          run={run}
          fromStep={rerun.fromStep}
          onClose={() => setRerun(null)}
          onDone={newRunId => {
            setRerun(null)
            if (newRunId) navigate(`/workflows/${id}/runs/${newRunId}`)
          }}
        />
      )}

      {eventFor && (
        <SendEventDialog
          stepRun={eventFor}
          onClose={() => setEventFor(null)}
          onSent={async received => {
            setEventFor(null)
            await showSuccess(t('run.toast.eventReceived', { count: received }))
            reloadSoon()
          }}
        />
      )}

      {rescheduling && (
        <RescheduleRunModal
          run={run}
          onClose={() => setRescheduling(false)}
          onRescheduled={() => {
            setRescheduling(false)
            loadRun(false)
          }}
        />
      )}

      <Modal {...modalProps} />
    </div>
  )
}

export default WorkflowRunDetail

import { useState, useEffect, useCallback, useRef } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import workflowService from '../../services/workflowService'
import occurrenceService from '../../services/occurrenceService'
import signalRService from '../../services/signalRService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import RescheduleRunModal from './RescheduleRunModal'
import RerunDialog from './RerunDialog'
import SendEventDialog from './SendEventDialog'
import { WAIT_FOR_EVENT, isWaitingForEvent, wakeDescription, waitOutcome } from './workflowEvents'
import { APPROVAL, approvalsByStepKey, isWaitingNode } from './approvals'
import RunApprovalPanel from './RunApprovalPanel'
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
import CollapsibleSection from '../../components/CollapsibleSection'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
import './WorkflowRunDetail.css'
import { SkeletonDetail } from '../../components/Skeleton'

const workflowStatusColors = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'cancelled', 5: 'partial' }
const stepStatusColors = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'skipped', 5: 'cancelled', 6: 'delayed' }

/** The statuses of step runs in words, by status. */
const stepStatusLabels = () => Object.fromEntries(Object.entries(stepStatusColors).map(([status, key]) => [status, translate(`workflows:stepStatus.${key}`)]))

const EMPTY_GUID = '00000000-0000-0000-0000-000000000000'

// Nodes without a job report an empty job id.
const hasJob = (stepRun) => !!stepRun.jobId && stepRun.jobId !== EMPTY_GUID

const FINAL_RUN_STATUS = new Set([2, 3, 4, 5])   // Completed, Failed, Cancelled, PartiallyCompleted
const STEP_RUNNING = 1

// SignalR reports steps that are on a worker. While it does, the page is only reloaded this
// often as a safety net.
const SAFETY_RELOAD_MS = 30000
const TICK_MS = 5000

/**
 * The engine's own decisions (a condition taken, a step skipped or delayed, an event received,
 * the run finishing) send no event. They can only be happening while no step is on a worker; a
 * node that waits for an event runs on none.
 */
function waitsForEngine(run) {
  return !isScheduledForLater(run) && !(run.stepRuns ?? []).some(step => step.status === STEP_RUNNING && step.occurrenceId)
}

/** The status of a step run in words: a node that waits for an event or an answer is not "running". */
const agentWaits = (stepRun) => stepRun?.agent?.awaitingApproval?.length > 0
const stepStatusLabel = (stepRun, nodeType) => isWaitingNode(stepRun, nodeType)
  ? translate(nodeType === APPROVAL ? 'workflows:stepStatus.awaitingApproval' : 'workflows:stepStatus.waiting')
  : agentWaits(stepRun) ? translate('workflows:stepStatus.awaitingDecision') : stepStatusLabels()[stepRun.status]
const stepStatusColor = (stepRun, nodeType) => isWaitingNode(stepRun, nodeType) || agentWaits(stepRun) ? 'waiting' : stepStatusColors[stepRun.status]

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

function WorkflowRunDetail() {
  const { t } = useTranslation('workflows')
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
  // The approvals of this run that the user may answer, by step key.
  const [approvals, setApprovals] = useState(new Map())

  // DAG'da seçili adım ve o adımın logları. Bir adım patladığında logu görmek için
  // ayrı bir sayfaya gitmek gerekiyordu; asıl aranan şey oysa bu gereksiz bir sıçrama.
  const [selectedStep, setSelectedStep] = useState(null)
  const [panelTab, setPanelTab] = useState('timeline')
  const [stepLogs, setStepLogs] = useState({ loading: false, lines: [], error: null })

  const runRef = useRef(null)
  const loadSeqRef = useRef(0)
  const shownSeqRef = useRef(0)
  const lastLoadRef = useRef(0)
  const reloadTimerRef = useRef(null)
  const { modalProps, showConfirm, showSuccess, showError } = useModal()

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
    setPanelTab('logs')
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

  // Several steps often change together; they share one reload.
  const reloadSoon = useCallback(() => {
    if (reloadTimerRef.current) return

    reloadTimerRef.current = setTimeout(() => {
      reloadTimerRef.current = null
      loadRun(false)
    }, 1000)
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

    return () => {
      offCreated()
      offUpdated()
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

  return (
    <div className="page wfr-page">
      {/* Header */}
      <div className="dtl-header">
        <div className="dtl-header-left">
          <Link to={`/workflows/${id}`} className="dtl-back" title={t('run.back')}>
            <Icon name="arrow_back" size={24} />
          </Link>
          <div className="dtl-title">
            <h1>
              <Icon name="play_circle" size={28} />
              {run.workflowName || t('run.defaultTitle')}
              <span className={`wfr-status-badge wfr-status-${workflowStatusColors[run.status]}`}>
                {workflowStatusColors[run.status] ? t(`runStatus.${workflowStatusColors[run.status]}`) : undefined}
              </span>
              {signalRActive && (
                <span className="wfr-live-badge" title={t('run.liveTitle')}>
                  <Icon name="sensors" size={14} /> {t('run.live')}
                </span>
              )}
            </h1>
          </div>
        </div>
        <div className="dtl-actions">
          {isScheduledForLater(run) && (
            <button className="dtl-btn dtl-btn--secondary" onClick={() => setRescheduling(true)}>
              <Icon name="schedule" size={18} /> {t('reschedule.action')}
            </button>
          )}
          {(run.status === 0 || run.status === 1) && (
            <button className="dtl-btn dtl-btn--danger" onClick={handleCancelRun}>
              <Icon name="cancel" size={18} /> {t('run.cancelRun')}
            </button>
          )}
          {FINAL_RUN_STATUS.has(run.status) && (
            <button className="dtl-btn dtl-btn--secondary" onClick={() => setRerun({ fromStep: null })}>
              <Icon name="replay" size={18} /> {t('run.runAgain')}
            </button>
          )}
          <button className="dtl-btn dtl-btn--secondary" onClick={() => loadRun(false)}>
            <Icon name="refresh" size={18} /> {t('common:actions.refresh')}
          </button>
        </div>
      </div>

      {/*
       * One horizontal band of facts, spanning the page.
       *
       * Two things were being said twice and both have gone. Status was a badge beside the
       * title and a card of its own; the workflow name was the title and a third fact under
       * it. What is left is what the header could not already tell you, spread across the
       * width instead of crowded into the left third with the rest of the row empty.
       *
       * Run id leads, because it is the value that gets pasted into a query or a ticket -
       * shown short, copied whole.
       */}
      {run.parentRunId && <ParentRunBanner run={run} />}

      <div className="wfr-info-grid">
        <div className="wfr-info-card">
          <label>{t('run.info.runId')}</label>
          <button
            type="button"
            className="wfr-copy-id"
            title={t('run.info.copyTitle', { id: run.id })}
            onClick={() => copyRunId(run.id)}
          >
            <code>{run.id?.substring(0, 8)}…</code>
            <Icon name={copiedId ? 'check' : 'content_copy'} size={13} />
          </button>
        </div>
        <div className="wfr-info-card">
          <label>{t('run.info.triggeredBy')}</label>
          <span>{run.triggerReason || t('run.info.notRecorded')}</span>
        </div>
        {run.scheduledAt && (
          <div className="wfr-info-card">
            <label>{t('run.info.scheduledFor')}</label>
            <span>{formatDate(run.scheduledAt)}</span>
          </div>
        )}
        <div className="wfr-info-card">
          <label>{t('run.info.started')}</label>
          <span>{run.startTime ? formatDate(run.startTime) : '—'}</span>
        </div>
        <div className="wfr-info-card">
          <label>{t('run.info.ended')}</label>
          <span>{run.endTime ? formatDate(run.endTime) : '—'}</span>
        </div>
        <div className="wfr-info-card">
          <label>{t('common:fields.duration')}</label>
          <span>{run.durationMs ? formatDurationMs(run.durationMs) : '—'}</span>
        </div>
        <div className="wfr-info-card">
          <label>{t('run.info.version')}</label>
          <span>v{run.workflowVersion}</span>
        </div>
        {run.rerunOfRunId && (
          <div className="wfr-info-card">
            <label>{t('run.info.rerunOf')}</label>
            <Link to={`/workflows/${id}/runs/${run.rerunOfRunId}`}><code>{run.rerunOfRunId.substring(0, 8)}…</code></Link>
          </div>
        )}
        {run.input != null && (
          <div className="wfr-info-card wfr-info-input">
            <label>{t('run.info.input')}</label>
            <code title={JSON.stringify(run.input, null, 2)}>{JSON.stringify(run.input)}</code>
          </div>
        )}
        {run.error && (
          <div className="wfr-info-card wfr-info-error">
            <label>{t('common:fields.error')}</label>
            <span>{run.error}</span>
          </div>
        )}
      </div>

      {/* DAG Visualization */}
      {run.steps && run.steps.length > 0 && (
        <CollapsibleSection
          className="wfr-dag-section"
          storageKey="milvaion.workflowRun.dagOpen"
          icon="schema"
          title={t('detail.sections.dag')}
          actions={signalRActive && (
            <span className="wfr-dag-live-indicator">
              <Icon name="sensors" size={16} /> {t('run.realtime')}
            </span>
          )}
        >
          <WorkflowCanvas
            steps={run.steps || []}
            edges={run.edges || []}
            stepRuns={run.stepRuns || []}
            selectedStepId={selectedStep?.id ?? null}
            onStepClick={handleStepClick}
            height={480}
          />

          <div className="wfr-step-inspector">
            <div className="wfr-step-inspector-header">
              <div className="wfr-step-inspector-title">
                <div className="wfr-panel-tabs" role="tablist">
                  <button
                    type="button"
                    role="tab"
                    aria-selected={panelTab === 'timeline'}
                    className={panelTab === 'timeline' ? 'is-active' : ''}
                    onClick={() => setPanelTab('timeline')}
                  >
                    <Icon name="view_timeline" size={15} /> {t('run.tabs.timeline')}
                  </button>
                  <button
                    type="button"
                    role="tab"
                    aria-selected={panelTab === 'logs'}
                    className={panelTab === 'logs' ? 'is-active' : ''}
                    onClick={() => setPanelTab('logs')}
                  >
                    <Icon name="terminal" size={15} /> {t('run.tabs.logs')}
                  </button>
                </div>
                {selectedStep && <strong>{selectedStep.stepName || t('run.unnamedStep')}</strong>}
                {selectedRun && (
                  <span className={`wfr-status-badge wfr-status-${stepStatusColor(selectedRun, selectedStep?.nodeType)}`}>
                    {stepStatusLabel(selectedRun, selectedStep?.nodeType)}
                  </span>
                )}
              </div>

              {selectedStep && (
                <div className="wfr-step-inspector-actions">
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
                    <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => setRerun({ fromStep: selectedStep })} title={t('run.inspector.runAgainFromHereTitle')}>
                      <Icon name="replay" size={14} /> {t('run.inspector.runAgainFromHere')}
                    </button>
                  )}
                  {selectedRun?.reusedFromOccurrenceId && (
                    <Link to={`/occurrences/${selectedRun.reusedFromOccurrenceId}`} className="dtl-btn dtl-btn--secondary dtl-btn--sm" title={t('run.inspector.keptResultTitle')}>
                      <Icon name="history" size={14} /> {t('run.inspector.keptResult')}
                    </Link>
                  )}
                  {selectedRun?.occurrenceId && !selectedRun?.reusedFromOccurrenceId && (
                    <Link
                      to={`/occurrences/${selectedRun.occurrenceId}`}
                      className="dtl-btn dtl-btn--secondary dtl-btn--sm"
                    >
                      <Icon name="open_in_new" size={14} /> {t('run.inspector.occurrence')}
                    </Link>
                  )}
                  <button
                    className="wfr-step-inspector-close"
                    onClick={() => setSelectedStep(null)}
                    title={t('run.inspector.clearSelection')}
                    aria-label={t('run.inspector.clearSelection')}
                  >
                    <Icon name="close" size={16} />
                  </button>
                </div>
              )}
            </div>

            {panelTab === 'timeline' ? (
              <RunTimeline
                run={run}
                statusLabels={stepStatusLabels()}
                statusColors={stepStatusColors}
                selectedStepId={selectedStep?.id ?? null}
                onSelect={stepId => setSelectedStep(run.steps.find(s => s.id === stepId) ?? null)}
              />
            ) : (
              <>
                {selectedRun?.error && (
                  <div className="wfr-step-inspector-error">{selectedRun.error}</div>
                )}

                {selectedRun && selectedStep?.nodeType === WAIT_FOR_EVENT && selectedRun.eventName && <WaitDetails stepRun={selectedRun} />}

                {selectedRun && selectedStep?.nodeType === SUB_WORKFLOW && <SubRunPanel step={selectedStep} stepRun={selectedRun} />}

                {selectedRun && selectedStep?.nodeType === FOR_EACH && <ForEachPanel step={selectedStep} stepRun={selectedRun} />}

                {selectedRun && selectedStep?.nodeType === AGENT && (
                  <AgentRunPanel
                    stepRun={selectedRun}
                    onDecided={async approve => {
                      await showSuccess(approve ? t('run.toast.agentApproved') : t('run.toast.agentRefused'))
                      reloadSoon()
                    }}
                  />
                )}

                {selectedRun && selectedStep?.nodeType === APPROVAL && (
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

                <div className="wfr-step-inspector-logs">
                  {!selectedStep
                    ? <span className="wfr-step-inspector-empty">{t('run.logs.selectStep')}</span>
                    : !selectedRun
                      ? <span className="wfr-step-inspector-empty">{t('run.logs.didNotRun')}</span>
                      : !selectedRun.occurrenceId
                        ? <span className="wfr-step-inspector-empty">{t('run.logs.noJob')}</span>
                      : stepLogs.loading
                        ? <span className="wfr-step-inspector-empty">{t('run.logs.loading')}</span>
                        : stepLogs.error
                          ? <span className="wfr-step-inspector-empty">{stepLogs.error}</span>
                          : stepLogs.lines.length === 0
                            ? <span className="wfr-step-inspector-empty">{t('run.logs.empty')}</span>
                            : stepLogs.lines.map((line, index) => (
                              <div key={line.id ?? index} className={`wfr-log-line wfr-log-line--${(line.level || 'information').toLowerCase()}`}>
                                <span className="wfr-log-time">{line.timestamp ? formatDate(line.timestamp) : ''}</span>
                                <span className="wfr-log-level">{line.level}</span>
                                <span className="wfr-log-message">{line.message}</span>
                              </div>
                            ))}
                </div>

                {selectedRun?.outputData && (
                  <div className="wfr-step-inspector-output">
                    <JsonView key={selectedRun.id} data={selectedRun.outputData} name="output" maxHeight={360} collapsible />
                  </div>
                )}
              </>
            )}
          </div>
        </CollapsibleSection>
      )}

      {/* Step Runs */}
      <CollapsibleSection
        className="wfr-steps-section"
        storageKey="milvaion.workflowRun.stepRunsOpen"
        icon="layers"
        title={t('run.stepRuns.title', { total: run.stepRuns?.length || 0 })}
      >
        <div className="wfr-table-container mv-table-wrap">
          <table className="mv-table">
            <thead>
              <tr>
                <th className="mv-col-tight">#</th>
                <th>{t('detail.stepsTable.step')}</th>
                <th className="mv-col-tight">{t('common:fields.status')}</th>
                <th className="mv-col-tight">{t('common:fields.startedAt')}</th>
                <th className="mv-col-tight">{t('common:fields.duration')}</th>
                <th className="mv-col-tight">{t('run.stepRuns.retries')}</th>
                <th>{t('common:fields.error')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {[...(run.stepRuns || [])].sort((a, b) => (a.order ?? 0) - (b.order ?? 0)).map(step => (
                /*
                 * The row opens the execution behind the step - the thing anyone reading
                 * this table is on their way to. Only when there is one: a step that was
                 * skipped, or that never got as far as being dispatched, has no
                 * occurrence, and a row that looks clickable and does nothing is worse
                 * than one that plainly is not.
                 */
                <tr
                  key={step.id}
                  className={'mv-table-row' + (step.occurrenceId ? ' is-clickable' : '')}
                  onClick={step.occurrenceId ? () => navigate(`/occurrences/${step.occurrenceId}`) : undefined}
                  onKeyDown={step.occurrenceId ? (e) => {
                    // Keyboard parity: what the mouse can do here, Enter and Space can too.
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault()
                      navigate(`/occurrences/${step.occurrenceId}`)
                    }
                  } : undefined}
                  tabIndex={step.occurrenceId ? 0 : undefined}
                  role={step.occurrenceId ? 'link' : undefined}
                  aria-label={step.occurrenceId ? t('run.stepRuns.openExecutionFor', { name: step.stepName }) : undefined}
                >
                  <td className="mv-col-tight">{step.order ?? '-'}</td>
                  <td>
                    {/* The job runs the step, so it belongs with its name rather than in
                        a column of its own. The row goes to the execution, this link goes
                        to the job definition - two destinations, so the inner one stops
                        the row handler. */}
                    <span className="mv-table-primary">{step.stepName}</span>
                    {hasJob(step) ? (
                      <Link
                        to={`/jobs/${step.jobId}`}
                        className="mv-table-muted"
                        onClick={(e) => e.stopPropagation()}
                      >
                        {step.jobDisplayName || step.jobId.substring(0, 8)}
                      </Link>
                    ) : step.eventName ? (
                      <span className="mv-table-muted">{t('run.stepRuns.event', { name: step.eventName })}{step.port ? ` · ${step.port}` : ''}</span>
                    ) : step.iterations?.length > 0 ? (
                      <span className="mv-table-muted">
                        {(p => t(p.failed ? 'run.stepRuns.itemsEndedFailed' : 'run.stepRuns.itemsEnded', { done: p.done, total: p.total, failed: p.failed }))(iterationProgress(step.iterations))}
                      </span>
                    ) : step.childRunId ? (
                      <Link to={runPath(stepById.get(step.workflowStepId)?.config?.workflowId, step.childRunId)} className="mv-table-muted" onClick={e => e.stopPropagation()}>
                        {t('run.stepRuns.startedRun', { id: step.childRunId.substring(0, 8) })}
                      </Link>
                    ) : nodeTypeById.get(step.workflowStepId) === APPROVAL && (
                      <span className="mv-table-muted">{t('run.stepRuns.approval')}{step.port ? ` · ${step.port}` : ''}</span>
                    )}
                  </td>
                  <td className="mv-col-tight">
                    <span className={`wfr-status-badge wfr-status-${stepStatusColor(step, nodeTypeById.get(step.workflowStepId))}`}>
                      {stepStatusLabel(step, nodeTypeById.get(step.workflowStepId))}
                    </span>
                  </td>
                  <td className="mv-col-tight">
                    {step.startTime ? formatDate(step.startTime) : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="mv-col-tight">
                    {step.durationMs
                      ? <span className="mv-duration-text">{formatDurationMs(step.durationMs)}</span>
                      : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="mv-col-tight">
                    {step.retryCount > 0 ? step.retryCount : <span className="mv-table-dim">—</span>}
                  </td>
                  <td className="wfr-error-cell">{step.error || <span className="mv-table-dim">—</span>}</td>
                  {/* The row already navigates. This stays because it is a real link:
                      middle click and "open in new tab" work here and cannot work on a
                      row handler. */}
                  <td className="mv-table-actions" onClick={(e) => e.stopPropagation()}>
                    {step.occurrenceId ? (
                      <TableActions>
                        <ActionButton
                          intent="primary"
                          icon="open_in_new"
                          title={t('run.stepRuns.openExecution')}
                          to={`/occurrences/${step.occurrenceId}`}
                        />
                      </TableActions>
                    ) : <span className="mv-table-dim">—</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </CollapsibleSection>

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

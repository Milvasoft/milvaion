import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link, Navigate, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import workflowService from '../../../services/workflowService'
import signalRService from '../../../services/signalRService'
import Icon from '../../../components/Icon'
import Modal from '../../../components/Modal'
import { useModal } from '../../../hooks/useModal'
import useLocalStorageState from '../../../hooks/useLocalStorageState'
import usePresence from '../../../hooks/usePresence'
import TriggerWorkflowModal from '../../../components/TriggerWorkflowModal'
import { triggerResultModal } from '../../../components/TriggerResult'
import { formatDate, formatDurationMs } from '../../../utils/dateUtils'
import { getApiErrorMessage } from '../../../utils/errorUtils'
import { userCan } from '../../../utils/permissions'
import WorkflowBuilder from '../WorkflowBuilder/WorkflowBuilder'
import WorkflowRunDetail from '../WorkflowRunDetail'
import WorkflowTriggers from '../WorkflowTriggers'
import VersionHistory from '../VersionHistory'
import WorkflowDiffView from '../WorkflowDiffView'
import { parseVersions } from '../workflowView'
import { RelativeTime, RunStatusBadge } from '../WorkflowViewParts'
import { DOCK_TABS, isRunsMode, lastStartedRun, pickDockTab, workspacePaths } from './workspace'
import LastRunPanel from './LastRunPanel'
import StepPalette from './StepPalette'
import { DOCK_CLAIM_EVENT } from '../WorkflowBuilder/nodeDrag'
import ProblemsPanel from './ProblemsPanel'
import RunLogsPanel from './RunLogsPanel'
import '../WorkflowDetail.css'
import '../WorkflowView.css'
import './WorkflowWorkspace.css'

const REFRESH_SECONDS = 10

// While the last run is going, it is read this often: the canvas and the dock follow it.
const LIVE_POLL_MS = 1500
const FINAL_RUN_STATUS = new Set([2, 3, 4, 5])   // Completed, Failed, Cancelled, PartiallyCompleted
const RUNS_SHOWN = 30

/** A run as a row of the run list: status, when, how long. */
function RunItem({ run, active, to }) {
  const { t } = useTranslation('workflows')

  return (
    <Link to={to} className={'wsx-run' + (active ? ' is-active' : '')} aria-current={active ? 'page' : undefined}>
      <div className="wsx-run-top">
        <RunStatusBadge status={run.status} />
        <code className="wsx-mono">{run.id.substring(0, 8)}</code>
      </div>
      <div className="wsx-run-sub">
        {run.startTime ? <RelativeTime value={run.startTime} /> : run.scheduledAt ? <span title={formatDate(run.scheduledAt)}><Icon name="schedule" size={12} /> {formatDate(run.scheduledAt)}</span> : '—'}
        <span>{run.durationMs ? formatDurationMs(run.durationMs) : ''}</span>
        <span className="wsx-dim">v{run.workflowVersion}</span>
      </div>
      <div className="wsx-run-reason" title={run.triggerReason || undefined}>{run.triggerReason || t('detail.runs.noReason')}</div>
    </Link>
  )
}

/**
 * The workspace: one screen for a workflow. The canvas edits it, the same place follows its
 * runs, and the dock under the canvas holds what used to be tabs of the detail page (runs,
 * triggers, versions). The pages it is made of are the classic ones, so everything they can
 * do is here too; this only puts them side by side.
 */
function WorkflowWorkspace() {
  const { t } = useTranslation('workflows')
  const { id, runId } = useParams()
  const navigate = useNavigate()
  const location = useLocation()
  const [searchParams, setSearchParams] = useSearchParams()
  const { modalProps, showConfirm, showError, showModal } = useModal()

  const runsMode = isRunsMode({ runId, mode: searchParams.get('mode') })
  const paths = useMemo(() => workspacePaths(id), [id])

  const [workflow, setWorkflow] = useState(null)
  const [actionsSlot, setActionsSlot] = useState(null)
  const [workflows, setWorkflows] = useState([])
  const [runs, setRuns] = useState(null)
  const [search, setSearch] = useState('')
  const [explorerOpen, setExplorerOpen] = useLocalStorageState('milvaion.workspace.explorer', true)
  const [dockOpen, setDockOpen] = useLocalStorageState('milvaion.workspace.dock', true)
  const [dockTab, setDockTab] = useState(() => pickDockTab(searchParams.get('tab')))
  // What would stop the canvas from being published, as the builder reports it.
  const [problems, setProblems] = useState([])
  // The dock's height in pixels once the user dragged it; null keeps the default.
  const [dockHeight, setDockHeight] = useLocalStorageState('milvaion.workspace.dockHeight', null)
  const [resizing, setResizing] = useState(false)
  const dockRef = useRef(null)
  const dragged = useRef(false)

  /**
   * Dragging the dock's tab row sizes it. It stays between a tab row plus a little content and the
   * canvas keeping some room; dragged almost down to the row it folds, and dragged up from folded it opens.
   * A press that does not move is a plain click, so the tabs and the arrow still work.
   */
  // The dock and a step's panel or the settings share the height; opening the dock closes them.
  const claimDock = () => window.dispatchEvent(new CustomEvent(DOCK_CLAIM_EVENT))

  // True while the dock is open but folded under a step's panel or the settings.
  const dockFolded = () => dockOpen && (dockRef.current?.getBoundingClientRect().height ?? 0) < 60

  const startDockResize = (event) => {
    if (event.button !== 0) return
    const dock = dockRef.current
    const main = dock?.parentElement
    if (!dock || !main) return

    const startY = event.clientY
    const startHeight = dock.getBoundingClientRect().height
    const maxHeight = main.getBoundingClientRect().height - 120
    dragged.current = false

    const onMove = (e) => {
      const delta = startY - e.clientY
      if (!dragged.current && Math.abs(delta) < 4) return
      if (!dragged.current) {
        dragged.current = true
        setResizing(true)
        if (delta > 0) claimDock()
      }
      const next = Math.round(Math.min(maxHeight, Math.max(0, startHeight + delta)))
      if (next < 90) {
        // Folded: it opens again at the height it had before this drag, not at the sliver it was dragged to.
        setDockOpen(false)
        setDockHeight(startHeight >= 90 ? Math.round(startHeight) : null)
      } else {
        setDockOpen(true)
        setDockHeight(next)
      }
    }

    const onUp = () => {
      window.removeEventListener('pointermove', onMove)
      window.removeEventListener('pointerup', onUp)
      window.removeEventListener('pointercancel', onUp)
      setResizing(false)
      // A drag released over the row ends with a click, which swallowClickAfterDrag eats; released
      // elsewhere there is none, so the flag is cleared after the click would have come.
      setTimeout(() => { dragged.current = false }, 0)
    }

    window.addEventListener('pointermove', onMove)
    window.addEventListener('pointerup', onUp)
    window.addEventListener('pointercancel', onUp)
  }

  // The click that ends a drag must not also switch the tab or fold the dock.
  const swallowClickAfterDrag = (event) => {
    if (!dragged.current) return
    dragged.current = false
    event.stopPropagation()
    event.preventDefault()
  }
  const [showTrigger, setShowTrigger] = useState(false)
  // Bumped to load the builder again, e.g. after a version was restored into the draft.
  const [builderKey, setBuilderKey] = useState(0)

  // Links of the classic pages land here with ?tab=versions and the like: open that dock tab.
  const tabParam = searchParams.get('tab')
  useEffect(() => {
    if (!tabParam) return

    setDockTab(pickDockTab(tabParam))
    setDockOpen(true)
    setSearchParams(prev => {
      const next = new URLSearchParams(prev)
      next.delete('tab')

      return next
    }, { replace: true })
  }, [tabParam, setDockOpen, setSearchParams])

  const loadWorkflow = useCallback(async () => {
    if (!id) return

    try {
      const response = await workflowService.getById(id)
      if (response?.isSuccess) setWorkflow(response.data)
    } catch (err) {
      console.error('Failed to load workflow:', err)
    }
  }, [id])

  const loadRuns = useCallback(async () => {
    if (!id) return

    try {
      const response = await workflowService.getRuns(id, { pageNumber: 1, rowCount: RUNS_SHOWN })
      setRuns(response?.data || [])
    } catch (err) {
      console.error('Failed to load runs:', err)
      setRuns(prev => prev ?? [])
    }
  }, [id])

  // The newest started run, read again and again until it ends. A run seen going on this page stays on the
  // canvas when it ends, so its outcome can be read there; an old one found on opening does not.
  const lastRun = lastStartedRun(runs)
  const lastRunId = lastRun?.id ?? null
  const lastRunStatus = lastRun?.status
  const [liveRun, setLiveRun] = useState(null)
  const [watchedRunId, setWatchedRunId] = useState(null)

  useEffect(() => {
    if (!lastRunId) {
      setLiveRun(null)
      return undefined
    }

    let active = true
    let timer

    const load = async () => {
      try {
        const detail = (await workflowService.getRunDetail(lastRunId))?.data ?? null
        if (!active) return

        setLiveRun(detail)

        if (detail && !FINAL_RUN_STATUS.has(detail.status)) {
          setWatchedRunId(lastRunId)
          timer = setTimeout(() => { load(); loadRuns() }, LIVE_POLL_MS)
        }
      } catch {
        if (active) timer = setTimeout(load, LIVE_POLL_MS * 2)
      }
    }

    load()

    // The engine says when a run of this workflow changed: read it then, not only on the next poll.
    let soon
    const offRun = signalRService.on('WorkflowRunUpdated', update => {
      if (update?.workflowId !== id) return
      clearTimeout(soon)
      soon = setTimeout(() => {
        if (update.runId === lastRunId) {
          clearTimeout(timer)
          load()
        } else loadRuns()
      }, 150)
    })
    signalRService.connect().catch(() => { /* polling still follows the run */ })

    return () => {
      active = false
      clearTimeout(timer)
      clearTimeout(soon)
      offRun()
    }
  }, [id, lastRunId, lastRunStatus, loadRuns])

  const runOverlay = liveRun && liveRun.id === watchedRunId ? liveRun : null

  // The dock's content fades out as it folds, as it came in.
  const [shownDockTab, dockLeaving] = usePresence(dockOpen ? dockTab : null, 200)

  useEffect(() => {
    setWorkflow(null)
    setRuns(null)
    loadWorkflow()
    loadRuns()

    const timer = setInterval(() => {
      loadWorkflow()
      loadRuns()
    }, REFRESH_SECONDS * 1000)

    return () => clearInterval(timer)
  }, [loadWorkflow, loadRuns])

  useEffect(() => {
    let active = true

    workflowService.getAll({ rowCount: 500 })
      .then(response => { if (active) setWorkflows(response?.data || []) })
      .catch(err => console.error('Failed to load workflows:', err))

    return () => { active = false }
  }, [id])

  const shownWorkflows = useMemo(() => {
    const needle = search.trim().toLocaleLowerCase()

    return needle ? workflows.filter(w => (w.name || '').toLocaleLowerCase().includes(needle)) : workflows
  }, [workflows, search])

  // Runs mode without a run: the newest one, or an empty state when there is none.
  if (runsMode && !runId && runs?.length) return <Navigate to={paths.run(runs[0].id)} replace />

  const compareVersion = async (version) => {
    try {
      const diff = (await workflowService.diff(id, String(version), 'published')).data
      await showModal({ title: t('detail.compare.title', { from: version, to: workflow.version }), message: <WorkflowDiffView diff={diff} />, type: 'info', className: 'wfd-diff-modal' })
    } catch (err) {
      await showError(getApiErrorMessage(err, t('detail.compare.failed')))
    }
  }

  const restoreVersion = async (version) => {
    const confirmed = await showConfirm(
      t(workflow.draft ? 'detail.restore.confirmReplace' : 'detail.restore.confirm', { version, current: workflow.version }),
      t('detail.restore.title'),
      t('detail.restore.action'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      await workflowService.restore(id, version)
      await loadWorkflow()
      setBuilderKey(k => k + 1)
      if (runsMode) navigate(paths.edit)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('detail.restore.failed')))
    }
  }

  const versions = workflow ? parseVersions(workflow.workflowVersions).filter(v => v.version) : []
  const canTrigger = !!workflow && userCan('WorkflowManagement.Trigger')

  const dockBody = () => {
    if (dockTab === 'lastRun') return <LastRunPanel run={lastRun} detail={liveRun?.id === lastRunId ? liveRun : null} runPath={paths.run} />
    if (dockTab === 'logs') return <RunLogsPanel run={lastRun} detail={liveRun?.id === lastRunId ? liveRun : null} runPath={paths.run} />
    if (dockTab === 'problems') return <ProblemsPanel problems={problems} />

    if (dockTab === 'runs') {
      if (runs === null) return <div className="wsx-empty">{t('detail.runs.loading')}</div>
      if (runs.length === 0) return <div className="wsx-empty">{t('detail.runs.empty')}</div>

      return (
        <table className="wv-table wsx-table">
          <thead>
            <tr>
              <th>{t('workspace.dock.run')}</th>
              <th>{t('workspace.dock.status')}</th>
              <th>{t('workspace.dock.started')}</th>
              <th>{t('workspace.dock.duration')}</th>
              <th>{t('workspace.dock.version')}</th>
            </tr>
          </thead>
          <tbody>
            {runs.map(run => (
              <tr key={run.id} className="is-clickable" onClick={() => navigate(paths.run(run.id))}>
                <td>
                  <Link to={paths.run(run.id)} className="wsx-mono" onClick={e => e.stopPropagation()}>{run.id.substring(0, 8)}</Link>
                  <span className="wsx-dim"> · {run.triggerReason || t('detail.runs.noReason')}</span>
                </td>
                <td><RunStatusBadge status={run.status} /></td>
                <td>{run.startTime ? formatDate(run.startTime) : run.scheduledAt ? formatDate(run.scheduledAt) : '—'}</td>
                <td>{run.durationMs ? formatDurationMs(run.durationMs) : '—'}</td>
                <td className="wsx-mono">v{run.workflowVersion}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )
    }

    if (dockTab === 'triggers') return <WorkflowTriggers workflowId={id} showConfirm={showConfirm} showError={showError} />

    if (!workflow) return <div className="wsx-empty">{t('detail.runs.loading')}</div>

    return (
      <>
        <p className="wsx-dock-note">{t('workspace.dock.versionsNote', { version: workflow.version })}</p>
        <VersionHistory versions={workflow.workflowVersions} onCompare={compareVersion} onRestore={restoreVersion} />
      </>
    )
  }

  // The mode tabs sit at the top of the stage: over the canvas in the editor, over the run in runs.
  const modeTabs = (
    <div className="wsx-seg" role="tablist" aria-label={t('workspace.modes')}>
      <Link role="tab" aria-selected={!runsMode} className={!runsMode ? 'is-on' : ''} to={id ? paths.edit : location.pathname}>
        <Icon name="edit" size={16} /> {t('workspace.edit')}
      </Link>
      {id ? (
        <Link role="tab" aria-selected={runsMode} className={runsMode ? 'is-on' : ''} to={runs?.length ? paths.run(runs[0].id) : paths.runs}>
          <Icon name="history" size={16} /> {t('workspace.runs')}
          {runs?.length > 0 && <span className="wsx-count">{runs.length}</span>}
        </Link>
      ) : (
        <span role="tab" aria-selected="false" aria-disabled="true" className="is-disabled" title={t('workspace.saveFirst')}>
          <Icon name="history" size={16} /> {t('workspace.runs')}
        </span>
      )}
    </div>
  )

  const tabCount = { runs: runs?.length ?? null, versions: workflow ? versions.length + 1 : null, problems: problems.length || null }

  return (
    <div className={'wsx' + (explorerOpen ? '' : ' wsx--no-explorer')}>
      <header className="wsx-top">
        <Link to="/workflows" className="wsx-icon-btn" title={t('workspace.allWorkflows')} aria-label={t('workspace.allWorkflows')}>
          <Icon name="arrow_back" size={20} />
        </Link>
        <button type="button" className="wsx-icon-btn" onClick={() => setExplorerOpen(open => !open)} aria-pressed={explorerOpen} title={t('workspace.toggleExplorer')} aria-label={t('workspace.toggleExplorer')}>
          <Icon name="left_panel_open" size={20} />
        </button>
        <div className="wsx-title">
          <Icon name="account_tree" size={18} />
          <span className="wsx-name">{id ? (workflow?.name ?? '…') : t('workspace.newWorkflow')}</span>
          {workflow && <span className="wv-badge is-accent">v{workflow.version}</span>}
          {workflow?.draft && <span className="wv-badge is-accent is-dashed">{t('detail.draft')}</span>}
          {workflow && !workflow.isActive && <span className="wv-badge is-idle">{t('workspace.inactive')}</span>}
        </div>

        {/* The builder's actions come here: one row above the canvas, not two. */}
        <div className="wsx-top-actions" ref={setActionsSlot} />

        <div className="wsx-top-right">
          {canTrigger && (
            <button type="button" className="dtl-btn dtl-btn--primary dtl-btn--sm" onClick={() => setShowTrigger(true)}>
              <Icon name="play_arrow" size={18} /> {t('workspace.run')}
            </button>
          )}
        </div>
      </header>

      {(
        <aside className="wsx-explorer" aria-label={t('workspace.explorer')} aria-hidden={!explorerOpen} inert={!explorerOpen}>
          {runsMode && id && (
            <section className="wsx-ex-section wsx-ex-runs">
              <div className="wsx-ex-head">
                <span>{t('workspace.runs')}</span>
                <button type="button" className="wsx-icon-btn wsx-icon-btn--sm" onClick={loadRuns} title={t('workspace.refresh')} aria-label={t('workspace.refresh')}>
                  <Icon name="refresh" size={16} />
                </button>
              </div>
              <div className="wsx-ex-list">
                {runs === null && <div className="wsx-empty">{t('detail.runs.loading')}</div>}
                {runs?.length === 0 && <div className="wsx-empty">{t('detail.runs.empty')}</div>}
                {runs?.map(run => <RunItem key={run.id} run={run} active={run.id === runId} to={paths.run(run.id)} />)}
              </div>
            </section>
          )}

          <section className="wsx-ex-section">
            <div className="wsx-ex-head">
              <span>{t('workspace.workflows')}</span>
              <Link to="/workflows/new/builder" className="wsx-icon-btn wsx-icon-btn--sm" title={t('workspace.newWorkflow')} aria-label={t('workspace.newWorkflow')}>
                <Icon name="add" size={16} />
              </Link>
            </div>
            <div className="wsx-ex-search">
              <Icon name="search" size={16} />
              <input value={search} onChange={e => setSearch(e.target.value)} placeholder={t('workspace.search')} aria-label={t('workspace.search')} />
            </div>
            <div className="wsx-ex-list">
              {shownWorkflows.map(w => (
                <Link key={w.id} to={runsMode ? workspacePaths(w.id).runs : workspacePaths(w.id).edit} className={'wsx-wf' + (w.id === id ? ' is-active' : '')}>
                  <span className={'wsx-wf-dot' + (w.isActive ? ' is-on' : '')} />
                  <span className="wsx-wf-name">{w.name}</span>
                </Link>
              ))}
              {shownWorkflows.length === 0 && <div className="wsx-empty">{t('workspace.noWorkflows')}</div>}
            </div>
          </section>

          {!runsMode && <StepPalette />}
        </aside>
      )}

      <main className="wsx-main">
        <div className="wsx-stage">
          {runsMode ? (
            runId ? (
              <div className="wsx-run-view">
                <div className="wsx-modes">{modeTabs}</div>
                <WorkflowRunDetail key={runId} embedded />
              </div>
            ) : (
              <div className="wsx-empty wsx-empty--stage">
                <div className="wsx-modes">{modeTabs}</div>
                <Icon name="history" size={28} />
                <span>{runs === null ? t('detail.runs.loading') : t('workspace.noRuns')}</span>
              </div>
            )
          ) : (
            <WorkflowBuilder key={`${id ?? 'new'}:${builderKey}`} embedded onProblemsChange={setProblems} runOverlay={runOverlay} toolbarSlot={actionsSlot} canvasTop={modeTabs} />
          )}
        </div>

        {id && !runsMode && (
          <section
            ref={dockRef}
            className={'wsx-dock' + (dockOpen ? ' is-open' : '') + (resizing ? ' is-resizing' : '')}
            style={dockHeight ? { '--wsx-dock-h': `${dockHeight}px` } : undefined}
            aria-label={t('workspace.dock.label')}
          >
            <div className="wsx-dock-tabs" role="tablist" onPointerDown={startDockResize} onClickCapture={swallowClickAfterDrag}>
              {DOCK_TABS.map(key => (
                <button
                  key={key}
                  type="button"
                  role="tab"
                  aria-selected={dockOpen && dockTab === key}
                  className={dockOpen && dockTab === key ? 'is-on' : ''}
                  onClick={() => {
                    setDockTab(key)
                    setDockOpen(true)
                    claimDock()
                  }}
                >
                  {t(`workspace.dock.${key}`)}
                  {tabCount[key] != null && <span className={'wsx-count' + (key === 'problems' ? ' wsx-count--warn' : '')}>{tabCount[key]}</span>}
                </button>
              ))}
              <button
                type="button"
                className="wsx-icon-btn wsx-icon-btn--sm wsx-dock-toggle"
                onClick={() => {
                  if (!dockOpen || dockFolded()) {
                    setDockOpen(true)
                    claimDock()
                  } else setDockOpen(false)
                }}
                title={t(dockOpen ? 'workspace.dock.collapse' : 'workspace.dock.expand')}
                aria-label={t(dockOpen ? 'workspace.dock.collapse' : 'workspace.dock.expand')}
                aria-expanded={dockOpen}
              >
                <Icon name="expand_more" size={18} />
              </button>
            </div>
            {shownDockTab && <div key={shownDockTab} className={'wsx-dock-body' + (dockLeaving ? ' is-leaving' : '')} role="tabpanel" inert={dockLeaving || undefined}>{dockBody()}</div>}
          </section>
        )}
      </main>

      {showTrigger && workflow && (
        <TriggerWorkflowModal
          workflow={workflow}
          onClose={(errMsg) => {
            setShowTrigger(false)
            if (errMsg) showError(errMsg)
          }}
          onSuccess={(newRunId, executeAt) => {
            setShowTrigger(false)
            showModal(triggerResultModal({
              title: executeAt ? t('triggerResult.scheduled', { date: formatDate(executeAt) }) : t('triggerResult.triggered'),
              label: t('triggerResult.runId'),
              id: newRunId,
              goToLabel: t('triggerResult.goToRun'),
              to: paths.run(newRunId),
              navigate,
            }))
            loadRuns()
          }}
        />
      )}

      <Modal {...modalProps} />
    </div>
  )
}

export default WorkflowWorkspace

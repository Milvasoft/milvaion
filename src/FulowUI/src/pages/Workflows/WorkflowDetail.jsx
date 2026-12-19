import { useState, useEffect, useCallback, useMemo, useRef } from 'react'
import { useParams, Link, useNavigate, useSearchParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { intlLocale } from '../../i18n'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import DetailHeader, { DetailBadge } from '../../components/DetailHeader'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import useRecordVisit from '../../hooks/useRecordVisit'
import WorkflowCanvas from './WorkflowCanvas'
import CronDisplay from '../../components/CronDisplay'
import JsonView from '../../components/JsonView'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import { formatNumber, formatPercent } from '../../i18n/format'
import TableActions, { ActionButton } from '../../components/TableActions'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import AuditInfoCard from '../../components/AuditInfoCard'
import { nodeTypeOf } from './WorkflowBuilder/nodeCatalog'
import RescheduleRunModal from './RescheduleRunModal'
import { isScheduledForLater } from './runSchedule'
import { runPath } from './subWorkflows'
import TriggerWorkflowModal from '../../components/TriggerWorkflowModal'
import { triggerResultModal } from '../../components/TriggerResult'
import WorkflowTriggers from './WorkflowTriggers'
import WorkflowDiffView from './WorkflowDiffView'
import VersionHistory from './VersionHistory'
import WorkflowRunStrip, { AverageDuration } from './WorkflowRunStrip'
import useWorkflowListStats from './useWorkflowListStats'
import { nextRun } from './workflowListStats'
import { jobsOfSteps, newestRun, parseVersions, rateTone, slowestStep, successOf } from './workflowView'
import { RelativeTime, RunStatusBadge, StatTile } from './WorkflowViewParts'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import './WorkflowDetail.css'
import './WorkflowView.css'
import { SkeletonDetail } from '../../components/Skeleton'
import useDataChanged from '../../hooks/useDataChanged'

const FAILURE_STRATEGIES = { 0: 'stopOnFirstFailure', 1: 'continueOnFailure' }
const OVERLAP_POLICIES = ['overlapAllow', 'overlapSkip', 'overlapQueue']
const TABS = ['overview', 'runs', 'triggers', 'steps', 'versions', 'settings']
// The tabs' names for guided tours; the workspace gives the same ones to the same places.
const TAB_TOURS = {
  overview: 'workflow.overview',
  runs: 'workflow.runs',
  triggers: 'workflow.triggers',
  steps: 'workflow.steps',
  versions: 'workflow.versions',
  settings: 'workflow.settings',
}
const REFRESH_SECONDS = 15
const OVERVIEW_RUNS = 6
const OVERVIEW_VERSIONS = 3

/** A run in a table row: its short id, the run that started it, and why it started. */
function RunCell({ run }) {
  const { t } = useTranslation('workflows')

  return (
    <>
      <span className="wv-cell-primary">
        <code className="wv-mono">{run.id.substring(0, 8)}</code>
        {run.parentRunId && (
          <Link
            to={runPath(null, run.parentRunId)}
            className="wfd-subrun-tag"
            onClick={e => e.stopPropagation()}
            title={t('detail.runs.subRunTitle')}
          >
            <Icon name="subdirectory_arrow_right" size={13} /> {t('detail.runs.subRunOf', { id: run.parentRunId.substring(0, 8) })}
          </Link>
        )}
      </span>
      <span className="wv-cell-sub">{run.triggerReason || t('detail.runs.noReason')}</span>
    </>
  )
}

/** When a run started, or when it is scheduled to. */
function RunStart({ run }) {
  const { t } = useTranslation('workflows')

  if (run.startTime) return <span title={formatDate(run.startTime)}>{formatDate(run.startTime)}</span>
  if (run.scheduledAt) return <span className="wv-dim" title={t('detail.runs.scheduledTitle')}><Icon name="schedule" size={12} /> {formatDate(run.scheduledAt)}</span>

  return <span className="wv-dim">—</span>
}

function WorkflowDetail() {
  const { t } = useTranslation('workflows')
  const { t: tv } = useTranslation('workflowView')
  const failureStrategyLabel = (strategy) => FAILURE_STRATEGIES[strategy] ? t(`failureStrategy.${FAILURE_STRATEGIES[strategy]}`) : undefined
  const seconds = (value) => t('common:time.units.sDecimal', { value })
  const { id } = useParams()
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
  const tab = TABS.includes(searchParams.get('tab')) ? searchParams.get('tab') : 'overview'
  const [workflow, setWorkflow] = useState(null)
  // The command palette lists the workflows opened last.
  useRecordVisit(id && workflow && { type: 'workflow', id, name: workflow.name, subtitle: workflow.description || '', url: `/workflows/${id}` })
  const [runs, setRuns] = useState([])
  const [loading, setLoading] = useState(true)
  const [runsLoading, setRunsLoading] = useState(false)
  const [autoRefresh, setAutoRefresh] = useState(true)
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const [currentPage, setCurrentPage] = useState(1)
  const [totalRunsCount, setTotalRunsCount] = useState(0)
  const runsPerPage = 20
  const { modalProps, showConfirm, showSuccess, showError, showModal } = useModal()
  const isInitialLoadRef = useRef(true)

  const [showTriggerModal, setShowTriggerModal] = useState(false)
  const [rescheduleTarget, setRescheduleTarget] = useState(null)

  // The newest run with its steps: colours the flow and names the slowest step.
  const [latestRun, setLatestRun] = useState(null)

  const setTab = (next) => setSearchParams(prev => {
    const params = new URLSearchParams(prev)

    if (next === 'overview') params.delete('tab')
    else params.set('tab', next)

    return params
  }, { replace: true })

  // The last runs and the next one, as the list shows them; read for this workflow alone.
  const statTargets = useMemo(() => [{ id }], [id])
  const { stats, upcoming, refresh: refreshStats } = useWorkflowListStats(statTargets)
  const summary = stats.get(id)

  const loadWorkflow = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) {
        setLoading(true)
      }
      const response = await workflowService.getById(id)
      if (response?.isSuccess) {
        setWorkflow(prev => {
          if (!prev) return response.data

          // Only update if data actually changed
          const hasChanges = Object.keys(response.data).some(
            key => JSON.stringify(prev[key]) !== JSON.stringify(response.data[key])
          )

          return hasChanges ? { ...prev, ...response.data } : prev
        })
      }
    } catch (err) {
      console.error('Failed to load workflow:', err)
    } finally {
      if (showLoading) {
        setLoading(false)
      }
    }
  }, [id])

  const loadRuns = useCallback(async (page = null) => {
    try {
      setRunsLoading(true)
      const targetPage = page ?? currentPage
      const response = await workflowService.getRuns(id, { pageNumber: targetPage, rowCount: runsPerPage })
      const newRuns = response?.data || []
      const newTotal = response?.totalDataCount || 0

      setRuns(prev => {
        // Only update if runs changed
        if (JSON.stringify(prev) === JSON.stringify(newRuns)) {
          return prev
        }
        return newRuns
      })

      setTotalRunsCount(newTotal)
      if (page !== null) setCurrentPage(page)
    } catch (err) {
      console.error('Failed to load runs:', err)
    } finally {
      setRunsLoading(false)
      setLastRefreshTime(new Date())
    }
  }, [id, currentPage])

  useDataChanged(() => { loadWorkflow(); loadRuns(); refreshStats(id) })

  useEffect(() => {
    loadWorkflow(isInitialLoadRef.current)
    loadRuns()
    isInitialLoadRef.current = false
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id])

  useEffect(() => {
    if (!autoRefresh) return
    const interval = setInterval(() => {
      loadWorkflow(false) // Don't show loading spinner during auto-refresh
      loadRuns()
      refreshStats(id)
    }, REFRESH_SECONDS * 1000)
    return () => clearInterval(interval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [autoRefresh, id])

  // Read again whenever the newest run changes, or its status does.
  const newest = newestRun(summary)
  const newestKey = newest ? `${newest.id}:${newest.status}` : null

  useEffect(() => {
    if (!newest) {
      setLatestRun(null)
      return
    }

    let active = true

    workflowService.getRunDetail(newest.id)
      .then(response => { if (active && response?.isSuccess) setLatestRun(response.data) })
      .catch(() => { /* the flow is drawn without colours */ })

    return () => { active = false }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [newestKey])

  const handleTrigger = () => setShowTriggerModal(true)

  // What an earlier version has that the published one does not.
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
      reportToTour('workflow version restored')
      navigate(`/workflows/${id}/builder`)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('detail.restore.failed')))
    }
  }

  const handleDelete = async () => {
    const confirmed = await showConfirm(
      t('delete.confirm', { name: workflow?.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = await workflowService.delete(id)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('delete.failed')
        await showError(message)
        return
      }

      reportToTour('workflow deleted')
      await showSuccess(t('delete.done'))
      navigate('/workflows')
    } catch (err) {
      await showError(t('delete.failedRetry'))
      console.error(err)
    }
  }

  if (loading) return <SkeletonDetail />

  if (!workflow) {
    return <div className="workflow-detail-error">{t('detail.notFound')}</div>
  }

  const steps = workflow.steps || []
  const edges = workflow.edges || []
  const versions = parseVersions(workflow.workflowVersions).filter(v => v.version)
  const success = successOf(summary?.runs)
  const next = nextRun(workflow, summary?.scheduled, upcoming)
  const slowest = slowestStep(latestRun)
  const jobs = jobsOfSteps(steps)
  const tags = workflow.tags ? workflow.tags.split(',').map(tag => tag.trim()).filter(Boolean) : []
  const overlap = t(`detail.config.${OVERLAP_POLICIES[workflow.overlapPolicy] ?? 'overlapAllow'}`, { max: workflow.maxConcurrentRuns ?? 1 })

  const tabCount = { runs: totalRunsCount, steps: steps.length, versions: versions.length + 1 }

  const openRun = (run) => navigate(`/workflows/${id}/runs/${run.id}`)

  const runRows = (list, { withActions }) => list.map(run => (
    // The whole row opens the run. It is reachable by keyboard too, or something the mouse can
    // do here could not be done with the keyboard; the View link at the end stays for that reason.
    <tr
      key={run.id}
      className="is-clickable"
      onClick={() => openRun(run)}
      onKeyDown={e => {
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault()
          openRun(run)
        }
      }}
      tabIndex={0}
      role="link"
      aria-label={t('detail.runs.openRun', { id: run.id.substring(0, 8) })}
    >
      <td><RunCell run={run} /></td>
      <td className="is-tight"><RunStatusBadge status={run.status} /></td>
      <td className="is-tight"><RunStart run={run} /></td>
      <td className="is-tight">{run.durationMs ? formatDurationMs(run.durationMs) : <span className="wv-dim">—</span>}</td>
      <td className="is-tight wv-mono wv-dim">v{run.workflowVersion}</td>
      {withActions && (
        // The row already opens the run, but the link itself is what middle click and
        // "open in new tab" need.
        <td className="is-actions" onClick={e => e.stopPropagation()}>
          <TableActions>
            {isScheduledForLater(run) && (
              <ActionButton
                intent="edit"
                icon="schedule"
                title={t('detail.runs.reschedule')}
                onClick={() => setRescheduleTarget(run)}
              />
            )}
            <ActionButton
              intent="primary"
              icon="visibility"
              title={t('detail.runs.view')}
              to={`/workflows/${id}/runs/${run.id}`}
            />
          </TableActions>
        </td>
      )}
    </tr>
  ))

  const runsHead = (withActions) => (
    <thead>
      <tr>
        <th>{t('detail.runs.run')}</th>
        <th className="is-tight">{t('common:fields.status')}</th>
        <th className="is-tight">{t('common:fields.startedAt')}</th>
        <th className="is-tight">{t('common:fields.duration')}</th>
        <th className="is-tight">{t('run.info.version')}</th>
        {withActions && <th className="is-actions">{t('common:fields.actions')}</th>}
      </tr>
    </thead>
  )

  const scheduleCard = (
    <div className="wv-card">
      <div className="wv-card-h">
        <h3>{t('detail.config.schedule')}</h3>
        <button type="button" className="wv-link" onClick={() => setTab('triggers')}>{tv('detail.manageTriggers')} →</button>
      </div>
      <div className="wv-card-b">
        {workflow.cronExpression ? (
          <>
            <div className="wv-cron-human"><CronDisplay expression={workflow.cronExpression} showTooltip={false} /></div>
            <div className="wv-mono wv-dim">{workflow.cronExpression} · {workflow.timeZoneId || 'UTC'}</div>
          </>
        ) : (
          <div className="wv-muted">{t('detail.config.manualOnly')}</div>
        )}
        <div className="wv-divider" />
        <dl className="wv-kv wv-kv--narrow">
          <dt>{t('list.nextRun')}</dt>
          <dd>{next.at ? <span title={formatDate(next.at)}>{formatDate(next.at)}</span> : <span className="wv-muted">{next.text}</span>}</dd>
          <dt>{t('detail.config.overlap')}</dt>
          <dd title={t('detail.config.overlapTitle')}>{overlap}</dd>
          <dt>{tv('detail.webhooks')}</dt>
          <dd><button type="button" className="wv-link" onClick={() => setTab('triggers')}>{tv('detail.webhooksOpen')}</button></dd>
        </dl>
      </div>
    </div>
  )

  return (
    <div className="page wv-page workflow-detail-page">
      <DetailHeader
        backTo="/workflows"
        backLabel={t('detail.back')}
        icon="account_tree"
        tone={workflow.isActive ? 'good' : 'idle'}
        title={workflow.name}
        badges={<>
          <DetailBadge tone={workflow.isActive ? 'good' : 'idle'} dot>
            {workflow.isActive ? t('common:values.active') : t('common:values.inactive')}
          </DetailBadge>
          <button type="button" className="wv-badge is-accent" onClick={() => setTab('versions')} title={t('detail.versionHistoryTitle')}>
            v{workflow.version}
          </button>
          {workflow.draft && (
            <Link to={`/workflows/${id}/builder`} className="wv-badge is-accent is-dashed" title={t('detail.draftTitle')}>{t('detail.draft')}</Link>
          )}
          {workflow.exposeAsTool && <span className="wv-badge is-violet" title={tv('list.toolTitle')}>{tv('list.tool')}</span>}
        </>}
        description={workflow.description && (
          <span title={workflow.description}>
            {workflow.description.length > 300 ? `${workflow.description.substring(0, 300)}...` : workflow.description}
          </span>
        )}
        actions={<>
          <AutoRefreshIndicator
            enabled={autoRefresh}
            onToggle={() => setAutoRefresh(p => !p)}
            lastRefreshTime={lastRefreshTime}
            intervalSeconds={REFRESH_SECONDS}
          />
          <Link to={`/workflows/${id}/builder`} className="dtl-btn dtl-btn--secondary" data-tour="workflow.editor">
            <Icon name="edit" size={18} /> {tv('detail.openEditor')}
          </Link>
          <button className="dtl-btn dtl-btn--primary" data-tour="workflow.run" onClick={handleTrigger} disabled={!workflow.isActive}>
            <Icon name="play_arrow" size={18} /> {t('detail.runWorkflow')}
          </button>
          <button className="dtl-btn dtl-btn--danger wv-icon-btn dh-icon-btn" data-tour="workflow.delete" onClick={handleDelete} title={t('common:actions.delete')} aria-label={t('common:actions.delete')}>
            <Icon name="delete" size={18} />
          </button>
          <AuditInfoCard auditInfo={workflow.auditInfo} />
        </>}
        facts={[
          { key: 'steps', icon: 'layers', label: t('detail.config.steps'), value: t('list.steps', { count: steps.length }) },
          { key: 'strategy', icon: 'shield', label: t('detail.config.failureStrategy'), value: failureStrategyLabel(workflow.failureStrategy) || '—' },
          {
            key: 'schedule',
            icon: 'schedule',
            label: t('detail.config.schedule'),
            value: workflow.cronExpression ? <CronDisplay expression={workflow.cronExpression} showTooltip={false} /> : t('list.manual'),
            sub: workflow.cronExpression ? (workflow.timeZoneId || 'UTC') : null,
            title: workflow.cronExpression || undefined,
          },
          tags.length > 0 && {
            key: 'tags',
            icon: 'sell',
            label: t('common:fields.tags'),
            wide: true,
            wrap: true,
            value: <span className="dh-tags">{tags.map(tag => <span key={tag} className="dh-tag">{tag}</span>)}</span>,
          },
        ]}
      />

      {/* Stats */}
      <div className="wv-stats">
        <StatTile
          label={tv('stats.success')}
          value={success.rate != null ? formatPercent(success.rate) : '—'}
          sub={success.finished > 0 ? tv('stats.successSub', { completed: success.completed, finished: success.finished }) : t('strip.none')}
          tone={rateTone(success.rate) === 'idle' ? undefined : rateTone(success.rate)}
        />
        <StatTile
          label={t('list.average')}
          value={<AverageDuration summary={summary} />}
          sub={summary?.averagedOver ? tv('stats.averageSub', { count: summary.averagedOver }) : t('strip.noAverage')}
        />
        <StatTile
          label={t('list.nextRun')}
          small
          value={next.at ? <RelativeTime value={next.at} /> : next.text}
          sub={next.at ? formatDate(next.at) : (workflow.cronExpression ? workflow.timeZoneId || 'UTC' : t('list.manual'))}
        />
        <StatTile
          label={tv('stats.lastRun')}
          small
          value={newest ? <Link to={`/workflows/${id}/runs/${newest.id}`}><RunStatusBadge status={newest.status} /></Link> : '—'}
          sub={newest ? <RelativeTime value={newest.startTime} /> : t('strip.none')}
        />
        <StatTile
          label={tv('stats.slowestStep')}
          small
          value={slowest ? slowest.stepName : '—'}
          title={slowest ? slowest.stepName : undefined}
          sub={slowest
            ? (slowest.share != null
              ? tv('stats.slowestSub', { duration: formatDurationMs(slowest.durationMs), share: formatPercent(slowest.share, 0) })
              : formatDurationMs(slowest.durationMs))
            : tv('stats.slowestNone')}
        />
      </div>

      {/* Tabs */}
      <div className="wv-tabs" role="tablist">
        {TABS.map(key => (
          <button key={key} type="button" role="tab" data-tour={TAB_TOURS[key]} aria-selected={tab === key} className={tab === key ? 'on' : ''} onClick={() => setTab(key)}>
            {tv(`detail.tabs.${key}`)}
            {tabCount[key] > 0 && <span className="wv-n">{formatNumber(tabCount[key])}</span>}
          </button>
        ))}
      </div>

      {tab === 'overview' && (
        <div className="wv-grid">
          <div className="wv-col">
            <div className="wv-card wv-flow">
              <div className="wv-card-h">
                <h3>{tv('detail.flow')}</h3>
                <span className="wv-card-note">
                  {latestRun
                    ? <>{tv('detail.flowColoured')} · <Link to={`/workflows/${id}/runs/${latestRun.id}`} className="wv-mono">{latestRun.id.substring(0, 8)}</Link></>
                    : tv('detail.flowReadOnly')}
                </span>
              </div>
              {steps.length > 0
                ? (
                  <WorkflowCanvas
                    steps={steps}
                    edges={edges}
                    notes={workflow.notes}
                    // The run is only for colours, and only while it ran this version's steps.
                    stepRuns={latestRun?.workflowVersion === workflow.version ? latestRun.stepRuns ?? [] : []}
                    height={380}
                  />
                )
                : <div className="wv-empty">{tv('detail.noSteps')}</div>}
            </div>

            <div className="wv-card">
              <div className="wv-card-h">
                <h3>{tv('detail.recentRuns')}</h3>
                <button type="button" className="wv-link" onClick={() => setTab('runs')}>{t('common:actions.viewAll')} →</button>
              </div>
              <div className="wv-card-b">
                <WorkflowRunStrip workflowId={id} summary={summary} size="lg" />
              </div>
              {runs.length === 0
                ? <div className="wv-empty">{runsLoading ? t('detail.runs.loading') : t('detail.runs.empty')}</div>
                : (
                  <div className="wv-table-scroll">
                    <table className="wv-table">
                      {runsHead(false)}
                      <tbody>{runRows(runs.slice(0, OVERVIEW_RUNS), { withActions: false })}</tbody>
                    </table>
                  </div>
                )}
            </div>
          </div>

          <div className="wv-col">
            {scheduleCard}

            <div className="wv-card">
              <div className="wv-card-h">
                <h3>{tv('detail.jobs')}</h3>
                <span className="wv-card-note">{tv('detail.jobsCount', { count: jobs.length })}</span>
              </div>
              <div className="wv-card-b">
                {jobs.length === 0
                  ? <div className="wv-muted">{tv('detail.noJobs')}</div>
                  : jobs.map(job => (
                    <div key={job.jobId} className="wv-row">
                      <Link to={`/jobs/${job.jobId}`} className="wv-link">{job.name}</Link>
                      <span className="wv-dim">{tv('detail.jobSteps', { count: job.steps })}</span>
                    </div>
                  ))}
              </div>
            </div>

            <div className="wv-card">
              <div className="wv-card-h">
                <h3>{tv('detail.tabs.versions')}</h3>
                <button type="button" className="wv-link" onClick={() => setTab('versions')}>{t('common:actions.viewAll')} →</button>
              </div>
              <div className="wv-card-b">
                <div className="wv-version">
                  <span className="wv-version-n">v{workflow.version}</span>
                  <div className="wv-version-b">
                    <div>{tv('detail.published')}</div>
                    <div className="wv-dim">
                      {[workflow.auditInfo?.lastModifierUserName || workflow.auditInfo?.creatorUserName, workflow.auditInfo?.lastModificationDate || workflow.auditInfo?.creationDate ? formatDate(workflow.auditInfo.lastModificationDate || workflow.auditInfo.creationDate) : null].filter(Boolean).join(' · ')}
                    </div>
                  </div>
                  <span className="wv-badge is-good">{tv('detail.live')}</span>
                </div>
                {workflow.draft && (
                  <div className="wv-version">
                    <span className="wv-version-n">—</span>
                    <div className="wv-version-b">
                      <Link to={`/workflows/${id}/builder`} className="wv-link">{t('detail.draft')}</Link>
                      <div className="wv-dim">{t('detail.draftTitle')}</div>
                    </div>
                  </div>
                )}
                {versions.slice(0, OVERVIEW_VERSIONS).map(({ index, version }) => (
                  <div key={index} className="wv-version">
                    <span className="wv-version-n">v{version.version}</span>
                    <div className="wv-version-b">
                      <div>{version.creatorUserName || t('common:state.unknown')}</div>
                      <div className="wv-dim">{formatDate(version.creationDate)}</div>
                    </div>
                    <button type="button" className="wv-link" onClick={() => compareVersion(version.version)} title={t('detail.versions.compareTitle')}>{t('detail.versions.compare')}</button>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </div>
      )}

      {tab === 'runs' && (
        <div className="wv-card">
          {runsLoading && runs.length === 0 ? (
            <div className="wv-empty">{t('detail.runs.loading')}</div>
          ) : runs.length === 0 ? (
            <div className="wv-empty">{t('detail.runs.empty')}</div>
          ) : (
            <>
              <div className="wv-table-scroll">
                <table className="wv-table">
                  {runsHead(true)}
                  <tbody>{runRows(runs, { withActions: true })}</tbody>
                </table>
              </div>
              {totalRunsCount > runsPerPage && (
                <div className="wv-pager">
                  <button
                    className="dtl-btn dtl-btn--secondary dtl-btn--sm"
                    onClick={() => loadRuns(currentPage - 1)}
                    disabled={currentPage === 1 || runsLoading}
                  >
                    <Icon name="chevron_left" size={16} /> {t('common:actions.previous')}
                  </button>
                  <span>
                    {t('detail.runs.pageInfo', { page: currentPage, pages: Math.ceil(totalRunsCount / runsPerPage), total: totalRunsCount })}
                  </span>
                  <button
                    className="dtl-btn dtl-btn--secondary dtl-btn--sm"
                    onClick={() => loadRuns(currentPage + 1)}
                    disabled={currentPage >= Math.ceil(totalRunsCount / runsPerPage) || runsLoading}
                  >
                    {t('common:actions.next')} <Icon name="chevron_right" size={16} />
                  </button>
                </div>
              )}
            </>
          )}
        </div>
      )}

      {tab === 'triggers' && (
        <div className="wv-grid">
          <div className="wv-card">
            <div className="wv-card-h"><h3><Icon name="webhook" size={16} /> {t('detail.sections.webhooks')}</h3></div>
            <div className="wv-card-b">
              <WorkflowTriggers workflowId={id} showConfirm={showConfirm} showError={showError} />
            </div>
          </div>
          <div className="wv-col">{scheduleCard}</div>
        </div>
      )}

      {tab === 'steps' && (
        <div className="wv-card">
          <div className="wv-table-scroll">
            <table className="wv-table">
              <thead>
                <tr>
                  <th className="is-tight">#</th>
                  <th>{t('detail.stepsTable.step')}</th>
                  <th>{t('detail.stepsTable.job')}</th>
                  <th>{t('detail.stepsTable.runsAfter')}</th>
                  <th className="is-tight">{t('detail.stepsTable.delay')}</th>
                </tr>
              </thead>
              <tbody>
                {steps.map((step) => {
                  const dependencies = edges.filter(e => e.targetStepId === step.id).map(e => {
                    const sourceStep = steps.find(s => s.id === e.sourceStepId)
                    return sourceStep ? sourceStep.stepName : e.sourceStepId
                  }).join(', ')

                  return (
                    <tr key={step.id}>
                      <td className="is-tight wv-dim">{step.order}</td>
                      <td>
                        {/* Under the name: most steps are tasks, so a whole column would be
                            mostly the same word. */}
                        <span className="wv-cell-primary">{step.stepName}</span>
                        <span className="wv-cell-sub">
                          {[step.key, step.nodeType !== 0 && nodeTypeOf(step.nodeType).label.toLocaleLowerCase(intlLocale())].filter(Boolean).join(' · ')}
                        </span>
                      </td>
                      <td>
                        {step.jobId
                          ? <Link to={`/jobs/${step.jobId}`} className="wv-link">{step.jobDisplayName || step.jobId}</Link>
                          : <span className="wv-dim">{t('detail.stepsTable.virtualNode')}</span>}
                      </td>
                      <td>{dependencies || <span className="wv-dim">{t('detail.stepsTable.root')}</span>}</td>
                      <td className="is-tight">{step.delaySeconds > 0 ? seconds(step.delaySeconds) : <span className="wv-dim">—</span>}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'versions' && (
        <div className="wv-card">
          <div className="wv-card-h">
            <h3><Icon name="history" size={16} /> {t('detail.versions.title')}</h3>
            <span className="wv-card-note">{tv('detail.publishedVersion', { version: workflow.version })}</span>
          </div>
          <div className="wv-card-b">
            <VersionHistory versions={workflow.workflowVersions} onCompare={compareVersion} onRestore={restoreVersion} />
          </div>
        </div>
      )}

      {tab === 'settings' && (
        <div className="wv-grid">
          <div className="wv-card">
            <div className="wv-card-h"><h3><Icon name="tune" size={16} /> {t('detail.sections.configuration')}</h3></div>
            <div className="wv-card-b">
              <dl className="wv-kv">
                <dt>{t('detail.config.description')}</dt>
                <dd>{workflow.description || <span className="wv-dim">{t('list.noDescription')}</span>}</dd>
                <dt>{t('detail.config.failureStrategy')}</dt>
                <dd>{failureStrategyLabel(workflow.failureStrategy)}</dd>
                <dt>{t('detail.config.maxStepRetries')}</dt>
                <dd>{workflow.maxStepRetries}</dd>
                <dt>{t('detail.config.maxRetryAfter')}</dt>
                <dd>{workflow.maxRetryAfter ?? 10}</dd>
                <dt>{t('detail.config.timeout')}</dt>
                <dd>{workflow.timeoutSeconds ? seconds(workflow.timeoutSeconds) : t('detail.config.noTimeout')}</dd>
                <dt>{t('detail.config.deadline')}</dt>
                <dd>{workflow.deadlineSeconds ? seconds(workflow.deadlineSeconds) : t('common:state.none')}</dd>
                <dt>{t('detail.config.steps')}</dt>
                <dd>{steps.length}</dd>
                <dt>{t('detail.config.schedule')}</dt>
                <dd>{workflow.cronExpression ? <CronDisplay expression={workflow.cronExpression} showTooltip={true} /> : <span className="wv-dim">{t('detail.config.manualOnly')}</span>}</dd>
                <dt>{t('detail.config.timeZone')}</dt>
                <dd>{workflow.timeZoneId || 'UTC'}</dd>
                <dt>{t('detail.config.overlap')}</dt>
                <dd title={t('detail.config.overlapTitle')}>{overlap}</dd>
                <dt>{tv('list.tool')}</dt>
                <dd>{workflow.exposeAsTool ? t('common:values.yes') : t('common:values.no')}</dd>
              </dl>
            </div>
          </div>
          <div className="wv-col">
            <div className="wv-card">
              <div className="wv-card-h"><h3>{tv('detail.inputSchema')}</h3></div>
              <div className="wv-card-b">
                {workflow.inputSchema
                  ? <JsonView data={workflow.inputSchema} name="inputSchema" maxHeight={360} collapsible />
                  : <div className="wv-muted">{tv('detail.noInputSchema')}</div>}
              </div>
            </div>
            {workflow.scheduleInput != null && (
              <div className="wv-card">
                <div className="wv-card-h"><h3>{t('detail.config.scheduleInput')}</h3></div>
                <div className="wv-card-b">
                  <JsonView data={workflow.scheduleInput} name="scheduleInput" maxHeight={240} collapsible />
                </div>
              </div>
            )}
          </div>
        </div>
      )}

      {rescheduleTarget && (
        <RescheduleRunModal
          run={rescheduleTarget}
          onClose={() => setRescheduleTarget(null)}
          onRescheduled={() => {
            setRescheduleTarget(null)
            loadRuns()
          }}
        />
      )}

      {/* Trigger Modal */}
      {showTriggerModal && (
        <TriggerWorkflowModal
          workflow={workflow}
          onClose={(errMsg) => {
            setShowTriggerModal(false)
            if (errMsg) showError(errMsg)
          }}
          onSuccess={(runId, executeAt) => {
            setShowTriggerModal(false)

            /*
             * The dialog first, the refresh after.
             *
             * With the refresh in between, anything it did to the page happened before the
             * user was told what they had just started - and if it ever fails, reporting
             * the result of their action should not go down with it. The list page has
             * always done it in this order and has always worked.
             */
            showModal(triggerResultModal({
              title: executeAt ? t('triggerResult.scheduled', { date: formatDate(executeAt) }) : t('triggerResult.triggered'),
              label: t('triggerResult.runId'),
              id: runId,
              goToLabel: t('triggerResult.goToRun'),
              to: `/workflows/${id}/runs/${runId}`,
              navigate,
            }))

            loadRuns(1)
            refreshStats(id)
          }}
        />
      )}

      <Modal {...modalProps} />
    </div>
  )
}

export default WorkflowDetail

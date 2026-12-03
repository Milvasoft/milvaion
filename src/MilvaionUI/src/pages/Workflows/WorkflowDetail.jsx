import { useState, useEffect, useCallback, useRef } from 'react'
import { useParams, Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { intlLocale } from '../../i18n'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import WorkflowCanvas from './WorkflowCanvas'
import CronDisplay from '../../components/CronDisplay'
import { formatDate, formatDurationMs } from '../../utils/dateUtils'
import TableActions, { ActionButton } from '../../components/TableActions'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import AuditInfoCard from '../../components/AuditInfoCard'
import { nodeTypeOf } from './WorkflowBuilder/nodeCatalog'
import RescheduleRunModal from './RescheduleRunModal'
import { isScheduledForLater } from './runSchedule'
import { runPath } from './subWorkflows'
import TriggerWorkflowModal from '../../components/TriggerWorkflowModal'
import { triggerResultModal } from '../../components/TriggerResult'
import CollapsibleSection from '../../components/CollapsibleSection'
import WorkflowTriggers from './WorkflowTriggers'
import WorkflowDiffView from './WorkflowDiffView'
import { getApiErrorMessage } from '../../utils/errorUtils'
import './WorkflowDetail.css'
import { SkeletonDetail } from '../../components/Skeleton'

const workflowStatusColors = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'cancelled', 5: 'partial' }
const FAILURE_STRATEGIES = { 0: 'stopOnFirstFailure', 1: 'continueOnFailure' }
const OVERLAP_POLICIES = ['overlapAllow', 'overlapSkip', 'overlapQueue']

function WorkflowDetail() {
  const { t } = useTranslation('workflows')
  const failureStrategyLabel = (strategy) => FAILURE_STRATEGIES[strategy] ? t(`failureStrategy.${FAILURE_STRATEGIES[strategy]}`) : undefined
  const statusLabel = (status) => workflowStatusColors[status] ? t(`runStatus.${workflowStatusColors[status]}`) : undefined
  const seconds = (value) => t('common:time.units.sDecimal', { value })
  const { id } = useParams()
  const navigate = useNavigate()
  const [workflow, setWorkflow] = useState(null)
  const [runs, setRuns] = useState([])
  const [loading, setLoading] = useState(true)
  const [runsLoading, setRunsLoading] = useState(false)
  const [autoRefresh, setAutoRefresh] = useState(true)
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const [currentPage, setCurrentPage] = useState(1)
  const [totalRunsCount, setTotalRunsCount] = useState(0)
  const [showVersionHistory, setShowVersionHistory] = useState(false)
  const [expandedVersions, setExpandedVersions] = useState({})
  const runsPerPage = 20
  const { modalProps, showConfirm, showSuccess, showError, showModal } = useModal()
  const isInitialLoadRef = useRef(true)

  const [showTriggerModal, setShowTriggerModal] = useState(false)
  const [rescheduleTarget, setRescheduleTarget] = useState(null)

  const toggleVersionExpand = (index) => {
    setExpandedVersions(prev => ({
      ...prev,
      [index]: !prev[index]
    }))
  }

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
    }, 15000)
    return () => clearInterval(interval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [autoRefresh, id])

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
      setShowVersionHistory(false)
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

  return (
    <div className="page workflow-detail-page">
      {/* Header */}
      <div className="dtl-header">
        <div className="dtl-header-left">
          <Link to="/workflows" className="dtl-back" title={t('detail.back')}>
            <Icon name="arrow_back" size={24} />
          </Link>
          <div className="dtl-title">
            <h1>
              <Icon name="account_tree" size={28} />
              {workflow.name}
              <span className={`dtl-badge ${workflow.isActive ? 'dtl-badge--success' : 'dtl-badge--muted'}`}>
                {workflow.isActive ? t('common:values.active') : t('common:values.inactive')}
              </span>
              <button
                className="wfd-version-badge clickable"
                onClick={() => setShowVersionHistory(true)}
                title={t('detail.versionHistoryTitle')}
              >
                v{workflow.version}
              </button>
              {workflow.draft && (
                <Link to={`/workflows/${id}/builder`} className="wfd-draft-badge" title={t('detail.draftTitle')}>{t('detail.draft')}</Link>
              )}
            </h1>
          </div>
        </div>
        <div className="dtl-actions">
          <AutoRefreshIndicator
            enabled={autoRefresh}
            onToggle={() => setAutoRefresh(p => !p)}
            lastRefreshTime={lastRefreshTime}
            intervalSeconds={15}
          />
          <Link to={`/workflows/${id}/builder`} className="dtl-btn dtl-btn--secondary">
            <Icon name="edit" size={18} /> {t('common:actions.edit')}
          </Link>
          <button className="dtl-btn dtl-btn--primary" onClick={handleTrigger} disabled={!workflow.isActive}>
            <Icon name="play_arrow" size={18} /> {t('detail.runWorkflow')}
          </button>
          <button className="dtl-btn dtl-btn--danger" onClick={handleDelete}>
            <Icon name="delete" size={18} /> {t('common:actions.delete')}
          </button>
          <AuditInfoCard auditInfo={workflow.auditInfo} />
        </div>
      </div>

      {/* Configuration */}
      <CollapsibleSection
        className="workflow-config-section"
        storageKey="milvaion.workflowDetail.configOpen"
        icon="tune"
        title={t('detail.sections.configuration')}
      >
        <div className="info-card">
          <label>{t('detail.config.description')}</label>
          <span title={workflow.description || t('list.noDescription')}>
            {workflow.description
              ? (workflow.description.length > 300
                ? `${workflow.description.substring(0, 300)}...`
                : workflow.description)
              : t('list.noDescription')}
          </span>
        </div>

        <div className="workflow-info-grid">
          <div className="info-card">
            <label>{t('detail.config.failureStrategy')}</label>
            <span>{failureStrategyLabel(workflow.failureStrategy)}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.maxStepRetries')}</label>
            <span>{workflow.maxStepRetries}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.maxRetryAfter')}</label>
            <span>{workflow.maxRetryAfter ?? 10}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.timeout')}</label>
            <span>{workflow.timeoutSeconds ? seconds(workflow.timeoutSeconds) : t('detail.config.noTimeout')}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.steps')}</label>
            <span>{workflow.steps?.length || 0}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.timeZone')}</label>
            <span>{workflow.timeZoneId || 'UTC'}</span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.overlap')}</label>
            <span title={t('detail.config.overlapTitle')}>
              {t(`detail.config.${OVERLAP_POLICIES[workflow.overlapPolicy] ?? 'overlapAllow'}`, { max: workflow.maxConcurrentRuns ?? 1 })}
            </span>
          </div>
          <div className="info-card">
            <label>{t('detail.config.deadline')}</label>
            <span>{workflow.deadlineSeconds ? seconds(workflow.deadlineSeconds) : t('common:state.none')}</span>
          </div>
          {workflow.scheduleInput != null && (
            <div className="info-card">
              <label>{t('detail.config.scheduleInput')}</label>
              <code title={JSON.stringify(workflow.scheduleInput, null, 2)}>{JSON.stringify(workflow.scheduleInput)}</code>
            </div>
          )}
          <div className="info-card">
            <label>{t('detail.config.schedule')}</label>
            <span>
              {workflow.cronExpression ? (
                <CronDisplay expression={workflow.cronExpression} showTooltip={true} />
              ) : (
                <span className="text-muted">{t('detail.config.manualOnly')}</span>
              )}
            </span>
          </div>
        </div>
      </CollapsibleSection>

      {/* DAG Visualization */}
      <CollapsibleSection
        className="workflow-dag-section"
        storageKey="milvaion.workflowDetail.dagOpen"
        icon="schema"
        title={t('detail.sections.dag')}
      >
        <WorkflowCanvas steps={workflow.steps || []} edges={workflow.edges || []} notes={workflow.notes} />
      </CollapsibleSection>

      {/* Webhook triggers */}
      <CollapsibleSection
        className="workflow-triggers-section"
        storageKey="milvaion.workflowDetail.triggersOpen"
        icon="webhook"
        title={t('detail.sections.webhooks')}
      >
        <WorkflowTriggers workflowId={id} showConfirm={showConfirm} showError={showError} />
      </CollapsibleSection>

      {/* Steps */}
      <CollapsibleSection
        className="workflow-steps-section"
        storageKey="milvaion.workflowDetail.stepsOpen"
        icon="list"
        title={t('detail.sections.steps', { total: workflow.steps?.length || 0 })}
      >
        <div className="table-container mv-table-wrap">
          <table className="mv-table">
            <thead>
              <tr>
                <th className="mv-col-tight">#</th>
                <th>{t('detail.stepsTable.step')}</th>
                <th>{t('detail.stepsTable.job')}</th>
                <th>{t('detail.stepsTable.runsAfter')}</th>
                <th className="mv-col-tight">{t('detail.stepsTable.delay')}</th>
              </tr>
            </thead>
            <tbody>
              {(workflow.steps || []).map((step) => {
                const incomingEdges = (workflow.edges || []).filter(e => e.targetStepId === step.id)
                const dependencies = incomingEdges.map(e => {
                  const sourceStep = workflow.steps?.find(s => s.id === e.sourceStepId)
                  return sourceStep ? sourceStep.stepName : e.sourceStepId
                }).join(', ')

                return (
                  <tr key={step.id} className="mv-table-row">
                    <td className="mv-col-tight">{step.order}</td>
                    <td>
                      {/* Under the name: most steps are tasks, so a whole column would be
                          mostly the same word. */}
                      <span className="mv-table-primary">{step.stepName}</span>
                      <span className="mv-table-muted">
                        {[step.key, step.nodeType !== 0 && nodeTypeOf(step.nodeType).label.toLocaleLowerCase(intlLocale())].filter(Boolean).join(' · ')}
                      </span>
                    </td>
                    <td>
                      {step.jobId ? (
                        <Link to={`/jobs/${step.jobId}`} className="mv-table-primary">
                          {step.jobDisplayName || step.jobId}
                        </Link>
                      ) : (
                        <span className="mv-table-dim">{t('detail.stepsTable.virtualNode')}</span>
                      )}
                    </td>
                    <td>
                      {dependencies || <span className="mv-table-dim">{t('detail.stepsTable.root')}</span>}
                    </td>
                    <td className="mv-col-tight">
                      {step.delaySeconds > 0
                        ? seconds(step.delaySeconds)
                        : <span className="mv-table-dim">—</span>}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      </CollapsibleSection>

      {/* Runs Section */}
      <CollapsibleSection
        className="workflow-runs-section"
        storageKey="milvaion.workflowDetail.runsOpen"
        icon="history"
        title={t('detail.sections.recentRuns')}
      >
        {runsLoading ? (
          <div className="loading-text">{t('detail.runs.loading')}</div>
        ) : runs.length === 0 ? (
          <div className="empty-runs">{t('detail.runs.empty')}</div>
        ) : (
          <>
            <div className="table-container mv-table-wrap">
              <table className="mv-table">
                <thead>
                  <tr>
                    <th>{t('detail.runs.run')}</th>
                    <th className="mv-col-tight">{t('common:fields.status')}</th>
                    <th className="mv-col-tight">{t('common:fields.startedAt')}</th>
                    <th className="mv-col-tight">{t('common:fields.duration')}</th>
                    <th className="mv-table-actions">{t('common:fields.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {runs.map(run => (
                    // Satırın tamamı tıklanabilir. Klavye için de erişilebilir olması gerekiyor,
                    // yoksa fareyle yapılabilen bir şey klavyeyle yapılamaz hale gelir; satır
                    // sonundaki View bağlantısı da bu yüzden duruyor.
                    <tr
                      key={run.id}
                      className="mv-table-row is-clickable"
                      onClick={() => navigate(`/workflows/${id}/runs/${run.id}`)}
                      onKeyDown={e => {
                        if (e.key === 'Enter' || e.key === ' ') {
                          e.preventDefault()
                          navigate(`/workflows/${id}/runs/${run.id}`)
                        }
                      }}
                      tabIndex={0}
                      role="link"
                      aria-label={t('detail.runs.openRun', { id: run.id.substring(0, 8) })}
                    >
                      <td>
                        {/* Why the run started sits under its id - it explains that run
                            rather than being something you scan a column of. */}
                        <code className="mv-table-code">{run.id.substring(0, 8)}…</code>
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
                        <span className="mv-table-muted">{run.triggerReason || t('detail.runs.noReason')}</span>
                      </td>
                      <td className="mv-col-tight">
                        <span className={`status-badge status-${workflowStatusColors[run.status]}`}>
                          {statusLabel(run.status)}
                        </span>
                      </td>
                      <td className="mv-col-tight">
                        {run.startTime
                          ? <span title={formatDate(run.startTime)}>{formatDate(run.startTime)}</span>
                          : run.scheduledAt
                            ? <span className="mv-table-muted" title={t('detail.runs.scheduledTitle')}>⏰ {formatDate(run.scheduledAt)}</span>
                            : <span className="mv-table-dim">—</span>}
                      </td>
                      <td className="mv-col-tight">
                        {run.durationMs
                          ? <span className="mv-duration-text">{formatDurationMs(run.durationMs)}</span>
                          : <span className="mv-table-dim">—</span>}
                      </td>
                      {/* Satır zaten gidiyor, ama bağlantının kendisi orta tıklama ve
                          "yeni sekmede aç" için gerekli. */}
                      <td className="mv-table-actions" onClick={e => e.stopPropagation()}>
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
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {totalRunsCount > runsPerPage && (
              <div className="pagination">
                <button
                  className="dtl-btn dtl-btn--secondary dtl-btn--sm"
                  onClick={() => loadRuns(currentPage - 1)}
                  disabled={currentPage === 1 || runsLoading}
                >
                  <Icon name="chevron_left" size={16} /> {t('common:actions.previous')}
                </button>
                <span className="pagination-info">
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
      </CollapsibleSection>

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
          }}
        />
      )}

      {/* Version History Modal */}
      {showVersionHistory && (
        <div className="modal-overlay" onClick={() => setShowVersionHistory(false)}>
          <div className="modal-content version-history-modal" onClick={e => e.stopPropagation()}>
            <div className="modal-header">
              <h2><Icon name="history" size={22} /> {t('detail.versions.title')}</h2>
              <button className="modal-close-btn" onClick={() => setShowVersionHistory(false)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>
            <div className="modal-body">
              {!workflow.workflowVersions || workflow.workflowVersions.length === 0 ? (
                <div className="empty-state">
                  <Icon name="info" size={24} />
                  <p>{t('detail.versions.empty')}</p>
                </div>
              ) : (
                <div className="version-history-list">
                  {workflow.workflowVersions.map((versionJson, index) => {
                    try {
                      // Check if already parsed or needs parsing
                      const version = typeof versionJson === 'string' ? JSON.parse(versionJson) : versionJson
                      const isExpanded = expandedVersions[index] ?? false
                      return (
                        <div key={index} className="version-card">
                          <div className="version-header" onClick={() => toggleVersionExpand(index)}>
                            <div className="version-header-left">
                              <span className="version-number">v{version.version}</span>
                              <span className={`version-badge ${version.isActive ? 'version-badge-active' : 'version-badge-inactive'}`}>
                                {version.isActive ? t('common:values.active') : t('common:values.inactive')}
                              </span>
                            </div>
                            <div className="version-header-right">
                              <div className="version-actions" onClick={e => e.stopPropagation()}>
                                <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => compareVersion(version.version)} title={t('detail.versions.compareTitle')}>
                                  <Icon name="difference" size={14} /> {t('detail.versions.compare')}
                                </button>
                                <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => restoreVersion(version.version)} title={t('detail.versions.restoreTitle')}>
                                  <Icon name="restore" size={14} /> {t('detail.restore.action')}
                                </button>
                              </div>
                              <span className="version-date">{formatDate(version.creationDate)}</span>
                              <Icon name={isExpanded ? 'expand_less' : 'expand_more'} size={24} />
                            </div>
                          </div>

                          {isExpanded && (
                            <div className="version-content">
                              {/* Basic Info */}
                              <div className="version-section">
                                <h4><Icon name="info" size={16} /> {t('detail.versions.basicInfo')}</h4>
                                <div className="version-details">
                                  {version.name && (
                                    <div className="version-row">
                                      <strong>{t('detail.versions.name')}</strong> <span>{version.name}</span>
                                    </div>
                                  )}
                                  {version.description && (
                                    <div className="version-row">
                                      <strong>{t('detail.versions.description')}</strong> <span>{version.description}</span>
                                    </div>
                                  )}
                                  {version.tags && (
                                    <div className="version-row">
                                      <strong>{t('detail.versions.tags')}</strong>
                                      <span className="version-tags">
                                        {version.tags.split(',').map((tag, i) => (
                                          <span key={i} className="version-tag">{tag.trim()}</span>
                                        ))}
                                      </span>
                                    </div>
                                  )}
                                </div>
                              </div>

                              {/* Configuration */}
                              <div className="version-section">
                                <h4><Icon name="settings" size={16} /> {t('detail.sections.configuration')}</h4>
                                <div className="version-details">
                                  <div className="version-row">
                                    <strong>{t('detail.versions.failureStrategy')}</strong> <span>{failureStrategyLabel(version.failureStrategy)}</span>
                                  </div>
                                  <div className="version-row">
                                    <strong>{t('detail.versions.maxStepRetries')}</strong> <span>{version.maxStepRetries}</span>
                                  </div>
                                  <div className="version-row">
                                    <strong>{t('detail.versions.timeout')}</strong> <span>{version.timeoutSeconds ? seconds(version.timeoutSeconds) : t('detail.config.noTimeout')}</span>
                                  </div>
                                  {version.cronExpression && (
                                    <div className="version-row">
                                      <strong>{t('detail.versions.schedule')}</strong> <span className="version-cron">{version.cronExpression}</span>
                                    </div>
                                  )}
                                  {version.lastScheduledRunAt && (
                                    <div className="version-row">
                                      <strong>{t('detail.versions.lastScheduled')}</strong> <span>{formatDate(version.lastScheduledRunAt)}</span>
                                    </div>
                                  )}
                                </div>
                              </div>

                              {/* Steps */}
                              <div className="version-section">
                                <h4><Icon name="account_tree" size={16} /> {t('detail.sections.steps', { total: version.steps?.length || 0 })}</h4>
                                {version.steps && version.steps.length > 0 ? (
                                  <div className="version-steps-list">
                                    {version.steps.sort((a, b) => a.order - b.order).map((step, i) => (
                                      <div key={i} className="version-step">
                                        <div className="version-step-header">
                                          <span className="version-step-order">#{step.order}</span>
                                          <strong>{step.stepName}</strong>
                                          {step.jobName && (
                                            <span className="version-step-job">
                                              <Icon name="work" size={14} />
                                              {step.jobName}
                                              {step.jobVersion && (
                                                <span className="job-version-badge">v{step.jobVersion}</span>
                                              )}
                                            </span>
                                          )}
                                        </div>
                                        <div className="version-step-details">
                                          {step.key && (
                                            <div className="version-step-row">
                                              <Icon name="key" size={14} />
                                              <span>{t('detail.versions.key')} <code className="inline-code">{step.key}</code></span>
                                            </div>
                                          )}
                                          {step.delaySeconds > 0 && (
                                            <div className="version-step-row">
                                              <Icon name="schedule" size={14} />
                                              <span>{t('detail.versions.delay', { value: step.delaySeconds })}</span>
                                            </div>
                                          )}
                                          {[[t('detail.versions.dataConfiguration'), step.config], [t('detail.versions.dataInput'), step.input], [t('detail.versions.dataPolicy'), step.policy]]
                                            .filter(([, value]) => value != null)
                                            .map(([label, value]) => (
                                              <div key={label} className="version-step-row version-step-data">
                                                <Icon name="data_object" size={14} />
                                                <div className="version-data-content">
                                                  <strong>{t('detail.versions.dataLabel', { label })}</strong>
                                                  <pre className="version-json">{JSON.stringify(value, null, 2)}</pre>
                                                </div>
                                              </div>
                                            ))}
                                        </div>
                                      </div>
                                    ))}
                                  </div>
                                ) : (
                                  <div className="version-empty">{t('detail.versions.noSteps')}</div>
                                )}
                              </div>

                              {/* Metadata */}
                              <div className="version-section version-metadata">
                                <h4><Icon name="person" size={16} /> {t('detail.versions.metadata')}</h4>
                                <div className="version-details">
                                  <div className="version-row">
                                    <strong>{t('detail.versions.createdBy')}</strong> <span>{version.creatorUserName || t('common:state.unknown')}</span>
                                  </div>
                                  {version.lastModifierUserName && (
                                    <>
                                      <div className="version-row">
                                        <strong>{t('detail.versions.lastModifiedBy')}</strong> <span>{version.lastModifierUserName}</span>
                                      </div>
                                      {version.lastModificationDate && (
                                        <div className="version-row">
                                          <strong>{t('detail.versions.modifiedAt')}</strong> <span>{formatDate(version.lastModificationDate)}</span>
                                        </div>
                                      )}
                                    </>
                                  )}
                                </div>
                              </div>
                            </div>
                          )}
                        </div>
                      )
                    } catch (err) {
                      console.error(`Failed to parse version ${index + 1}:`, err)
                      console.error('Raw version JSON:', versionJson)
                      return (
                        <div key={index} className="version-card error">
                          <Icon name="error" size={18} />
                          <span>{t('detail.versions.parseFailed', { number: index + 1 })}</span>
                        </div>
                      )
                    }
                  })}
                </div>
              )}
            </div>
          </div>
        </div>
      )}

      <Modal {...modalProps} />
    </div>
  )
}

export default WorkflowDetail

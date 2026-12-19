import { useState, useEffect, useCallback } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import { reportToTour } from '../../utils/tour'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import CronDisplay from '../../components/CronDisplay'
import TriggerWorkflowModal from '../../components/TriggerWorkflowModal'
import { formatDate, formatRelativeTime } from '../../utils/dateUtils'
import { formatPercent } from '../../i18n/format'
import WorkflowRunStrip, { AverageDuration } from './WorkflowRunStrip'
import useWorkflowListStats from './useWorkflowListStats'
import { RECENT_RUNS, listHasRuns, nextRun, nextRunFromList, summaryFromList } from './workflowListStats'
import { newestRun, rateTone, successOf, workflowState } from './workflowView'
import { RelativeTime, RunStatusBadge } from './WorkflowViewParts'
import './WorkflowList.css'
import './WorkflowView.css'
import { SkeletonGrid } from '../../components/Skeleton'
import Pagination from '../../components/Pagination'
import useInfiniteScroll from '../../hooks/useInfiniteScroll'
import TableActions, { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import { triggerResultModal } from '../../components/TriggerResult'
import ViewToggle from '../../components/ViewToggle'
import ImportButton from '../../components/ImportButton'
import { userCan } from '../../utils/permissions'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, ToolbarEnd } from '../../components/ListPage'
import useDataChanged from '../../hooks/useDataChanged'

const FAILURE_STRATEGIES = { 0: 'stopOnFirstFailure', 1: 'continueOnFailure', 2: 'retryThenStop', 3: 'retryThenContinue' }
const STATE_FILTERS = ['all', 'active', 'failing', 'inactive']
const SEARCH_DELAY_MS = 350

function NextRun({ next }) {
  const { t } = useTranslation('workflows')

  if (next.text) return <span className="wv-dim">{next.text}</span>

  return <span title={formatDate(next.at)}>{next.at <= new Date() ? t('nextRun.dueNow') : formatRelativeTime(next.at)}</span>
}

/** Share of the last runs that completed, coloured by how healthy that is. */
function SuccessRate({ summary }) {
  const { t } = useTranslation('workflowView')
  const success = successOf(summary?.runs)

  if (success.rate == null) return <span className="wv-dim">–</span>

  return (
    <span className={`wv-rate wv-${rateTone(success.rate)}`} title={t('list.successTitle', { completed: success.completed, finished: success.finished })}>
      {formatPercent(success.rate)}
    </span>
  )
}

/** The newest run: its status and how long ago it started. */
function LastRun({ summary }) {
  const run = newestRun(summary)

  if (!run) return <span className="wv-dim">–</span>

  return (
    <span className="wv-lastrun">
      <RunStatusBadge status={run.status} />
      <RelativeTime value={run.startTime ?? run.createdAt} />
    </span>
  )
}

/** Badges after a workflow's name: paused, has a draft, callable as a tool. */
function NameBadges({ workflow }) {
  const { t } = useTranslation('workflowView')

  return (
    <>
      {!workflow.isActive && <span className="wv-badge">{t('common:values.inactive')}</span>}
      {workflow.hasDraft && <span className="wv-badge is-accent is-dashed" title={t('list.draftTitle')}>{t('list.draft')}</span>}
      {workflow.exposeAsTool && <span className="wv-badge is-violet" title={t('list.toolTitle')}>{t('list.tool')}</span>}
    </>
  )
}

/** How a workflow starts on its own: its schedule, or by hand only. */
function Schedule({ workflow }) {
  const { t } = useTranslation('workflows')

  if (!workflow.cronExpression) return <span className="wv-badge">{t('list.manual')}</span>

  return (
    <span className="wv-badge is-accent" title={workflow.cronExpression}>
      <Icon name="schedule" size={12} />
      <CronDisplay expression={workflow.cronExpression} showTooltip={false} />
    </span>
  )
}

function WorkflowList() {
  const { t } = useTranslation('workflows')
  const { t: tv } = useTranslation('workflowView')
  const failureStrategyLabel = (strategy) => FAILURE_STRATEGIES[strategy] ? t(`failureStrategy.${FAILURE_STRATEGIES[strategy]}`) : undefined
  const [workflows, setWorkflows] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [triggerTarget, setTriggerTarget] = useState(null) // workflow to trigger

  // The name or tag searched for; the API filters by it, so it applies to every page.
  const [searchInput, setSearchInput] = useState('')
  const [searchTerm, setSearchTerm] = useState('')
  // Which workflows of those loaded are shown. Worked out here from what the list carries.
  const [stateFilter, setStateFilter] = useState('all')

  /*
   * Server-side paging. The list used to ask for everything in one request, which is
   * fine until an installation has more workflows than fit comfortably in one payload -
   * and by then the page is already slow for everyone who opens it.
   */
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)

  // Card view scrolls, table view pages. Both read the same server pages; only the way
  // they are presented differs, so the preference is worth remembering per user.
  const [viewMode, setViewMode] = useState(() => localStorage.getItem('workflowListViewMode') || 'table')

  const [cardWorkflows, setCardWorkflows] = useState([])
  const [cardPage, setCardPage] = useState(1)
  const [cardHasMore, setCardHasMore] = useState(false)
  const [loadingMore, setLoadingMore] = useState(false)

  const navigate = useNavigate()
  const { modalProps, showConfirm, showSuccess, showError, showModal } = useModal()

  const readList = (response) => ({
    items: response?.data?.data || response?.data || [],
    total: response?.data?.totalDataCount ?? response?.totalDataCount ?? 0,
  })

  const searchParams = useCallback(() => searchTerm ? { searchTerm } : {}, [searchTerm])

  const loadWorkflows = useCallback(async ({ silent = false } = {}) => {
    try {
      if (!silent) setLoading(true)
      const { items, total } = readList(await workflowService.getAll({ pageNumber: page, rowCount: pageSize, ...searchParams() }))

      setWorkflows(items)
      setTotalCount(total)
      setError(null)
    } catch (err) {
      setError(t('list.loadFailed'))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [page, pageSize, searchParams, t])

  const cardPageSize = 20

  const loadCardWorkflows = useCallback(async (targetPage) => {
    try {
      if (targetPage === 1) setLoading(true)
      else setLoadingMore(true)

      const { items, total } = readList(await workflowService.getAll({ pageNumber: targetPage, rowCount: cardPageSize, ...searchParams() }))

      // Appending rather than replacing is what makes this infinite scroll; page 1 still
      // replaces, so a refresh after a delete does not duplicate rows.
      setCardWorkflows(prev => targetPage === 1 ? items : [...prev, ...items])
      setTotalCount(total)
      setCardHasMore(targetPage * cardPageSize < total)
      setError(null)
    } catch (err) {
      setError(t('list.loadFailed'))
      console.error(err)
    } finally {
      setLoading(false)
      setLoadingMore(false)
    }
  }, [searchParams, t])

  // The cards already loaded, read again without going back to the first page.
  useDataChanged(() => {
    if (viewMode === 'table') return loadWorkflows({ silent: true })

    const rowCount = cardPage * cardPageSize

    return workflowService.getAll({ pageNumber: 1, rowCount, ...searchParams() })
      .then(readList)
      .then(({ items, total }) => {
        setCardWorkflows(items)
        setTotalCount(total)
        setCardHasMore(rowCount < total)
      })
      .catch(err => console.error(err))
  })

  useEffect(() => {
    if (viewMode === 'table') loadWorkflows()
  }, [viewMode, loadWorkflows])

  useEffect(() => {
    if (viewMode === 'card') loadCardWorkflows(cardPage)
  }, [viewMode, cardPage, loadCardWorkflows])

  // Typing waits a moment before it asks the API; every new term starts from the first page.
  useEffect(() => {
    const term = searchInput.trim()

    if (term === searchTerm) return

    const timer = setTimeout(() => {
      setSearchTerm(term)
      setPage(1)
      setCardPage(1)
    }, SEARCH_DELAY_MS)

    return () => clearTimeout(timer)
  }, [searchInput, searchTerm])

  const sentinelRef = useInfiniteScroll({
    hasMore: cardHasMore,
    loading: loadingMore || loading,
    onLoadMore: () => setCardPage(p => p + 1),
    enabled: viewMode === 'card',
  })

  const toggleViewMode = (mode) => {
    setViewMode(mode)
    localStorage.setItem('workflowListViewMode', mode)

    // Each view keeps its own position; resetting avoids showing a stale half-loaded list.
    setCardPage(1)
    setPage(1)
  }

  // What the current view has loaded, so the card markup and the table can share helpers.
  const loadedWorkflows = viewMode === 'card' ? cardWorkflows : workflows

  // The list carries the runs since 2.0; an older server is asked for them per workflow.
  const serverStats = listHasRuns(loadedWorkflows)
  const { stats, upcoming, refresh: refreshStats } = useWorkflowListStats(loadedWorkflows, !serverStats && loadedWorkflows.length > 0)

  const summaryOf = (workflow) => serverStats ? summaryFromList(workflow) : stats.get(workflow.id)
  const nextRunOf = (workflow) => serverStats ? nextRunFromList(workflow) : nextRun(workflow, stats.get(workflow.id)?.scheduled, upcoming)
  const stateOf = (workflow) => workflowState(workflow, newestRun(summaryOf(workflow)))

  const stateCounts = loadedWorkflows.reduce((counts, workflow) => {
    counts[stateOf(workflow)]++
    return counts
  }, { all: loadedWorkflows.length, active: 0, failing: 0, inactive: 0 })

  // A failing workflow is still an active one; the Active filter shows both.
  const visibleWorkflows = stateFilter === 'all'
    ? loadedWorkflows
    : loadedWorkflows.filter(workflow => stateFilter === 'active' ? workflow.isActive : stateOf(workflow) === stateFilter)

  const runningNow = loadedWorkflows.filter(workflow => newestRun(summaryOf(workflow))?.status === 1).length
  const filterCount = (filter) => filter === 'active' ? stateCounts.active + stateCounts.failing : stateCounts[filter]

  const reload = useCallback(() => {
    if (viewMode === 'card') {
      setCardPage(1)
      loadCardWorkflows(1)
    } else {
      loadWorkflows()
    }
  }, [viewMode, loadCardWorkflows, loadWorkflows])

  const handleTrigger = (workflow) => setTriggerTarget(workflow)

  const handleDelete = async (workflow) => {
    const confirmed = await showConfirm(
      t('delete.confirm', { name: workflow.name }),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = await workflowService.delete(workflow.id)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('delete.failed')
        await showError(message)
        return
      }

      reportToTour('workflow deleted')

      // Deleting the last row of the last page would otherwise leave the user on an
      // empty page with no indication of why.
      if (viewMode === 'table' && workflows.length === 1 && page > 1) {
        setPage(page - 1)
      } else {
        reload()
      }

      await showSuccess(t('delete.done'))
    } catch (err) {
      await showError(t('delete.failedRetry'))
      console.error(err)
    }
  }

  const header = (
    <ListHeader
      icon="account_tree"
      title={t('list.title')}
      meta={<>
        <span>{tv('list.total', { count: totalCount || loadedWorkflows.length })}</span>
        {runningNow > 0 && <span className="is-good"><span className="wv-dot is-pulse" />{tv('list.runningNow', { count: runningNow })}</span>}
        {stateCounts.failing > 0 && <span className="is-bad">{tv('list.failingNow', { count: stateCounts.failing })}</span>}
      </>}
      actions={<>
        <ImportButton />
        {userCan('WorkflowManagement.Create') && (
          <Link to="/workflows/templates" className="dtl-btn" data-tour="workflows.templates">
            <Icon name="dashboard_customize" size={18} />
            {t('list.templates')}
          </Link>
        )}
        <Link to="/workflows/new/builder" className="dtl-btn dtl-btn--primary" data-tour="workflows.new">
          <Icon name="add" size={18} />
          {t('list.create')}
        </Link>
      </>}
    />
  )

  const toolbar = (
    <ListToolbar>
      <ListSearch value={searchInput} onChange={setSearchInput} placeholder={tv('list.searchPlaceholder')} />
      <SegmentedFilter
        label={tv('list.filterLabel')}
        title={tv('list.filterTitle')}
        value={stateFilter}
        onChange={setStateFilter}
        options={STATE_FILTERS.map(filter => ({ value: filter, label: tv(`list.filters.${filter}`), count: filterCount(filter) }))}
      />
      <ToolbarEnd>
        <ViewToggle
          value={viewMode}
          onChange={toggleViewMode}
          options={[
            { value: 'table', icon: 'table_rows', label: t('list.viewTable') },
            { value: 'card', icon: 'view_list', label: t('list.viewCards') },
          ]}
        />
      </ToolbarEnd>
    </ListToolbar>
  )

  if (loading && loadedWorkflows.length === 0) {
    return (
      <div className="page wv-page">
        {header}
        {toolbar}
        <SkeletonGrid cards={6} lines={3} />
      </div>
    )
  }

  const emptyState = loadedWorkflows.length === 0 && !searchTerm
    ? (
      <div className="wv-list-empty">
        <Icon name="account_tree" size={40} />
        <h3>{t('list.emptyTitle')}</h3>
        <p>{t('list.emptyText')}</p>
        {userCan('WorkflowManagement.Create') && <Link to="/workflows/templates" className="dtl-btn">{t('list.templates')}</Link>}
        <Link to="/workflows/new/builder" className="dtl-btn dtl-btn--primary" data-tour="workflows.new">{t('list.create')}</Link>
      </div>
    )
    : <div className="wv-list-empty"><p>{t('list.empty')}</p></div>

  const rowActions = (workflow) => (
    <TableActions>
      <ActionButton
        intent="primary"
        icon="play_arrow"
        data-tour="workflow.run" title={t('list.runWorkflow')}
        onClick={() => handleTrigger(workflow)}
        disabled={!workflow.isActive}
      />
      <ActionButton intent="edit" icon="visibility" data-tour="workflows.open" title={t('list.viewWorkflow')} to={`/workflows/${workflow.id}`} />
      <ActionButton intent="danger" icon="delete" data-tour="workflow.delete" title={t('list.deleteWorkflow')} onClick={() => handleDelete(workflow)} />
    </TableActions>
  )

  return (
    <div className="page wv-page">
      {header}
      {toolbar}

      {error && <div className="wv-callout is-bad" role="alert">{error}</div>}

      {viewMode === 'card' ? (
        visibleWorkflows.length === 0 ? <div className="wv-card">{emptyState}</div> : (
          <div className="wv-list-cards">
            {visibleWorkflows.map(workflow => {
              const summary = summaryOf(workflow)
              const state = stateOf(workflow)

              return (
                <div key={workflow.id} className={`wv-wfcard is-${state}`} onClick={() => navigate(`/workflows/${workflow.id}`)}>
                  <div className="wv-wfcard-h">
                    <div className="wv-title">
                      <Link to={`/workflows/${workflow.id}`} className="wv-cell-primary" onClick={e => e.stopPropagation()}>
                        {workflow.name}
                        <NameBadges workflow={workflow} />
                      </Link>
                      <span className="wv-cell-sub">
                        v{workflow.version} · {t('list.steps', { count: workflow.stepCount })} · {failureStrategyLabel(workflow.failureStrategy)}
                      </span>
                    </div>
                    <LastRun summary={summary} />
                  </div>
                  {workflow.description && <p className="wv-wfcard-desc">{workflow.description}</p>}
                  <WorkflowRunStrip workflowId={workflow.id} summary={summary} size="lg" />
                  <div className="wv-wfcard-facts">
                    <span className="wv-fact"><span className="wv-fact-l">{tv('list.columns.success')}</span><span className="wv-fact-v"><SuccessRate summary={summary} /></span></span>
                    <span className="wv-fact"><span className="wv-fact-l">{t('list.average')}</span><span className="wv-fact-v"><AverageDuration summary={summary} /></span></span>
                    <span className="wv-fact"><span className="wv-fact-l">{t('list.nextRun')}</span><span className="wv-fact-v"><NextRun next={nextRunOf(workflow)} /></span></span>
                    <span className="wv-fact"><span className="wv-fact-l">{t('list.columns.schedule')}</span><span className="wv-fact-v">{workflow.cronExpression ? <CronDisplay expression={workflow.cronExpression} showTooltip={false} /> : <span className="wv-dim">{t('list.manual')}</span>}</span></span>
                  </div>
                  <div className="wv-wfcard-foot" onClick={e => e.stopPropagation()}>
                    {workflow.tags && workflow.tags.split(',').map((tag, i) => <span key={i} className="wv-tag">{tag.trim()}</span>)}
                    <div className="wv-actions">{rowActions(workflow)}</div>
                  </div>
                </div>
              )
            })}
          </div>
        )
      ) : (
        <div className="wv-card">
          <div className="wv-table-scroll">
            <table className="wv-table">
              <thead>
                <tr>
                  <th>{t('list.columns.workflow')}</th>
                  <th>{t('list.columns.schedule')}</th>
                  <th>{tv('list.columns.lastRuns', { count: RECENT_RUNS })}</th>
                  <th className="is-num">{tv('list.columns.success')}</th>
                  <th className="is-tight">{t('list.average')}</th>
                  <th className="is-tight">{t('list.nextRun')}</th>
                  <th className="is-tight">{tv('list.columns.lastRun')}</th>
                  <th className="is-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {visibleWorkflows.length === 0 ? (
                  <tr><td colSpan={8}>{emptyState}</td></tr>
                ) : visibleWorkflows.map(workflow => {
                  const summary = summaryOf(workflow)

                  return (
                    <tr
                      key={workflow.id}
                      className={'is-clickable' + (workflow.isActive ? '' : ' is-idle')}
                      onClick={() => navigate(`/workflows/${workflow.id}`)}
                    >
                      <td>
                        <Link to={`/workflows/${workflow.id}`} className="wv-cell-primary" onClick={e => e.stopPropagation()}>
                          {workflow.name}
                          <NameBadges workflow={workflow} />
                        </Link>
                        <span className="wv-cell-sub" title={workflow.description || undefined}>
                          {[`v${workflow.version}`, t('list.steps', { count: workflow.stepCount }), failureStrategyLabel(workflow.failureStrategy), workflow.description].filter(Boolean).join(' · ')}
                        </span>
                      </td>
                      <td><Schedule workflow={workflow} /></td>
                      <td><WorkflowRunStrip workflowId={workflow.id} summary={summary} /></td>
                      <td className="is-num"><SuccessRate summary={summary} /></td>
                      <td className="is-tight"><AverageDuration summary={summary} /></td>
                      <td className="is-tight"><NextRun next={nextRunOf(workflow)} /></td>
                      <td className="is-tight"><LastRun summary={summary} /></td>
                      <td className="is-actions" onClick={e => e.stopPropagation()}>{rowActions(workflow)}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          {workflows.length > 0 && (
            <TableFooter totalCount={totalCount} noun={t('list.footerNoun')}>
              <Pagination
                page={page}
                pageSize={pageSize}
                totalCount={totalCount}
                onPageChange={setPage}
                onPageSizeChange={(size) => {
                  setPageSize(size)
                  setPage(1)
                }}
              />
            </TableFooter>
          )}
        </div>
      )}

      {/* Card view streams; table view pages. Mixing the two would mean the scroll
          position and the page number disagreeing about where the user is. */}
      {viewMode === 'card' && (
        <>
          <div ref={sentinelRef} className="wv-sentinel" />
          {loadingMore && <div className="wv-list-more">{t('list.loadingMore')}</div>}
          {!cardHasMore && cardWorkflows.length > 0 && (
            <div className="wv-list-more">{t('list.allLoaded', { total: totalCount })}</div>
          )}
        </>
      )}

      {triggerTarget && (
        <TriggerWorkflowModal
          workflowId={triggerTarget.id}
          onClose={(errMsg) => {
            setTriggerTarget(null)
            if (errMsg) showError(errMsg)
          }}
          onSuccess={(runId, executeAt) => {
            const workflowId = triggerTarget.id

            setTriggerTarget(null)
            if (serverStats) reload()
            else refreshStats(workflowId)

            /* The page no longer navigates on its own. It used to jump to the run and
               raise a dialog on top of it, so the dialog reported an id for a page the
               user was already looking at. Now the dialog leads and the button decides. */
            showModal(triggerResultModal({
              title: executeAt ? t('triggerResult.scheduled', { date: formatDate(executeAt) }) : t('triggerResult.triggered'),
              label: t('triggerResult.runId'),
              id: runId,
              goToLabel: t('triggerResult.goToRun'),
              to: `/workflows/${workflowId}/runs/${runId}`,
              navigate,
            }))
          }}
        />
      )}

      <Modal {...modalProps} />
    </div>
  )
}

export default WorkflowList

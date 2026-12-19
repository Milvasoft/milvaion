import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import { t as translate } from '../../i18n'
import activityLogService from '../../services/activityLogService'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import JsonView from '../../components/JsonView'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import Pagination from '../../components/Pagination'
import { TableFooter, TimeCell } from '../../components/TableParts'
import { ListToolbar, ListSearch } from '../../components/ListPage'
import { OUTCOMES, keyOf, actorKey } from '../AuditForwarders/auditForwarders'
import { activityName, activityStyle } from './activityNames'
import './ActivityLogList.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import useDataChanged from '../../hooks/useDataChanged'

// The keys of the activity types under users:activity.types; the verb prefix also picks the colour.
const activityKeys = {
  0: 'createUser',
  1: 'updateUser',
  2: 'deleteUser',
  3: 'createRole',
  4: 'updateRole',
  5: 'deleteRole',
  6: 'createNamespace',
  7: 'updateNamespace',
  8: 'deleteNamespace',
  9: 'createResourceGroup',
  10: 'updateResourceGroup',
  11: 'deleteResourceGroup',
  12: 'createContent',
  13: 'updateContent',
  14: 'deleteContent',
  15: 'updateLanguages',
  16: 'createScheduledJob',
  17: 'updateScheduledJob',
  18: 'deleteScheduledJob',
  19: 'updateFailedOccurrence',
  20: 'deleteFailedOccurrence',
  21: 'deleteJobOccurrence',
}

// Records that have a page of their own; a log row about one of them links to it.
const targetRoutes = {
  ScheduledJob: id => `/jobs/${id}`,
  JobOccurrence: id => `/occurrences/${id}`,
  FailedOccurrence: id => `/failed-executions/${id}`,
  Workflow: id => `/workflows/${id}`,
  WorkflowRun: id => `/workflow-runs/${id}`,
  Worker: id => `/workers/${id}`,
  AiEvalDataset: id => `/ai-evals/${id}`,
}

// The page of the record a log row is about, or null: none for a deleted record or a list of ids.
function targetPath(log) {
  const name = activityName(log?.activity)
  // TriggerScheduledJob records the id of the run it started; older rows call that run a ScheduledJob.
  const route = targetRoutes[name === 'TriggerScheduledJob' ? 'JobOccurrence' : log?.targetType]
  if (!route || !log.targetId || log.targetId.includes(',')) return null
  if (name.startsWith('Delete')) return null
  return route(encodeURIComponent(log.targetId))
}

const activityIcons = {
  0: 'person_add', 1: 'edit', 2: 'person_remove',
  3: 'add_circle', 4: 'edit', 5: 'remove_circle',
  6: 'create_new_folder', 7: 'edit', 8: 'folder_delete',
  9: 'library_add', 10: 'edit', 11: 'delete',
  12: 'note_add', 13: 'edit_note', 14: 'delete',
  15: 'translate', 16: 'schedule', 17: 'edit', 18: 'delete',
  19: 'edit', 20: 'delete', 21: 'delete',
}

const actorIcons = { User: 'person', ApiKey: 'vpn_key', Mcp: 'hub', Assistant: 'smart_toy', System: 'settings', Anonymous: 'person_off' }

const getActivityColor = (log) => {
  const outcome = keyOf(OUTCOMES, log.outcome)
  if (outcome === 'Denied' || outcome === 'Failed') return 'activity-delete'
  return activityStyle(log.activity)
}

// An icon for activities the table above does not name, by the kind of chip.
const styleIcons = { 'activity-create': 'add_circle', 'activity-update': 'edit', 'activity-delete': 'delete', 'activity-neutral': 'bolt' }
const nameIcons = { Login: 'login', LoginFailed: 'login', AccessDenied: 'block', ApiKeyRejected: 'key_off' }
const iconOf = (log) => activityIcons[log.activity] || nameIcons[activityName(log.activity)] || styleIcons[activityStyle(log.activity)] || 'info'

const parseDetails = (details) => {
  if (!details) return null
  try {
    return JSON.parse(details)
  } catch {
    return details
  }
}

function ActivityLogList() {
  const { t, i18n } = useTranslation('users')
  const { t: ta } = useTranslation('audit')
  const [logs, setLogs] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [outcomeFilter, setOutcomeFilter] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)
  const [selected, setSelected] = useState(null)
  const [chain, setChain] = useState(null)

  const canVerify = userCan('App.SuperAdmin')

  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setCurrentPage(1)
    }, 500)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadLogs = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) setLoading(true)
      setError(null)

      const requestBody = {
        pageNumber: currentPage,
        rowCount: pageSize
      }

      const criterias = []
      if (debouncedSearchTerm) criterias.push({ filterBy: 'UserName', value: debouncedSearchTerm, type: 1 }) // Contains
      if (outcomeFilter !== '') criterias.push({ filterBy: 'Outcome', value: Number(outcomeFilter), type: 5 }) // Equals
      if (criterias.length > 0) requestBody.filtering = { criterias }

      const response = await activityLogService.getAll(requestBody)
      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setLogs(data)
      setTotalCount(total)
    } catch (err) {
      setError(getApiErrorMessage(err, translate('users:activity.loadFailed')))
      console.error(err)
    } finally {
      if (showLoading) setLoading(false)
    }
  }, [currentPage, pageSize, debouncedSearchTerm, outcomeFilter])

  useDataChanged(() => loadLogs())

  // Only the first load swaps the page for a skeleton; a search or page change refreshes in
  // place so the search box keeps its focus while typing.
  const loadedOnce = useRef(false)
  useEffect(() => {
    loadLogs(!loadedOnce.current)
    loadedOnce.current = true
  }, [loadLogs])

  const totalPages = Math.ceil(totalCount / pageSize)

  const handlePageChange = (newPage) => {
    if (newPage >= 1 && newPage <= totalPages) {
      setCurrentPage(newPage)
    }
  }

  const verifyChain = async () => {
    setChain({ running: true })
    try {
      const response = await activityLogService.verifyChain()
      reportToTour('chain checked')
      setChain(response?.data || response)
    } catch (err) {
      setChain({ failed: getApiErrorMessage(err, ta('chain.failed')) })
    }
  }

  // The server builds some labels as "{record} silme"; start every label with a capital letter.
  const activityLabel = (log) => {
    const label = log.activityDescription || (activityKeys[log.activity] ? t(`activity.types.${activityKeys[log.activity]}`) : t('activity.unknown', { code: log.activity }))
    return label ? label.charAt(0).toLocaleUpperCase(i18n.language) + label.slice(1) : label
  }

  const outcomeBadge = (log) => {
    const outcome = keyOf(OUTCOMES, log.outcome)
    if (!outcome || outcome === 'Success') return null
    return <span className="ds-badge ds-badge-error">{ta(`outcomes.${outcome}`)}</span>
  }

  const chainBanner = () => {
    if (!chain) return null
    if (chain.running) return <div className="activity-chain is-running" role="status"><Icon name="sync" size={18} /><span>{ta('chain.running')}</span></div>
    if (chain.failed) return <div className="activity-chain is-broken" role="alert"><Icon name="error" size={18} /><span>{chain.failed}</span></div>
    if (chain.valid) {
      return (
        <div className="activity-chain is-valid" role="status">
          <Icon name="verified" size={18} />
          <span>{ta('chain.valid', { count: chain.checkedRows, first: chain.firstChainIndex ?? 0, last: chain.lastChainIndex ?? 0 })}{chain.unsealedRows > 0 ? ` ${ta('chain.unsealed', { count: chain.unsealedRows })}` : ''}</span>
        </div>
      )
    }
    return (
      <div className="activity-chain is-broken" role="alert">
        <Icon name="gpp_bad" size={18} />
        <span>{ta('chain.broken', { index: chain.brokenAtChainIndex, id: chain.brokenRowId })} {chain.problem}</span>
      </div>
    )
  }

  if (loading) return <SkeletonTable rows={pageSize} columns={5} />
  if (error) return <div className="error">{error}</div>

  const filtered = searchTerm || outcomeFilter !== ''

  return (
    <div className="page activity-log-list">
      <PageHeader icon="history" title={t('activity.title')} count={totalCount}>
        {canVerify && (
          <button className="create-btn activity-verify-btn" data-tour="activity-logs.verify" onClick={verifyChain} disabled={chain?.running}>
            <Icon name={chain?.running ? 'sync' : 'verified_user'} size={18} />
            <span>{ta('chain.verify')}</span>
          </button>
        )}
      </PageHeader>

      {chainBanner()}

      {(logs.length > 0 || filtered) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('users.searchPlaceholder')} />
          <div className="activity-outcome-filter">
            <Select value={outcomeFilter} onChange={(e) => { setOutcomeFilter(e.target.value); setCurrentPage(1) }} aria-label={ta('columns.outcome')}>
              <option value="">{ta('outcomes.all')}</option>
              {OUTCOMES.map(outcome => <option key={outcome.value} value={outcome.value}>{ta(`outcomes.${outcome.key}`)}</option>)}
            </Select>
          </div>
        </ListToolbar>
      )}

      {logs.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="history" size={64} />
          </div>
          <h3>{t('activity.empty.title')}</h3>
          <p>{filtered ? t('activity.empty.noMatch') : t('activity.empty.none')}</p>
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('users.columns.user')}</th>
                  <th>{t('activity.columns.activity')}</th>
                  <th>{ta('columns.target')}</th>
                  <th className="mv-col-tight">{t('activity.columns.when')}</th>
                </tr>
              </thead>
              <tbody>
                {logs.map(log => {
                  const actor = actorKey(log.actorType)
                  return (
                    <tr key={log.id} className="mv-table-row is-clickable" onClick={() => setSelected(log)}>
                      <td>
                        <span className="mv-table-primary activity-user">
                          {actor && <span className="activity-actor" title={ta(`actors.${actor}`)}><Icon name={actorIcons[actor] || 'person'} size={14} /></span>}
                          {log.userName}
                        </span>
                        <span className="mv-table-muted">{log.ipAddress || `#${log.id}`}</span>
                      </td>
                      <td>
                        <div className="activity-cell">
                          <span className={`activity-badge ${getActivityColor(log)}`}>
                            <Icon name={iconOf(log)} size={14} />
                            <span>{activityLabel(log)}</span>
                          </span>
                          {outcomeBadge(log)}
                        </div>
                      </td>
                      <td>
                        {log.targetType ? (
                          <>
                            <span className="mv-table-primary activity-target-type">{log.targetType}</span>
                            {log.targetId && (targetPath(log)
                              ? <Link to={targetPath(log)} className="activity-target-id activity-target-link" onClick={(e) => e.stopPropagation()} title={ta('detail.openTarget')}>{log.targetId}</Link>
                              : <span className="mv-table-muted activity-target-id">{log.targetId}</span>)}
                          </>
                        ) : <span className="mv-table-muted">—</span>}
                      </td>
                      <td className="mv-col-tight">
                        <TimeCell value={log.activityDate} />
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={totalCount} noun={t('activity.noun', { count: totalCount })}>
            <Pagination
              page={currentPage}
              pageSize={pageSize}
              totalCount={totalCount}
              onPageChange={handlePageChange}
              onPageSizeChange={(size) => { setPageSize(size); setCurrentPage(1) }}
            />
          </TableFooter>
        </div>
      )}

      {selected && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setSelected(null) }}>
          <div className="activity-detail" role="dialog" aria-modal="true" aria-label={ta('detail.title')}>
            <div className="activity-detail-header">
              <div>
                <h2>{activityLabel(selected)}</h2>
                <span className="mv-table-muted">#{selected.id}</span>
              </div>
              <button className="modal-close-btn" onClick={() => setSelected(null)} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>
            <div className="activity-detail-body">
              <dl className="activity-facts">
                <dt>{ta('detail.when')}</dt>
                <dd><TimeCell value={selected.activityDate} /></dd>
                <dt>{ta('detail.outcome')}</dt>
                <dd>{ta(`outcomes.${keyOf(OUTCOMES, selected.outcome) || 'Success'}`)}</dd>
                <dt>{ta('detail.who')}</dt>
                <dd>{selected.userName}{actorKey(selected.actorType) ? ` · ${ta(`actors.${actorKey(selected.actorType)}`)}` : ''}</dd>
                <dt>{ta('detail.address')}</dt>
                <dd>{selected.ipAddress || '—'}</dd>
                <dt>{ta('detail.userAgent')}</dt>
                <dd className="activity-mono">{selected.userAgent || '—'}</dd>
                <dt>{ta('columns.target')}</dt>
                <dd>
                  {selected.targetType ? `${selected.targetType}${selected.targetId ? ` · ${selected.targetId}` : ''}` : '—'}
                  {targetPath(selected) && (
                    <Link to={targetPath(selected)} className="activity-target-open">
                      <Icon name="open_in_new" size={14} />
                      {ta('detail.openTarget')}
                    </Link>
                  )}
                </dd>
                <dt>{ta('detail.correlationId')}</dt>
                <dd className="activity-mono">{selected.correlationId || '—'}</dd>
                <dt>{ta('detail.chain')}</dt>
                <dd className="activity-mono">{selected.chainIndex ? `${selected.chainIndex} · ${selected.hash}` : ta('detail.notSealed')}</dd>
              </dl>
              <h3>{ta('detail.details')}</h3>
              {selected.details ? <JsonView data={parseDetails(selected.details)} /> : <p className="mv-table-muted">{ta('detail.noDetails')}</p>}
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default ActivityLogList

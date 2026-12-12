import { useState, useEffect, useCallback } from 'react'
import { useNavigate } from 'react-router-dom'
import failedOccurrenceService from '../../services/failedOccurrenceService'
import Modal from '../../components/Modal'
import Icon from '../../components/Icon'
import Pagination from '../../components/Pagination'
import TableActions, { ActionButton } from '../../components/TableActions'
import {
  SelectionBar,
  BulkDeleteButton,
  TimeCell,
  TableEmpty,
  TableFooter,
} from '../../components/TableParts'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonTable } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import './FailedOccurrenceList.css'
import Select from '../../components/Select'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, FilterPanel, FilterField, ClearFilters } from '../../components/ListPage'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import { issueTrackerService } from '../../services/issueTrackerService'
import { JiraIssueBadge, JiraSettingsModal } from './JiraIssues'

/** The one thing this page is read for: what is still outstanding. */
const getResolvedFilters = () => [
  { value: null, label: translate('common:values.all') },
  { value: false, label: translate('executions:failed.unresolved') },
  { value: true, label: translate('executions:failed.resolved') },
]

// The value is stored with the resolution as it is; only the label is translated.
const RESOLUTION_ACTIONS = [
  { value: 'Manually resolved', labelKey: 'failed.actions.manual' },
  { value: 'Retried manually', labelKey: 'failed.actions.retried' },
  { value: 'Fixed data and re-queued', labelKey: 'failed.actions.fixedData' },
  { value: 'Ignored - invalid data', labelKey: 'failed.actions.ignoredInvalid' },
  { value: 'Ignored - duplicate', labelKey: 'failed.actions.ignoredDuplicate' },
  { value: 'Fixed configuration', labelKey: 'failed.actions.fixedConfig' },
  { value: 'Other', labelKey: 'failed.actions.other' },
]

const FAILURE_TYPES = [
  { value: '1', labelKey: 'failureTypes.maxRetries' },
  { value: '2', labelKey: 'failureTypes.timeout' },
  { value: '3', labelKey: 'failureTypes.workerCrash' },
  { value: '4', labelKey: 'failureTypes.invalidData' },
  { value: '5', labelKey: 'failureTypes.externalDependency' },
  { value: '6', labelKey: 'failureTypes.unhandledException' },
  { value: '7', labelKey: 'failureTypes.cancelled' },
  { value: '8', labelKey: 'failureTypes.zombie' },
]

function FailedOccurrenceList() {
  const { t } = useTranslation('executions')
  const navigate = useNavigate()
  const [jobs, setJobs] = useState([])
  // Jira issues of the rows on the page, by failure id.
  const [issues, setIssues] = useState({})
  const [jiraOpen, setJiraOpen] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)
  const [filterResolved, setFilterResolved] = useState(null) // null = all, true = resolved, false = unresolved
  const [filterFailureType, setFilterFailureType] = useState(null)
  const [selectedJobs, setSelectedJobs] = useState([])
  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => {
    const saved = localStorage.getItem('failedOccurrences_autoRefresh')
    return saved !== null ? saved === 'true' : true
  })
  const [lastRefreshTime, setLastRefreshTime] = useState(null)

  const { modalProps: deleteModalProps, showConfirm, showSuccess, showError } = useModal()
  const { modalProps: resolveModalProps, showModal } = useModal()

  // Debounce search term
  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setCurrentPage(1)
    }, 500)

    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadJobs = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) {
        setLoading(true)
      }
      setError(null)

      const requestBody = {
        pageNumber: currentPage,
        rowCount: pageSize
      }

      // Add search term
      if (debouncedSearchTerm) {
        requestBody.searchTerm = debouncedSearchTerm
      }

      // Build filtering criteria
      const criterias = []

      // Filter by resolved status
      if (filterResolved !== null) {
        criterias.push({
          filterBy: "Resolved",
          value: filterResolved,
          type: 5 // Equals
        })
      }

      // Filter by failure type
      if (filterFailureType !== null) {
        criterias.push({
          filterBy: "FailureType",
          value: filterFailureType,
          type: 5 // Equals
        })
      }

      if (criterias.length > 0) {
        requestBody.filtering = { criterias }
      }

      const response = await failedOccurrenceService.getAll(requestBody)

      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setJobs(data)

      // Issues are a side note of the rows: a list without them is still the list.
      if (data?.length > 0) {
        issueTrackerService.getIssues(data.map(j => j.id))
          .then(r => setIssues(Object.fromEntries((r?.data ?? []).map(i => [i.failedOccurrenceId, i]))))
          .catch(() => setIssues({}))
      }
      setTotalCount(total)
      setLastRefreshTime(new Date())
    } catch (err) {
      setError(getApiErrorMessage(err, translate('executions:failed.loadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [filterResolved, filterFailureType, currentPage, pageSize, debouncedSearchTerm])

  useEffect(() => {
    loadJobs(true) // Always show loading on navigation

    // Auto-refresh every 30 seconds
    const refreshInterval = setInterval(() => {
      if (autoRefreshEnabled) {
        loadJobs(false) // Don't show loading on auto-refresh
      }
    }, 30000) // 30 seconds

    return () => clearInterval(refreshInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [filterResolved, filterFailureType, currentPage, pageSize, debouncedSearchTerm, autoRefreshEnabled])

  // Clear selection when filters change
  useEffect(() => {
    setSelectedJobs([])
  }, [currentPage, filterResolved, filterFailureType])

  const handleSelectAll = (e) => {
    if (e.target.checked) {
      setSelectedJobs(jobs.map(job => job.id))
    } else {
      setSelectedJobs([])
    }
  }

  const handleSelectJob = (jobId) => {
    setSelectedJobs(prev =>
      prev.includes(jobId)
        ? prev.filter(id => id !== jobId)
        : [...prev, jobId]
    )
  }

  const handleDelete = async (id) => {
    const jobIds = id ? [id] : selectedJobs

    if (jobIds.length === 0) {
      await showError(t('failed.selectToDelete'))
      return
    }

    const confirmed = await showConfirm(
      t('failed.deleteConfirm', { count: jobIds.length }),
      t('failed.deleteTitle'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      const response = await failedOccurrenceService.delete(jobIds)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('failed.deleteFailed')
        await showError(message)
        return
      }

      setSelectedJobs([])
      await loadJobs()
      await showSuccess(t('failed.deleted', { count: jobIds.length }))
    } catch (err) {
      await showError(t('failed.deleteFailedRetry'))
      console.error(err)
    }
  }

  const handleResolve = async (job) => {
    const jobIds = job ? [job.id] : selectedJobs

    if (jobIds.length === 0) {
      await showError(t('failed.selectToResolve'))
      return
    }

    // Create form state to track input values
    let resolutionActionValue = 'Manually resolved'
    let resolutionNoteValue = ''

    const modalContent = (
      <div className="resolve-form">
        <div className="form-group">
          <label htmlFor="resolutionAction">{t('failed.resolve.action')} *</label>
          <Select
            id="resolutionAction"
            className="form-control"
            defaultValue="Manually resolved"
            onChange={(e) => { resolutionActionValue = e.target.value }}
          >
            {RESOLUTION_ACTIONS.map(action => (
              <option key={action.value} value={action.value}>{t(action.labelKey)}</option>
            ))}
          </Select>
        </div>
        <div className="form-group">
          <label htmlFor="resolutionNote">{t('failed.resolve.notes')} *</label>
          <textarea
            id="resolutionNote"
            className="form-control"
            rows="4"
            placeholder={t('failed.resolve.notesPlaceholder')}
            onChange={(e) => { resolutionNoteValue = e.target.value }}
            required
          />
        </div>
        {jobIds.length > 1 && (
          <div className="bulk-info">
            <Icon name="info" size={16} />
            <span>{t('failed.resolve.bulkInfo', { count: jobIds.length })}</span>
          </div>
        )}
      </div>
    )

    const confirmed = await showModal(
      modalContent,
      t('failed.resolve.title', { count: jobIds.length }),
      t('failed.resolve.confirm'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    // Get values from DOM as fallback
    const resolutionActionElement = document.getElementById('resolutionAction')
    const resolutionNoteElement = document.getElementById('resolutionNote')

    const resolutionAction = resolutionActionElement?.value || resolutionActionValue
    const resolutionNote = resolutionNoteElement?.value || resolutionNoteValue

    if (!resolutionNote.trim()) {
      await showError(t('failed.resolve.notesRequired'))
      return
    }

    try {
      await failedOccurrenceService.markAsResolved(jobIds, resolutionNote, resolutionAction)
      setSelectedJobs([])
      await loadJobs()
      await showSuccess(t('failed.resolve.done', { count: jobIds.length }))
    } catch (err) {
      await showError(t('failed.resolve.failed'))
      console.error(err)
    }
  }

  const getFailureTypeBadge = (failureType) => {
    const info = failedOccurrenceService.getFailureTypeInfo(failureType)
    return (
      <span className={`failure-type-badge ${info.className}`} style={{ borderColor: info.color }}>
        <Icon name={info.icon} size={16} />
        {info.label}
      </span>
    )
  }

  const clearFilters = () => {
    setFilterResolved(null)
    setFilterFailureType(null)
  }

  const header = (
    <>
      <ListHeader
        icon="error"
        title={t('failed.title')}
        meta={<span>{t('failed.total', { count: totalCount })}</span>}
        actions={
          <button type="button" className="btn btn-secondary" onClick={() => setJiraOpen(true)} title={t('failed.jira.title')}>
            <Icon name="bug_report" size={16} /> Jira
          </button>
        }
      />

      <ListToolbar>
        <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('failed.searchPlaceholder')} />

        {/* Resolved vs unresolved is the whole point of a dead letter queue, so it gets
            the one-click control rather than a dropdown. */}
        <SegmentedFilter
          options={getResolvedFilters()}
          value={filterResolved}
          onChange={setFilterResolved}
          label={t('failed.filterByResolution')}
        />

        <FilterPanel count={filterFailureType !== null ? 1 : 0} onClear={() => setFilterFailureType(null)}>
          <FilterField label={t('failed.failureType')} htmlFor="filterFailureType">
            <Select
              id="filterFailureType"
              value={filterFailureType ?? ''}
              onChange={(e) => setFilterFailureType(e.target.value === '' ? null : parseInt(e.target.value))}
            >
              <option value="">{t('failed.allTypes')}</option>
              {FAILURE_TYPES.map(type => (
                <option key={type.value} value={type.value}>{t(type.labelKey)}</option>
              ))}
            </Select>
          </FilterField>
        </FilterPanel>

        <ClearFilters count={[filterResolved, filterFailureType].filter(f => f !== null).length} onClear={clearFilters} />
      </ListToolbar>
    </>
  )

  return (
    <div className="page failed-job-list">
      <Modal {...deleteModalProps} />
      <Modal {...resolveModalProps} />
      {jiraOpen && <JiraSettingsModal onClose={() => setJiraOpen(false)} />}

      {header}

      {/* Only the list waits on a load; the toolbar above stays, so typing a search is not
          interrupted by the skeleton each new term brings. */}
      {loading ? (
        <SkeletonTable rows={pageSize} columns={6} />
      ) : error ? (
        <div className="error">{error}</div>
      ) : (
        <div className="mv-table-card">
          <SelectionBar count={selectedJobs.length} onClear={() => setSelectedJobs([])}>
            <button type="button" className="mv-link" onClick={() => handleResolve(null)}>
              {t('failed.markResolved')}
            </button>
            <BulkDeleteButton onClick={() => handleDelete(null)} />
          </SelectionBar>

          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th className="mv-col-check">
                    <input
                      type="checkbox"
                      checked={selectedJobs.length > 0 && selectedJobs.length === jobs.length}
                      onChange={handleSelectAll}
                      aria-label={t('common:actions.selectAll')}
                    />
                  </th>
                  <th>{t('fields.job')}</th>
                  <th className="mv-col-tight">{t('common:fields.status')}</th>
                  <th>{t('failed.columns.failure')}</th>
                  <th className="mv-col-tight">{t('failed.columns.failed')}</th>
                  <th className="mv-col-tight">{t('failed.columns.retries')}</th>
                  <th className="mv-table-actions">{t('common:fields.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {jobs.length === 0 && (
                  <TableEmpty
                    colSpan={7}
                    icon="check_circle"
                    message={
                      filterResolved !== null || filterFailureType !== null || debouncedSearchTerm
                        ? t('failed.emptyFiltered')
                        : t('failed.empty')
                    }
                  />
                )}

                {jobs.map((job) => (
                  <tr
                    key={job.id}
                    /* Unresolved failures keep a red edge; once resolved the row steps back,
                       so what is still outstanding is visible without reading a column. */
                    className={'mv-table-row is-clickable ' + (job.resolved ? 'tone-idle' : 'tone-danger')}
                    onClick={() => navigate(`/failed-executions/${job.id}`)}
                  >
                    <td className="mv-col-check" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        checked={selectedJobs.includes(job.id)}
                        onChange={() => handleSelectJob(job.id)}
                        aria-label={t('failed.select')}
                      />
                    </td>

                    <td>
                      <span className="mv-table-primary">{job.jobDisplayName}<JiraIssueBadge issue={issues[job.id]} /></span>
                      <span className="mv-table-muted">
                        {job.jobNameInWorker}
                        {job.workerId ? ` · ${job.workerId}` : ''}
                      </span>
                    </td>

                    <td className="mv-col-tight">
                      <span className={'mv-status tone-' + (job.resolved ? 'success' : 'danger')}>
                        <Icon name={job.resolved ? 'check_circle' : 'pending'} size={14} />
                        {job.resolved ? t('failed.resolved') : t('failed.unresolved')}
                      </span>
                    </td>

                    <td>{getFailureTypeBadge(job.failureType)}</td>

                    <td className="mv-col-tight">
                      <TimeCell value={job.failedAt} />
                    </td>

                    <td className="mv-col-tight">
                      <span className="mv-table-dim">{job.retryCount ?? 0}</span>
                    </td>

                    <td className="mv-table-actions" onClick={(e) => e.stopPropagation()}>
                      <TableActions>
                        <ActionButton
                          intent="primary"
                          icon="visibility"
                          title={t('common:actions.viewDetails')}
                          to={`/failed-executions/${job.id}`}
                        />
                        {!job.resolved && (
                          <ActionButton
                            intent="success"
                            icon="check"
                            title={t('failed.markResolved')}
                            onClick={() => handleResolve(job)}
                          />
                        )}
                        <ActionButton
                          intent="danger"
                          icon="delete"
                          title={t('common:actions.delete')}
                          onClick={() => handleDelete(job.id)}
                        />
                      </TableActions>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <TableFooter totalCount={totalCount} noun={t('failed.noun')}>
            <Pagination
              page={currentPage}
              pageSize={pageSize}
              totalCount={totalCount}
              onPageChange={setCurrentPage}
              onPageSizeChange={(size) => { setPageSize(size); setCurrentPage(1) }}
            />
          </TableFooter>
        </div>
      )}

      {/* Auto-refresh indicator */}
      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          localStorage.setItem('failedOccurrences_autoRefresh', newValue.toString())
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={30}
      />
    </div>
  )
}

export default FailedOccurrenceList



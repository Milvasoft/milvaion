import { useState, useEffect, useCallback, useRef } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import jobService from '../../services/jobService'
import workerService from '../../services/workerService'
import useInfiniteScroll from '../../hooks/useInfiniteScroll'
import ViewToggle from '../../components/ViewToggle'
import CronDisplay from '../../components/CronDisplay'
import Modal from '../../components/Modal'
import Icon from '../../components/Icon'
import Pagination from '../../components/Pagination'
import { ActionButton } from '../../components/TableActions'
import { TableFooter } from '../../components/TableParts'
import JsonEditor from '../../components/JsonEditor'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonGrid, SkeletonJobList } from '../../components/Skeleton'
import { useModal } from '../../hooks/useModal'
import { useTriggerJob } from '../../hooks/useTriggerJob'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, FilterPanel, FilterField, ActiveFilterChip, ClearFilters, ToolbarEnd } from '../../components/ListPage'
import './JobList.css'
import Select from '../../components/Select'
import ImportButton from '../../components/ImportButton'
import { useTranslation, Trans } from 'react-i18next'
import { t as translate } from '../../i18n'
import { useWorkerCoverage } from '../../hooks/useWorkerCoverage'
import { unservedReason } from '../../utils/workerCoverage'
import { UnservedWorkerBadge } from '../../components/UnservedWorkerBadge'
import useDataChanged from '../../hooks/useDataChanged'
import {
  isSelectable, toggleSelected, allOnPageSelected, toggleAllOnPage, pruneSelection,
  buildBulkRequest, confirmText, resultText,
} from './bulkActive'

// Values of JobOccurrenceStatus, as the API numbers them.
const LAST_STATUS_OPTIONS = [
  { value: '2', labelKey: 'status.completed' },
  { value: '3', labelKey: 'status.failed' },
  { value: '5', labelKey: 'status.timedOut' },
  { value: '4', labelKey: 'status.cancelled' },
  { value: '7', labelKey: 'status.skipped' },
  { value: '1', labelKey: 'status.running' },
  { value: '0', labelKey: 'status.queued' },
  { value: '6', labelKey: 'status.unknown' },
]

const VIEWS_STORAGE_KEY = 'jobList_views'

function readViews() {
  try {
    const views = JSON.parse(localStorage.getItem(VIEWS_STORAGE_KEY) || '[]')
    return Array.isArray(views) ? views.filter(v => typeof v?.name === 'string' && typeof v?.query === 'string') : []
  } catch {
    return []
  }
}

function writeViews(views) {
  try {
    localStorage.setItem(VIEWS_STORAGE_KEY, JSON.stringify(views))
  } catch {
    // Storage is full or blocked: the views then last until the page is left.
  }
}

const readBoolean = (params, key) => {
  const value = params.get(key)
  return value === 'true' ? true : value === 'false' ? false : null
}

// The search and the filters as they stand in the page address.
const readFilters = (params) => ({
  search: params.get('q') || '',
  tag: params.get('tag'),
  isActive: readBoolean(params, 'active'),
  isExternal: readBoolean(params, 'external'),
  jobType: params.get('type'),
  workerId: params.get('worker'),
  isRecurring: readBoolean(params, 'recurring'),
  lastStatus: LAST_STATUS_OPTIONS.some(o => o.value === params.get('last')) ? params.get('last') : null,
  // Jobs behind inline workflow steps are hidden unless asked for.
  ownedByWorkflow: params.get('owned') === 'true' ? true : null,
})

function JobList() {
  const { t } = useTranslation('jobs')
  // Worker ids no worker of this project serves: their jobs stay queued.
  const unserved = useWorkerCoverage()
  const location = useLocation()
  const navigate = useNavigate()
  const [jobs, setJobs] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchParams, setSearchParams] = useSearchParams()
  const [initialFilters] = useState(() => readFilters(searchParams))
  const [filterTag, setFilterTag] = useState(initialFilters.tag || location.state?.filterByTag || null)

  /*
   * Column filters. null means "no opinion" rather than false, so an unset boolean filter
   * is distinguishable from one deliberately set to false - otherwise "Inactive only" and
   * "don't care" would send the same request.
   */
  const [filterIsActive, setFilterIsActive] = useState(initialFilters.isActive)
  const [filterIsExternal, setFilterIsExternal] = useState(initialFilters.isExternal)
  const [filterJobType, setFilterJobType] = useState(initialFilters.jobType)
  const [filterWorkerId, setFilterWorkerId] = useState(initialFilters.workerId)
  const [filterIsRecurring, setFilterIsRecurring] = useState(initialFilters.isRecurring)
  const [filterLastStatus, setFilterLastStatus] = useState(initialFilters.lastStatus)
  const [filterOwned, setFilterOwned] = useState(initialFilters.ownedByWorkflow)

  const [views, setViews] = useState(readViews)
  const [newViewName, setNewViewName] = useState(null)

  /*
   * Options come from the worker registry rather than from the jobs on screen: the jobs on
   * screen are already filtered, so deriving the choices from them would make an option
   * disappear the moment you used it.
   */
  const [workerOptions, setWorkerOptions] = useState([])
  const [jobTypeOptions, setJobTypeOptions] = useState([])
  const [searchTerm, setSearchTerm] = useState(initialFilters.search)
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState(initialFilters.search)
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)
  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => {
    const saved = localStorage.getItem('jobList_autoRefresh')
    return saved !== null ? saved === 'true' : true
  })
  const [lastRefreshTime, setLastRefreshTime] = useState(null)
  const [viewMode, setViewMode] = useState(() => {
    const savedViewMode = localStorage.getItem('jobListViewMode')
    return savedViewMode || 'list'
  })

  // Card view infinite scroll state
  const [cardJobs, setCardJobs] = useState([])
  const [cardPage, setCardPage] = useState(1)
  const [cardHasMore, setCardHasMore] = useState(false)
  const [loadingMore, setLoadingMore] = useState(false)

  // Trigger modal state
  const [showTriggerModal, setShowTriggerModal] = useState(false)

  /* On a phone the five filter selects eat most of the screen before the list starts, so
     they collapse behind a toggle. The toggle and this state do nothing on desktop - the
     filter strip is shown there regardless (see JobList.css). */
  const [triggerJobData, setTriggerJobData] = useState('')
  const [useCustomData, setUseCustomData] = useState(false)
  const [selectedJobForTrigger, setSelectedJobForTrigger] = useState(null)

  const { modalProps: deleteModalProps, showConfirm, showSuccess, showError } = useModal()
  const { triggerJob, triggering, modalProps: triggerModalProps } = useTriggerJob()

  // Debounce search term
  useEffect(() => {
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setCurrentPage(1)
    }, 500)

    return () => clearTimeout(timer)
  }, [searchTerm])

  const buildRequestBody = useCallback((pageNumber, rowCount) => {
    const requestBody = { pageNumber, rowCount }
    if (debouncedSearchTerm) requestBody.searchTerm = debouncedSearchTerm
    if (filterLastStatus !== null) requestBody.lastStatus = Number(filterLastStatus)
    if (filterOwned) requestBody.ownedByWorkflow = true

    const criterias = []

    // Tags is a comma separated column, so a tag is matched as a substring rather than
    // by equality - filtering "billing" must also find a job tagged "billing,nightly".
    if (filterTag) criterias.push({ filterBy: 'Tags', value: filterTag, type: 1 })

    // filterBy names a property of the list DTO; the API refuses others.
    if (filterIsActive !== null) criterias.push({ filterBy: 'IsActive', value: filterIsActive, type: 5 })
    if (filterIsExternal !== null) criterias.push({ filterBy: 'IsExternal', value: filterIsExternal, type: 5 })
    if (filterJobType) criterias.push({ filterBy: 'JobType', value: filterJobType, type: 5 })
    if (filterWorkerId) criterias.push({ filterBy: 'WorkerId', value: filterWorkerId, type: 5 })

    // A job is one-time exactly when it has no cron expression, so the schedule kind is a
    // null check on that column - no value to send, the operator is the whole condition.
    // The NullOrWhiteSpace pair rather than plain IsNull/IsNotNull, so a job saved with an
    // empty cron string is still counted as one-time instead of falling between the two.
    if (filterIsRecurring !== null) {
      criterias.push({ filterBy: 'CronExpression', type: filterIsRecurring ? 16 : 15 })
    }

    if (criterias.length > 0) requestBody.filtering = { criterias }

    return requestBody
  }, [debouncedSearchTerm, filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, filterOwned])

  const activeFilterCount = [filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, filterOwned]
    .filter(f => f !== null && f !== undefined).length
  // Filters inside the panel: everything but the status switch and the tag chip, which are on the toolbar.
  const moreFilterCount = [filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, filterOwned]
    .filter(f => f !== null && f !== undefined).length

  const applyFilters = useCallback((filters) => {
    setSearchTerm(filters.search)
    setDebouncedSearchTerm(filters.search)
    setFilterTag(filters.tag)
    setFilterIsActive(filters.isActive)
    setFilterIsExternal(filters.isExternal)
    setFilterJobType(filters.jobType)
    setFilterWorkerId(filters.workerId)
    setFilterIsRecurring(filters.isRecurring)
    setFilterLastStatus(filters.lastStatus)
    setFilterOwned(filters.ownedByWorkflow)
    setCurrentPage(1)
  }, [])

  // The query string the filters and the address last agreed on, so that neither effect below answers the other.
  const syncedQuery = useRef(searchParams.toString())

  // Filters changed here: write them to the address. Replaced rather than pushed, or Back would step through them.
  useEffect(() => {
    const params = new URLSearchParams()

    if (debouncedSearchTerm) params.set('q', debouncedSearchTerm)
    if (filterTag) params.set('tag', filterTag)
    if (filterIsActive !== null) params.set('active', String(filterIsActive))
    if (filterIsExternal !== null) params.set('external', String(filterIsExternal))
    if (filterJobType) params.set('type', filterJobType)
    if (filterWorkerId) params.set('worker', filterWorkerId)
    if (filterIsRecurring !== null) params.set('recurring', String(filterIsRecurring))
    if (filterLastStatus !== null) params.set('last', filterLastStatus)
    if (filterOwned) params.set('owned', 'true')

    const query = params.toString()

    if (query === syncedQuery.current) return

    syncedQuery.current = query
    setSearchParams(params, { replace: true })
  // setSearchParams changes with every navigation; only a filter change may write the address.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedSearchTerm, filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, filterOwned])

  // The address changed elsewhere (a link, Back, Forward): take the filters from it.
  useEffect(() => {
    const query = searchParams.toString()

    if (query === syncedQuery.current) return

    syncedQuery.current = query
    applyFilters(readFilters(searchParams))
  }, [searchParams, applyFilters])

  const currentQuery = searchParams.toString()
  const selectedView = views.find(v => v.query === currentQuery)

  const saveViews = (next) => {
    setViews(next)
    writeViews(next)
  }

  const saveCurrentView = () => {
    const name = newViewName?.trim()

    if (!name) return

    saveViews([...views.filter(v => v.name !== name), { name, query: currentQuery }].sort((a, b) => a.name.localeCompare(b.name)))
    setNewViewName(null)
  }

  const clearFilters = () => {
    setFilterTag(null)
    setFilterIsActive(null)
    setFilterIsExternal(null)
    setFilterJobType(null)
    setFilterWorkerId(null)
    setFilterIsRecurring(null)
    setFilterLastStatus(null)
    setFilterOwned(null)
    setCurrentPage(1)
  }

  // Only the answer to the latest request counts: an earlier search may answer later.
  const latestRequest = useRef(0)

  const loadJobs = useCallback(async (showLoading = false) => {
    const request = ++latestRequest.current

    try {
      if (showLoading) setLoading(true)
      setError(null)

      const response = await jobService.getAll(buildRequestBody(currentPage, pageSize))

      if (request !== latestRequest.current) return

      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setJobs(data)
      setTotalCount(total)
      setLastRefreshTime(new Date())
    } catch (err) {
      if (request !== latestRequest.current) return

      setError(getApiErrorMessage(err, translate('jobs:list.loadFailed')))
      console.error(err)
    } finally {
      if (request === latestRequest.current) setLoading(false)
    }
  }, [buildRequestBody, currentPage, pageSize])

  const loadCardJobs = useCallback(async (page, append = false) => {
    const request = ++latestRequest.current

    try {
      if (page === 1 && !append) setLoading(true)
      else setLoadingMore(true)
      setError(null)

      const response = await jobService.getAll(buildRequestBody(page, 20))

      if (request !== latestRequest.current) return

      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setCardJobs(prev => append ? [...prev, ...data] : data)
      setTotalCount(total)
      setCardHasMore(page * 20 < total)
      setLastRefreshTime(new Date())
    } catch (err) {
      if (request !== latestRequest.current) return

      setError(getApiErrorMessage(err, translate('jobs:list.loadFailed')))
      console.error(err)
    } finally {
      if (request === latestRequest.current) {
        setLoading(false)
        setLoadingMore(false)
      }
    }
  }, [buildRequestBody])

  // Refresh already-loaded card pages without collapsing back to page 1
  const loadCardJobsRefresh = useCallback(async (pagesLoaded) => {
    const request = latestRequest.current

    try {
      const rowCount = Math.max(pagesLoaded, 1) * 20
      const response = await jobService.getAll(buildRequestBody(1, rowCount))

      if (request !== latestRequest.current) return

      const data = response?.data?.data || response?.data || []
      const total = response?.data?.totalDataCount || response?.totalDataCount || 0

      setCardJobs(data)
      setTotalCount(total)
      setCardHasMore(rowCount < total)
      setLastRefreshTime(new Date())
    } catch (err) {
      console.error(err)
    }
  }, [buildRequestBody])

  useDataChanged(() => (viewMode === 'table' ? loadJobs() : loadCardJobsRefresh(cardPage)))

  // Filter choices, loaded once. Workers know both their own id and the job types they can
  // run, which is the full set a job could legitimately be filtered by.
  useEffect(() => {
    let cancelled = false

    const loadFilterOptions = async () => {
      try {
        const response = await workerService.getAll()
        const workers = response?.data?.data ?? response?.data ?? []

        if (cancelled) return

        setWorkerOptions([...new Set(workers.map(w => w.workerId).filter(Boolean))].sort())
        setJobTypeOptions([...new Set(workers.flatMap(w => w.jobNames ?? []).filter(Boolean))].sort())
      } catch (err) {
        // The page works without these - the selects just have nothing to offer. Not worth
        // failing the whole job list over.
        console.debug('Failed to load filter options:', err)
      }
    }

    loadFilterOptions()

    return () => { cancelled = true }
  }, [])

  // Any filter change invalidates the current page: page 4 of the old result set is
  // meaningless against the new one, and often empty.
  useEffect(() => {
    setCurrentPage(1)
  }, [filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus])

  // Reset card state when search/filter changes
  useEffect(() => {
    setCardPage(1)
    setCardJobs([])
  }, [debouncedSearchTerm, filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus])

  // Table view effect (pagination)
  useEffect(() => {
    if (viewMode !== 'table') return
    loadJobs(true)

    const refreshInterval = setInterval(() => {
      if (autoRefreshEnabled) loadJobs(false)
    }, 30000)

    return () => clearInterval(refreshInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [viewMode, filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, currentPage, pageSize, debouncedSearchTerm, autoRefreshEnabled])

  // Card view effect (infinite scroll)
  useEffect(() => {
    if (viewMode !== 'list') return
    loadCardJobs(cardPage, cardPage > 1)

    const refreshInterval = setInterval(() => {
      if (autoRefreshEnabled) loadCardJobsRefresh(cardPage)
    }, 30000)

    return () => clearInterval(refreshInterval)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [viewMode, cardPage, debouncedSearchTerm, filterTag, filterIsActive, filterIsExternal, filterJobType, filterWorkerId, filterIsRecurring, filterLastStatus, autoRefreshEnabled])

  // Infinite scroll for the card view. The observer logic lives in the hook, shared with
  // the workflow list and the job picker.
  const sentinelRef = useInfiniteScroll({
    hasMore: cardHasMore,
    loading: loadingMore,
    onLoadMore: () => setCardPage(prev => prev + 1),
    enabled: viewMode === 'list',
  })

  /*
   * Which row is being deleted, not just "a delete is running".
   *
   * Removing a job takes down every occurrence and log line it ever produced, so on a job
   * with a short schedule the request runs for seconds. Holding the id means only the row
   * that was clicked shows the spinner - a page-wide flag would freeze every delete button
   * in the list and leave the user unable to tell which one they had actually hit.
   */
  const [deletingId, setDeletingId] = useState(null)

  // Bulk enable / disable. Selection lives in the table view; it is pruned whenever the listed jobs change.
  const [selectedIds, setSelectedIds] = useState(() => new Set())
  const [bulkBusy, setBulkBusy] = useState(false)

  useEffect(() => {
    setSelectedIds(prev => pruneSelection(prev, jobs))
  }, [jobs])

  const handleBulk = async ({ isActive, scope }) => {
    const request = buildBulkRequest({ isActive, scope, ids: [...selectedIds], tag: filterTag })
    if (!request) return

    const question = confirmText({ isActive, scope, count: selectedIds.size, tag: filterTag })
    const confirmed = await showConfirm(
      t(question.key, question.values),
      t(isActive ? 'bulk.confirmTitleEnable' : 'bulk.confirmTitleDisable'),
      isActive ? t('bulk.enableSelected') : t('bulk.disableSelected'),
      t('common:actions.cancel')
    )
    if (!confirmed) return

    setBulkBusy(true)
    try {
      const response = await jobService.setActiveBulk(request)
      if (response?.isSuccess === false) {
        await showError(response.messages?.[0]?.message || t('bulk.failed'))
        return
      }
      reportToTour(isActive ? 'jobs enabled' : 'jobs disabled')
      setSelectedIds(new Set())
      if (viewMode === 'list') {
        setCardPage(1)
        setCardJobs([])
        await loadCardJobs(1, false)
      } else {
        await loadJobs()
      }
      const done = resultText(response?.data, isActive)
      await showSuccess(t(done.key, done.values))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('bulk.failed')))
      console.error(err)
    } finally {
      setBulkBusy(false)
    }
  }

  const handleDelete = async (id) => {
    const confirmed = await showConfirm(
      t('delete.confirm'),
      t('delete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    setDeletingId(id)

    try {
      const response = await jobService.delete(id)

      if (response?.isSuccess === false) {
        const message = response.messages?.[0]?.message || t('delete.failed')
        await showError(message)
        return
      }

      reportToTour('job deleted')
      if (viewMode === 'list') {
        setCardPage(1)
        setCardJobs([])
        await loadCardJobs(1, false)
      } else {
        await loadJobs()
      }
      await showSuccess(t('delete.success'))
    } catch (err) {
      await showError(t('delete.failedRetry'))
      console.error(err)
    } finally {
      setDeletingId(null)
    }
  }

  const handleTrigger = (job, e) => {
    e.preventDefault()
    e.stopPropagation()

    // Open trigger modal
    setSelectedJobForTrigger(job)
    setTriggerJobData(job?.jobData || '')
    setUseCustomData(false)
    setShowTriggerModal(true)
  }

  const handleTriggerConfirm = async () => {
    if (!selectedJobForTrigger) return

    setShowTriggerModal(false)
    const customData = useCustomData ? triggerJobData : null

    const started = await triggerJob(selectedJobForTrigger.id, 'Manual trigger from job list', false, customData, () => {
      // onSuccess: reload jobs to update latest run info
      if (viewMode === 'list') {
        setCardPage(1)
        setCardJobs([])
        loadCardJobs(1, false)
      } else {
        loadJobs()
      }
    })
    if (started) reportToTour('job run started')

    // Reset state
    setSelectedJobForTrigger(null)
    setTriggerJobData('')
    setUseCustomData(false)
  }

  const handleTriggerCancel = () => {
    setShowTriggerModal(false)
    setSelectedJobForTrigger(null)
    setTriggerJobData('')
    setUseCustomData(false)
  }

  const toggleViewMode = () => {
    const newMode = viewMode === 'list' ? 'table' : 'list'
    setViewMode(newMode)
    localStorage.setItem('jobListViewMode', newMode)
    // Reset card state when switching to card view
    if (newMode === 'list') {
      setCardPage(1)
      setCardJobs([])
    }
  }

  const truncateText = (text, maxLength = 50) => {
    if (!text || text.length <= maxLength) return text
    return text.substring(0, maxLength) + '...'
  }

  const displayJobs = viewMode === 'list' ? cardJobs : jobs

  // Only before anything was shown: later the page stays, so that the search box keeps its focus.
  if (loading && lastRefreshTime === null && !error) return <SkeletonJobList rows={pageSize} />

  return (
    <div className="page job-list">
      <Modal {...deleteModalProps} />
      <Modal {...triggerModalProps} />

      {/* Trigger Job Modal */}
      {showTriggerModal && selectedJobForTrigger && (
        <Modal
          isOpen={true}
          onClose={handleTriggerCancel}
          title={t('trigger.modalTitle')}
          className="mv-panel"
          message={
            <div className="trigger-modal-content">
              <p className="trigger-modal-description">
                <Trans t={t} i18nKey="trigger.about" values={{ name: selectedJobForTrigger.displayName || selectedJobForTrigger.name }} components={{ b: <strong /> }} />
              </p>

              <div className="trigger-option">
                <label className="trigger-checkbox-label mv-switch">
                  <input
                    type="checkbox"
                    checked={useCustomData}
                    onChange={(e) => setUseCustomData(e.target.checked)}
                  />
                  <span>{t('trigger.useCustomData')}</span>
                </label>
              </div>

              {useCustomData && (
                <div className="trigger-jobdata-input">
                  <JsonEditor
                    name="triggerJobData"
                    value={triggerJobData}
                    onChange={(e) => setTriggerJobData(e.target.value)}
                    rows={8}
                    placeholder='{"key": "value"}'
                    hint={t('trigger.customDataHint')}
                  />
                </div>
              )}

              {!useCustomData && selectedJobForTrigger.jobData && (
                <div className="trigger-current-data">
                  <label>{t('trigger.currentData')}</label>
                  <pre>{JSON.stringify(JSON.parse(selectedJobForTrigger.jobData || '{}'), null, 2)}</pre>
                </div>
              )}
            </div>
          }
          confirmText={triggering ? t('trigger.triggering') : t('trigger.confirm')}
          cancelText={t('common:actions.cancel')}
          showCancel={true}
          onConfirm={handleTriggerConfirm}
          onCancel={handleTriggerCancel}
          type="confirm"
        />
      )}

      <ListHeader
        icon="work"
        title={t('list.title')}
        meta={<span>{t('list.total', { count: totalCount })}</span>}
        actions={<>
          <ImportButton />
          <Link to="/jobs/new" className="dtl-btn dtl-btn--primary" data-tour="jobs.new">
            <Icon name="add" size={18} />
            {t('list.create')}
          </Link>
        </>}
      />

      <ListToolbar>
        <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('list.searchPlaceholder')} />

        <SegmentedFilter
          label={t('common:fields.status')}
          value={filterIsActive}
          onChange={setFilterIsActive}
          options={[
            { value: null, label: t('common:values.all') },
            { value: true, label: t('common:values.active') },
            { value: false, label: t('common:values.inactive') },
          ]}
        />

        <FilterPanel count={moreFilterCount}>
            <FilterField label={t('common:fields.type')} htmlFor="filterJobType">
              <Select
                id="filterJobType"
                value={filterJobType ?? ''}
                onChange={(e) => setFilterJobType(e.target.value || null)}
              >
                <option value="">{t('filters.allTypes')}</option>
                {jobTypeOptions.map(type => (
                  <option key={type} value={type}>{type}</option>
                ))}
              </Select>
            </FilterField>

            <FilterField label={t('filters.schedule')} htmlFor="filterIsRecurring">
              <Select
                id="filterIsRecurring"
                value={filterIsRecurring === null ? '' : String(filterIsRecurring)}
                onChange={(e) => setFilterIsRecurring(e.target.value === '' ? null : e.target.value === 'true')}
              >
                <option value="">{t('filters.allSchedules')}</option>
                <option value="true">{t('filters.recurring')}</option>
                <option value="false">{t('filters.oneTime')}</option>
              </Select>
            </FilterField>

            <FilterField label={t('filters.worker')} htmlFor="filterWorkerId">
              <Select
                id="filterWorkerId"
                value={filterWorkerId ?? ''}
                onChange={(e) => setFilterWorkerId(e.target.value || null)}
              >
                <option value="">{t('filters.allWorkers')}</option>
                {workerOptions.map(worker => (
                  <option key={worker} value={worker}>{worker}</option>
                ))}
              </Select>
            </FilterField>

            <FilterField label={t('filters.source')} htmlFor="filterIsExternal">
              <Select
                id="filterIsExternal"
                value={filterIsExternal === null ? '' : String(filterIsExternal)}
                onChange={(e) => setFilterIsExternal(e.target.value === '' ? null : e.target.value === 'true')}
              >
                <option value="">{t('filters.allSources')}</option>
                <option value="false">Fulow</option>
                <option value="true">{t('filters.external')}</option>
              </Select>
            </FilterField>

            <FilterField label={t('filters.lastRun')} htmlFor="filterLastStatus">
              <Select
                id="filterLastStatus"
                value={filterLastStatus ?? ''}
                onChange={(e) => setFilterLastStatus(e.target.value || null)}
              >
                <option value="">{t('filters.anyResult')}</option>
                {LAST_STATUS_OPTIONS.map(option => (
                  <option key={option.value} value={option.value}>{t(option.labelKey)}</option>
                ))}
              </Select>
            </FilterField>

            <FilterField label={t('inlineTasks:jobs.filter')} htmlFor="filterOwned">
              <Select
                id="filterOwned"
                value={filterOwned ? 'true' : ''}
                onChange={(e) => setFilterOwned(e.target.value === 'true' ? true : null)}
              >
                <option value="">{t('inlineTasks:jobs.hidden')}</option>
                <option value="true">{t('inlineTasks:jobs.only')}</option>
              </Select>
            </FilterField>

            {views.length > 0 && (
              <FilterField label={t('views.label')} htmlFor="jobView">
                <Select
                  id="jobView"
                  value={selectedView?.name ?? ''}
                  onChange={(e) => {
                    const view = views.find(v => v.name === e.target.value)
                    applyFilters(readFilters(new URLSearchParams(view?.query ?? '')))
                  }}
                >
                  <option value="">{t('views.none')}</option>
                  {views.map(view => (
                    <option key={view.name} value={view.name}>{view.name}</option>
                  ))}
                </Select>
              </FilterField>
            )}

            {selectedView && (
              <button
                className="job-filters-clear"
                onClick={() => saveViews(views.filter(v => v.name !== selectedView.name))}
                title={t('views.removeTitle', { name: selectedView.name })}
              >
                <Icon name="bookmark_remove" size={16} />
                {t('views.remove')}
              </button>
            )}

            {!selectedView && currentQuery && newViewName === null && (
              <button className="job-filters-clear job-view-save" onClick={() => setNewViewName('')}>
                <Icon name="bookmark_add" size={16} />
                {t('views.save')}
              </button>
            )}

            {newViewName !== null && (
              <form className="job-view-form" onSubmit={(e) => { e.preventDefault(); saveCurrentView() }}>
                <input
                  type="text"
                  value={newViewName}
                  onChange={(e) => setNewViewName(e.target.value)}
                  onKeyDown={(e) => { if (e.key === 'Escape') setNewViewName(null) }}
                  placeholder={t('views.namePlaceholder')}
                  aria-label={t('views.namePlaceholder')}
                  maxLength={60}
                  autoFocus
                />
                <button type="submit" className="job-filters-clear job-view-save" disabled={!newViewName.trim()}>{t('common:actions.save')}</button>
                <button type="button" className="job-filters-clear" onClick={() => setNewViewName(null)}>{t('common:actions.cancel')}</button>
              </form>
            )}

        </FilterPanel>

        {filterTag && (
          <ActiveFilterChip icon="sell" onRemove={() => setFilterTag(null)} removeLabel={t('filters.clearTag')}>
            {filterTag}
          </ActiveFilterChip>
        )}

        <ClearFilters count={activeFilterCount} onClear={clearFilters} />

        <ToolbarEnd>
          <ViewToggle
            value={viewMode}
            onChange={(mode) => { if (mode !== viewMode) toggleViewMode() }}
            options={[
              { value: 'table', icon: 'table_rows', label: t('list.viewTable') },
              { value: 'list', icon: 'view_list', label: t('list.viewCards') },
            ]}
          />
        </ToolbarEnd>
      </ListToolbar>

      {error ? (
        <div className="error">{error}</div>
      ) : loading && displayJobs.length === 0 ? (
        <SkeletonGrid cards={6} lines={3} />
      ) : displayJobs.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="assignment" size={64} />
          </div>
          <h3>{t('list.emptyTitle')}</h3>
          <p>
            {/* Offering "create your first job" to someone who has simply filtered
                everything out is misleading - the jobs exist, the filters hid them. */}
            {activeFilterCount > 0 || debouncedSearchTerm
              ? t('list.emptyFiltered')
              : t('list.emptyFirst')}
          </p>
          {activeFilterCount > 0 && (
            <button className="empty-action-btn" onClick={clearFilters}>
              <Icon name="filter_alt_off" size={20} />
              {t('common:actions.clearFilters')}
            </button>
          )}
          {activeFilterCount === 0 && !debouncedSearchTerm && (
            <Link to="/jobs/new" className="empty-action-btn">
              {t('list.createFirst')}
            </Link>
          )}
        </div>
      ) : (
        <>
          {viewMode === 'list' ? (
            <div className="jobs-grid">
              {displayJobs.map((job) => {
                const tags = job.tags ? job.tags.split(',').map(tag => tag.trim()).filter(Boolean) : []
                const idle = !job.isActive || !!job.completedAt

                return (
                  <article
                    key={job.id}
                    className={'jl-card' + (idle ? ' is-idle' : '')}
                    onClick={() => navigate(`/jobs/${job.id}`)}
                  >
                    <header className="jl-card-head">
                      <span
                        className={'jl-card-dot' + (job.isActive ? ' is-on' : '')}
                        title={job.isActive ? t('common:values.active') : t('common:values.inactive')}
                      />
                      <Link
                        to={`/jobs/${job.id}`}
                        className="jl-card-name"
                        title={job.displayName || job.name}
                        onClick={(e) => e.stopPropagation()}
                      >
                        {job.displayName || job.name}
                      </Link>

                      <div className="jl-card-actions" onClick={(e) => e.stopPropagation()}>
                        <ActionButton
                          intent="primary"
                          icon="play_arrow"
                          data-tour="jobs.run" title={job.isExternal ? t('actions.externalNoTrigger') : t('actions.triggerNow')}
                          onClick={(e) => handleTrigger(job, e)}
                          disabled={!job.isActive || triggering || job.isExternal}
                        />
                        <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} data-tour="jobs.edit" to={`/jobs/${job.id}/edit`} />
                        <ActionButton
                          intent="danger"
                          icon={deletingId === job.id ? 'progress_activity' : 'delete'}
                          spinning={deletingId === job.id}
                          data-tour="jobs.delete" title={deletingId === job.id
                            ? t('common:state.deleting')
                            : job.isExternal ? t('actions.externalNoDelete') : t('common:actions.delete')}
                          onClick={() => handleDelete(job.id)}
                          disabled={job.isExternal || deletingId === job.id}
                        />
                      </div>
                    </header>

                    {(!job.isActive || job.isExternal || job.completedAt || job.ownerWorkflowId || unservedReason(unserved, job.workerId)) && (
                      <div className="jl-card-badges">
                        {!job.isActive && <span className="jl-pill is-off">{t('common:values.inactive')}</span>}
                        {job.ownerWorkflowId && <span className="external-badge" title={t('inlineTasks:jobs.badgeTitle')}>{t('inlineTasks:jobs.badge')}</span>}
                        {job.isExternal && <span className="external-badge" title={t('badges.externalTitle')}>{t('badges.external')}</span>}
                        {job.completedAt && <span className="completed-badge" title={t('badges.completedTitle')}>{t('badges.completed')}</span>}
                        <UnservedWorkerBadge item={unservedReason(unserved, job.workerId)} />
                      </div>
                    )}

                    <p className={'jl-card-desc' + (job.description ? '' : ' is-empty')} title={job.description || undefined}>
                      {job.description || t('list.noDescription')}
                    </p>

                    <div className="jl-card-meta">
                      <span className="jl-chip is-mono" title={job.jobType}>
                        <Icon name="code" size={13} />{job.jobType}
                      </span>
                      {job.workerId && (
                        <span className="jl-chip" title={job.workerId}>
                          <Icon name="dns" size={13} />{job.workerId}
                        </span>
                      )}
                    </div>

                    <footer className="jl-card-foot">
                      <span className="jl-card-schedule">
                        <Icon name={job.cronExpression ? 'schedule' : 'event'} size={15} />
                        <CronDisplay expression={job.cronExpression} showTooltip={false} />
                      </span>
                      <span className="jl-card-policy" title={t('list.concurrentPolicy')}>
                        <Icon name={job.concurrentExecutionPolicy === 1 ? 'queue' : 'skip_next'} size={14} />
                        {job.concurrentExecutionPolicy === 0 ? t('policy.skip') :
                          job.concurrentExecutionPolicy === 1 ? t('policy.queue') : t('common:state.unknown')}
                      </span>
                      {tags.length > 0 && (
                        <span className="jl-card-tags">
                          {tags.slice(0, 3).map(tag => (
                            <button
                              key={tag}
                              type="button"
                              className="jl-tag"
                              title={t('filters.byTag', { tag })}
                              onClick={(e) => { e.stopPropagation(); setFilterTag(tag) }}
                            >
                              {tag}
                            </button>
                          ))}
                          {tags.length > 3 && <span className="jl-tag is-more">+{tags.length - 3}</span>}
                        </span>
                      )}
                    </footer>
                  </article>
                )
              })}
              {/* Infinite scroll sentinel */}
              <div ref={sentinelRef} className="infinite-scroll-sentinel" />
              {loadingMore && (
                <div className="infinite-scroll-loading">
                  <span className="loading-spinner" />
                  <span>{t('list.loadingMore')}</span>
                </div>
              )}
              {!cardHasMore && cardJobs.length > 0 && (
                <div className="infinite-scroll-end">
                  {t('list.showingAll', { count: cardJobs.length })}
                </div>
              )}
            </div>
          ) : (
            <div className="mv-table-card">
              <div className="job-bulk-bar" role="toolbar" aria-label={t('bulk.allJobs')}>
                {selectedIds.size > 0 ? (
                  <>
                    <span className="job-bulk-count">{t('bulk.selected', { count: selectedIds.size })}</span>
                    <button type="button" className="job-bulk-btn" disabled={bulkBusy}
                      data-tour="jobs.enable-selected" onClick={() => handleBulk({ isActive: true, scope: 'selected' })}>
                      <Icon name="play_circle" size={16} />{t('bulk.enableSelected')}
                    </button>
                    <button type="button" className="job-bulk-btn is-danger" disabled={bulkBusy}
                      data-tour="jobs.disable-selected" onClick={() => handleBulk({ isActive: false, scope: 'selected' })}>
                      <Icon name="pause_circle" size={16} />{t('bulk.disableSelected')}
                    </button>
                    <button type="button" className="job-bulk-btn is-quiet" disabled={bulkBusy}
                      onClick={() => setSelectedIds(new Set())}>
                      {t('bulk.clear')}
                    </button>
                  </>
                ) : (
                  <>
                    <span className="job-bulk-count">{t('bulk.allJobs')}</span>
                    {filterTag && (
                      <button type="button" className="job-bulk-btn is-danger" disabled={bulkBusy}
                        onClick={() => handleBulk({ isActive: false, scope: 'tag' })}>
                        <Icon name="label_off" size={16} />{t('bulk.disableTag', { tag: filterTag })}
                      </button>
                    )}
                    <button type="button" className="job-bulk-btn" disabled={bulkBusy}
                      data-tour="jobs.enable-all" onClick={() => handleBulk({ isActive: true, scope: 'all' })}>
                      <Icon name="play_circle" size={16} />{t('bulk.enableAll')}
                    </button>
                    <button type="button" className="job-bulk-btn is-danger" disabled={bulkBusy}
                      data-tour="jobs.disable-all" onClick={() => handleBulk({ isActive: false, scope: 'all' })}>
                      <Icon name="pause_circle" size={16} />{t('bulk.disableAll')}
                    </button>
                  </>
                )}
                {bulkBusy && <span className="job-bulk-count">{t('bulk.working')}</span>}
              </div>
              <div className="mv-table-scroll">
              <table className="mv-table">
                <thead>
                  <tr>
                    <th className="mv-col-tight job-select-cell">
                      <input
                        type="checkbox"
                        aria-label={t('bulk.selectAll')}
                        title={t('bulk.selectAll')}
                        checked={allOnPageSelected(selectedIds, jobs)}
                        disabled={!jobs.some(isSelectable)}
                        onChange={() => setSelectedIds(prev => toggleAllOnPage(prev, jobs))}
                      />
                    </th>
                    <th className="mv-col-tight">{t('common:fields.status')}</th>
                    <th>{t('list.columns.job')}</th>
                    <th>{t('filters.schedule')}</th>
                    <th>{t('common:fields.description')}</th>
                    <th className="mv-col-tight">{t('list.columns.concurrency')}</th>
                    <th className="mv-table-actions">{t('common:fields.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {jobs.map((job) => (
                    <tr
                      key={job.id}
                      /* A job that is switched off, or a one-time job that has already
                         run, is marked down the row edge - it is the thing someone is
                         usually looking for when a job "isn't running". */
                      className={'mv-table-row is-clickable' + (job.isActive && !job.completedAt ? '' : ' tone-idle')}
                      onClick={() => navigate(`/jobs/${job.id}`)}
                    >
                      <td className="mv-col-tight job-select-cell" onClick={(e) => e.stopPropagation()}>
                        <input
                          type="checkbox"
                          aria-label={t('bulk.selectJob', { name: job.displayName || job.name })}
                          title={isSelectable(job) ? t('bulk.selectJob', { name: job.displayName || job.name }) : t('bulk.externalNotSelectable')}
                          checked={selectedIds.has(job.id)}
                          disabled={!isSelectable(job)}
                          onChange={() => setSelectedIds(prev => toggleSelected(prev, job.id))}
                        />
                      </td>
                      <td className="mv-col-tight">
                        <span className={'mv-status tone-' + (job.isActive ? 'success' : 'idle')}>
                          <Icon name={job.isActive ? 'check_circle' : 'cancel'} size={14} />
                          {job.isActive ? t('common:values.active') : t('common:values.inactive')}
                        </span>
                      </td>
                      <td>
                        {/* Type sits under the name rather than in a column of its own:
                            it describes the job, it is not a fact you scan a list by. */}
                        <Link
                          to={`/jobs/${job.id}`}
                          className="mv-table-primary"
                          onClick={(e) => e.stopPropagation()}
                        >
                          {job.displayName || job.name}
                          {job.isExternal && <span className="external-badge" title={t('badges.externalTitle')}>{t('badges.external')}</span>}
                          {job.ownerWorkflowId && <span className="external-badge" title={t('inlineTasks:jobs.badgeTitle')}>{t('inlineTasks:jobs.badge')}</span>}
                          {job.completedAt && <span className="completed-badge" title={t('badges.completedTitle')}>{t('badges.completed')}</span>}
                          <UnservedWorkerBadge item={unservedReason(unserved, job.workerId)} />
                        </Link>
                        <span className="mv-table-muted">{job.jobType}</span>
                      </td>
                      <td>
                        <CronDisplay expression={job.cronExpression} showTooltip={false} />
                      </td>
                      <td>
                        <span className="job-description-cell" title={job.description || t('list.noDescription')}>
                          {job.description ? truncateText(job.description, 20) : <span className="mv-table-dim">—</span>}
                        </span>
                      </td>
                      <td className="mv-col-tight">
                        <span className="mv-table-dim">
                          {job.concurrentExecutionPolicy === 0 ? t('policy.skip') :
                            job.concurrentExecutionPolicy === 1 ? t('policy.queue') : t('common:state.unknown')}
                        </span>
                      </td>
                      <td className="mv-table-actions" onClick={(e) => e.stopPropagation()}>
                        <div className="mv-table-actions-inner">
                          <ActionButton
                            intent="primary"
                            icon="play_arrow"
                            data-tour="jobs.run" title={job.isExternal ? t('actions.externalNoTrigger') : t('actions.triggerNow')}
                            onClick={(e) => handleTrigger(job, e)}
                            disabled={!job.isActive || triggering || job.isExternal}
                          />
                          <ActionButton
                            intent="edit"
                            icon="edit"
                            title={t('common:actions.edit')}
                            data-tour="jobs.edit" to={`/jobs/${job.id}/edit`}
                          />
                          <ActionButton
                            intent="danger"
                            icon={deletingId === job.id ? 'progress_activity' : 'delete'}
                            spinning={deletingId === job.id}
                            data-tour="jobs.delete" title={deletingId === job.id
                              ? t('common:state.deleting')
                              : job.isExternal ? t('actions.externalNoDelete') : t('common:actions.delete')}
                            onClick={() => handleDelete(job.id)}
                            disabled={job.isExternal || deletingId === job.id}
                          />
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
              </div>

              <TableFooter totalCount={totalCount} noun={t('list.noun')}>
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
        </>
      )}

      {/* Auto-refresh indicator */}
      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={() => {
          const newValue = !autoRefreshEnabled
          setAutoRefreshEnabled(newValue)
          localStorage.setItem('jobList_autoRefresh', newValue.toString())
        }}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={30}
      />
    </div>
  )
}

export default JobList

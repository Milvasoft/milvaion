import { useState, useEffect, useCallback, useRef } from 'react'
import { useLocation } from 'react-router-dom'
import occurrenceService from '../../services/occurrenceService'
import signalRService from '../../services/signalRService'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import './ExecutionList.css'
import ExecutionsTable from './ExecutionsTable'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter } from '../../components/ListPage'
import { OCCURRENCE_STATUS_FILTERS } from '../../utils/occurrenceStatus'
import { useTranslation } from 'react-i18next'
import { formatNumber } from '../../i18n/format'
import { t as translate } from '../../i18n'
import useDataChanged from '../../hooks/useDataChanged'

// Compact count for the header, e.g. 24467843 -> "24M", 4200 -> "4.2K". The full number is on
// the title tooltip.
const compactNumber = (value) => formatNumber(value, { notation: 'compact', maximumFractionDigits: 1 })

function ExecutionList() {
  const { t } = useTranslation('executions')
  const location = useLocation()
  const [occurrences, setOccurrences] = useState([])
  // Ids of executions that just streamed in, so their row flashes on arrival.
  const [flashIds, setFlashIds] = useState(() => new Set())
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const isFirstRender = useRef(true)
  const [totalCount, setTotalCount] = useState(0)
  const [filterStatus, setFilterStatus] = useState(
    location.state?.filterByStatus !== undefined ? location.state.filterByStatus : null
  )
  const [pageSize, setPageSize] = useState(20)
  const [paginationState, setPaginationState] = useState({
    cursor: null,
    cursorHistory: [],
    hasNextPage: false,
  })

  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  useEffect(() => {
    if (isFirstRender.current) {
      isFirstRender.current = false
      return
    }
    const timer = setTimeout(() => {
      setDebouncedSearchTerm(searchTerm)
      setPaginationState({ cursor: null, cursorHistory: [], hasNextPage: false })
    }, 500)

    return () => clearTimeout(timer)
  }, [searchTerm])

  const loadOccurrences = useCallback(async (showLoading = false) => {
    try {
      if (showLoading) {
        setLoading(true)
      }
      setError(null)

      const params = {
        cursor: paginationState.cursor || undefined,
        rowCount: pageSize,
        searchTerm: debouncedSearchTerm || undefined,
      }

      if (filterStatus !== null) {
        params.filtering = {
          criterias: [
            {
              filterBy: 'Status',
              value: filterStatus,
              type: 5
            }
          ]
        }
      }

      const response = await occurrenceService.getAllCursor(params)

      const data = response?.data || []
      const total = response?.totalDataCount ?? 0
      const nextCursorVal = response?.nextCursor ?? null
      const hasNext = response?.hasNextPage ?? false

      setOccurrences(data)
      setTotalCount(total)
      setPaginationState(prev => ({ ...prev, hasNextPage: hasNext, nextCursor: nextCursorVal }))
    } catch (err) {
      setError(getApiErrorMessage(err, translate('executions:list.loadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [paginationState.cursor, pageSize, debouncedSearchTerm, filterStatus])

  useDataChanged(() => loadOccurrences())

  useEffect(() => {
    loadOccurrences(true)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [paginationState.cursor, pageSize, debouncedSearchTerm, filterStatus])

  useEffect(() => {

    // Connect to SignalR
    const connectSignalR = async () => {
      await signalRService.connect()
    }

    connectSignalR()

    const handleOccurrenceUpdated = (updatedOccurrence) => {
      setOccurrences(prev => {
        const occId = updatedOccurrence.id || updatedOccurrence.occurrenceId
        const exists = prev.some(occ => occ.id === occId)
        if (exists) {
          return prev.map(occ =>
            occ.id === occId ? { ...occ, ...updatedOccurrence } : occ
          )
        }
        return prev
      })
    }

    const handleOccurrenceCreated = (newOccurrence) => {
      if (paginationState.cursorHistory.length === 0 && (filterStatus === null || newOccurrence.status === filterStatus)) {
        const occId = newOccurrence.id || newOccurrence.occurrenceId

        setOccurrences(prev => {
          const exists = prev.some(occ => occ.id === occId)
          if (!exists) {
            const updated = [newOccurrence, ...prev]
            return updated.slice(0, pageSize)
          }
          return prev
        })

        // Flash the new row briefly, then clear the marker so it does not replay.
        if (occId != null) {
          setFlashIds(prev => new Set(prev).add(occId))
          setTimeout(() => {
            setFlashIds(prev => {
              const next = new Set(prev)
              next.delete(occId)
              return next
            })
          }, 1200)
        }

        setTotalCount(prev => prev + 1)
      } else {
        setTotalCount(prev => prev + 1)
      }
    }

    const unsubscribeOccurrenceUpdated = signalRService.on('OccurrenceUpdated', handleOccurrenceUpdated)
    const unsubscribeOccurrenceCreated = signalRService.on('OccurrenceCreated', handleOccurrenceCreated)

    return () => {
      unsubscribeOccurrenceUpdated()
      unsubscribeOccurrenceCreated()
    }
  }, [paginationState.cursorHistory.length, pageSize, filterStatus])

  const handleNextPage = () => {
    setPaginationState(prev => {
      if (!prev.nextCursor) return prev
      return {
        cursor: prev.nextCursor,
        cursorHistory: [...prev.cursorHistory, prev.cursor],
        hasNextPage: false,
        nextCursor: null,
      }
    })
  }

  const handlePreviousPage = () => {
    setPaginationState(prev => {
      if (prev.cursorHistory.length === 0) return prev
      const newHistory = [...prev.cursorHistory]
      const previousCursor = newHistory.pop() ?? null
      return {
        cursor: previousCursor,
        cursorHistory: newHistory,
        hasNextPage: false,
        nextCursor: null,
      }
    })
  }

  const handleBulkDelete = async (occurrenceIds) => {
    const confirmed = await showConfirm(
      t('bulkDelete.confirm', { count: occurrenceIds.length }),
      t('bulkDelete.title'),
      t('common:actions.delete'),
      t('common:actions.cancel')
    )

    if (!confirmed) return

    try {
      await occurrenceService.delete(occurrenceIds)
      reportToTour('executions deleted')
      await loadOccurrences()
      await showSuccess(t('bulkDelete.success', { count: occurrenceIds.length }))
    } catch (err) {
      await showError(t('bulkDelete.failedRetry'))
      console.error(err)
    }
  }

  const changeStatus = (status) => {
    setFilterStatus(status)
    setPaginationState({ cursor: null, cursorHistory: [], hasNextPage: false, nextCursor: null })
  }

  return (
    <div className="page execution-list">
      <Modal {...modalProps} />

      <ListHeader
        icon="play_circle"
        title={t('list.title')}
        meta={<span title={formatNumber(totalCount ?? 0)}>{t('list.total', { count: totalCount ?? 0, n: compactNumber(totalCount ?? 0) })}</span>}
      />

      <ListToolbar>
        <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('table.searchPlaceholder')} />

        <SegmentedFilter
          label={t('common:fields.status')}
          value={filterStatus}
          onChange={changeStatus}
          options={OCCURRENCE_STATUS_FILTERS.map(option => ({ value: option.value, label: option.label }))}
        />
      </ListToolbar>

      {/* Only the list waits on a load: the search box above stays put, so typing in it is
          not interrupted by the skeleton that follows each new term. */}
      {loading ? (
        <SkeletonTable rows={pageSize} columns={7} />
      ) : error ? (
        <div className="error">{error}</div>
      ) : (
        <ExecutionsTable
          occurrences={occurrences}
          flashIds={flashIds}
          loading={loading}
          totalCount={totalCount}
          pageSize={pageSize}
          onPageSizeChange={(newSize) => {
            setPageSize(newSize)
            setPaginationState({ cursor: null, cursorHistory: [], hasNextPage: false, nextCursor: null })
          }}
          onBulkDelete={handleBulkDelete}
          hasNextPage={paginationState.hasNextPage}
          hasPreviousPage={paginationState.cursorHistory.length > 0}
          onNextPage={handleNextPage}
          onPreviousPage={handlePreviousPage}
        />
      )}
    </div>
  )
}

export default ExecutionList

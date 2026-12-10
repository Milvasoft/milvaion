import { useState, useEffect, useCallback, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import activityLogService from '../../services/activityLogService'
import Icon from '../../components/Icon'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import Pagination from '../../components/Pagination'
import { TableFooter, TimeCell } from '../../components/TableParts'
import { ListToolbar, ListSearch } from '../../components/ListPage'
import './ActivityLogList.css'
import { PageHeader } from '../Settings/SettingsHubParts'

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

const activityIcons = {
  0: 'person_add', 1: 'edit', 2: 'person_remove',
  3: 'add_circle', 4: 'edit', 5: 'remove_circle',
  6: 'create_new_folder', 7: 'edit', 8: 'folder_delete',
  9: 'library_add', 10: 'edit', 11: 'delete',
  12: 'note_add', 13: 'edit_note', 14: 'delete',
  15: 'translate', 16: 'schedule', 17: 'edit', 18: 'delete',
  19: 'edit', 20: 'delete', 21: 'delete',
}

const getActivityColor = (activity) => {
  const key = activityKeys[activity] || ''
  if (key.startsWith('create')) return 'activity-create'
  if (key.startsWith('update')) return 'activity-update'
  if (key.startsWith('delete')) return 'activity-delete'
  return ''
}

function ActivityLogList() {
  const { t } = useTranslation('users')
  const [logs, setLogs] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearchTerm, setDebouncedSearchTerm] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [totalCount, setTotalCount] = useState(0)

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

      if (debouncedSearchTerm) {
        requestBody.filtering = {
          criterias: [
            {
              filterBy: 'UserName',
              value: debouncedSearchTerm,
              type: 1 // Contains
            }
          ]
        }
      }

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
  }, [currentPage, pageSize, debouncedSearchTerm])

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

  if (loading) return <SkeletonTable rows={pageSize} columns={4} />
  if (error) return <div className="error">{error}</div>

  return (
    <div className="page activity-log-list">
      <PageHeader icon="history" title={t('activity.title')} count={totalCount} />

      {(logs.length > 0 || searchTerm) && (
        <ListToolbar>
          <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('users.searchPlaceholder')} />
        </ListToolbar>
      )}

      {logs.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon">
            <Icon name="history" size={64} />
          </div>
          <h3>{t('activity.empty.title')}</h3>
          <p>{searchTerm ? t('activity.empty.noMatch') : t('activity.empty.none')}</p>
        </div>
      ) : (
        <div className="mv-table-card">
          <div className="mv-table-scroll">
            <table className="mv-table">
              <thead>
                <tr>
                  <th>{t('users.columns.user')}</th>
                  <th>{t('activity.columns.activity')}</th>
                  <th className="mv-col-tight">{t('activity.columns.when')}</th>
                </tr>
              </thead>
              <tbody>
                {logs.map(log => (
                  <tr key={log.id} className="mv-table-row">
                    <td>
                      <span className="mv-table-primary">{log.userName}</span>
                      <span className="mv-table-muted">#{log.id}</span>
                    </td>
                    <td>
                      <span className={`activity-badge ${getActivityColor(log.activity)}`}>
                        <Icon name={activityIcons[log.activity] || 'info'} size={14} />
                        <span>{log.activityDescription || (activityKeys[log.activity] ? t(`activity.types.${activityKeys[log.activity]}`) : t('activity.unknown', { code: log.activity }))}</span>
                      </span>
                    </td>
                    <td className="mv-col-tight">
                      <TimeCell value={log.activityDate} />
                    </td>
                  </tr>
                ))}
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
    </div>
  )
}

export default ActivityLogList

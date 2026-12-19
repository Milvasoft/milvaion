import { useState, useEffect, useCallback, useMemo } from 'react'
import { useNavigate } from 'react-router-dom'
import Icon from '../../components/Icon'
import AutoRefreshIndicator from '../../components/AutoRefreshIndicator'
import { SkeletonTable } from '../../components/Skeleton'
import { TableEmpty } from '../../components/TableParts'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, FilterPanel, FilterField, ClearFilters } from '../../components/ListPage'
import jobService from '../../services/jobService'
import { formatDateTime } from '../../utils/dateUtils'
import { formatInZone } from '../../utils/timeZones'
import { getApiErrorMessage } from '../../utils/errorUtils'
import './UpcomingExecutions.css'
import Select from '../../components/Select'
import { useTranslation } from 'react-i18next'
import useDataChanged from '../../hooks/useDataChanged'

/**
 * Enums arrive as either a name or an ordinal depending on serializer settings,
 * so both are accepted rather than assuming one.
 */
const HEALTH = {
  0: 'Scheduled',
  1: 'Projected',
  2: 'NotScheduled',
  3: 'InvalidSchedule',
}

const KIND = {
  0: 'Job',
  1: 'Workflow',
}

const normalize = (map, value) => (typeof value === 'number' ? map[value] : value)

/* `tone` is the shared vocabulary from `table.css` - it colours the status label and the
   row's left edge together, so a problem is visible before the column is read. */
const HEALTH_META = {
  Scheduled: {
    tone: 'success',
    icon: 'check_circle',
    labelKey: 'upcoming.health.scheduled',
    titleKey: 'upcoming.health.scheduledTitle',
  },
  Projected: {
    tone: 'info',
    icon: 'calculate',
    labelKey: 'upcoming.health.projected',
    titleKey: 'upcoming.health.projectedTitle',
  },
  NotScheduled: {
    tone: 'danger',
    icon: 'error',
    labelKey: 'upcoming.health.notScheduled',
    titleKey: 'upcoming.health.notScheduledTitle',
  },
  InvalidSchedule: {
    tone: 'danger',
    icon: 'report',
    labelKey: 'upcoming.health.invalid',
    titleKey: 'upcoming.health.invalidTitle',
  },
}

const WINDOWS = [
  { hours: 1, labelKey: 'upcoming.windows.h1' },
  { hours: 6, labelKey: 'upcoming.windows.h6' },
  { hours: 24, labelKey: 'upcoming.windows.h24' },
  { hours: 168, labelKey: 'upcoming.windows.d7' },
]

function UpcomingExecutions() {
  const { t } = useTranslation('executions')
  const navigate = useNavigate()

  const [data, setData] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [withinHours, setWithinHours] = useState(24)
  const [kind, setKind] = useState('')
  const [searchTerm, setSearchTerm] = useState('')
  const [onlyProblems, setOnlyProblems] = useState(false)

  const [autoRefreshEnabled, setAutoRefreshEnabled] = useState(() => {
    const saved = localStorage.getItem('upcoming_autoRefresh')
    return saved !== null ? saved === 'true' : true
  })
  const [lastRefreshTime, setLastRefreshTime] = useState(null)

  // Ticks once a second so the countdown column stays live between refreshes.
  const [, forceTick] = useState(0)

  // Typing should not fire a request per keystroke - the search path costs a database
  // query plus a pipelined Redis lookup.
  const [debouncedSearch, setDebouncedSearch] = useState('')

  useEffect(() => {
    const timeout = setTimeout(() => setDebouncedSearch(searchTerm.trim()), 400)

    return () => clearTimeout(timeout)
  }, [searchTerm])

  const load = useCallback(async () => {
    try {
      setError(null)

      const response = await jobService.getUpcoming({
        withinHours,
        limit: 200,
        searchTerm: debouncedSearch || undefined,
        kind: kind === '' ? undefined : Number(kind),
        onlyProblems,
      })

      setData(response?.data?.data ?? response?.data ?? null)
      setLastRefreshTime(new Date())
    } catch (err) {
      setError(getApiErrorMessage(err, t('upcoming.loadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  }, [withinHours, kind, debouncedSearch, onlyProblems, t])

  useDataChanged(() => load())

  useEffect(() => {
    load()
  }, [load])

  useEffect(() => {
    if (!autoRefreshEnabled) return

    const interval = setInterval(load, 30000)

    return () => clearInterval(interval)
  }, [load, autoRefreshEnabled])

  useEffect(() => {
    const interval = setInterval(() => forceTick(n => n + 1), 1000)

    return () => clearInterval(interval)
  }, [])

  // AutoRefreshIndicator wires onToggle straight to onClick, so this receives the click
  // event rather than the new value - the flip has to happen here.
  const handleAutoRefreshToggle = () => {
    setAutoRefreshEnabled(current => {
      const next = !current

      localStorage.setItem('upcoming_autoRefresh', String(next))

      return next
    })
  }

  /*
   * Countdowns are measured against the server clock, not the browser's. A workstation
   * a couple of minutes fast would otherwise show runs as overdue while the dispatcher
   * still considers them early - and this page exists to be believed on that point.
   */
  const clockOffsetMs = useMemo(() => {
    if (!data?.asOfUtc) return 0

    const asOf = new Date(data.asOfUtc).getTime()

    return Number.isNaN(asOf) ? 0 : Date.now() - asOf
  }, [data?.asOfUtc])

  const serverNow = Date.now() - clockOffsetMs

  const formatCountdown = (scheduledAt) => {
    if (!scheduledAt) return '—'

    const target = new Date(scheduledAt).getTime()

    if (Number.isNaN(target)) return '—'

    const diffSeconds = Math.round((target - serverNow) / 1000)

    if (diffSeconds <= 0) return t('upcoming.countdown.due')

    if (diffSeconds < 60) return t('upcoming.countdown.seconds', { s: diffSeconds })

    const minutes = Math.floor(diffSeconds / 60)

    if (minutes < 60) return t('upcoming.countdown.minutes', { m: minutes })

    const hours = Math.floor(minutes / 60)

    if (hours < 24) return t('upcoming.countdown.hours', { h: hours, m: minutes % 60 })

    return t('upcoming.countdown.days', { d: Math.floor(hours / 24), h: hours % 24 })
  }

  const isOverdue = (item) => {
    if (!item.scheduledAt) return false

    return new Date(item.scheduledAt).getTime() <= serverNow
  }

  const openItem = (item) => {
    const itemKind = normalize(KIND, item.kind)

    navigate(itemKind === 'Workflow' ? `/workflows/${item.id}` : `/jobs/${item.id}`)
  }

  const items = data?.items ?? []

  // The window is a range rather than a filter, so it stays out of the count and the clear.
  const filterCount = (kind !== '' ? 1 : 0) + (onlyProblems ? 1 : 0)

  const clearFilters = () => {
    setKind('')
    setOnlyProblems(false)
  }

  const header = (
    <>
      <ListHeader
        icon="schedule_send"
        title={t('upcoming.title')}
        meta={<>
          <span>{t('upcoming.subtitle')}</span>
          {data && <span>{data.hasMore ? t('upcoming.totalMore', { count: items.length }) : t('upcoming.total', { count: items.length })}</span>}
          {data?.notScheduledCount > 0 && <span className="is-bad">{t('upcoming.withoutRunTime', { count: data.notScheduledCount })}</span>}
        </>}
      />

      <ListToolbar>
        <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('upcoming.searchPlaceholder')} />

        <SegmentedFilter
          label={t('upcoming.window')}
          value={withinHours}
          onChange={setWithinHours}
          options={WINDOWS.map(w => ({ value: w.hours, label: t(w.labelKey) }))}
        />

        <FilterPanel count={filterCount} onClear={clearFilters}>
          <FilterField label={t('common:fields.type')} htmlFor="upcomingKind">
            <Select id="upcomingKind" value={kind} onChange={(e) => setKind(e.target.value)}>
              <option value="">{t('upcoming.kinds.all')}</option>
              <option value="0">{t('upcoming.kinds.jobs')}</option>
              <option value="1">{t('upcoming.kinds.workflows')}</option>
            </Select>
          </FilterField>

          <FilterField label={t('common:fields.status')}>
            <label className="upcoming-toggle">
              <input
                type="checkbox"
                checked={onlyProblems}
                onChange={(e) => setOnlyProblems(e.target.checked)}
              />
              <span>{t('upcoming.onlyProblems')}</span>
            </label>
          </FilterField>
        </FilterPanel>

        <ClearFilters count={filterCount} onClear={clearFilters} />
      </ListToolbar>
    </>
  )

  if (loading) {
    return (
      <div className="page upcoming-page">
        {header}
        <SkeletonTable rows={8} columns={6} />
      </div>
    )
  }

  if (error) return <div className="page upcoming-page">{header}<div className="error">{error}</div></div>

  return (
    <div className="page upcoming-page">
      {header}

      {data && !data.schedulerReachable && (
        <div className="upcoming-banner critical">
          <Icon name="cloud_off" size={20} />
          <div>
            <strong>{t('upcoming.unreachableTitle')}</strong>
            <p>
              {t('upcoming.unreachableText')}
            </p>
          </div>
        </div>
      )}

      {data?.notScheduledCount > 0 && !onlyProblems && (
        <div className="upcoming-banner warning">
          <Icon name="warning" size={20} />
          <div>
            <strong>
              {t('upcoming.notScheduledTitle', { count: data.notScheduledCount })}
            </strong>
            <p>
              {t('upcoming.notScheduledText')}
            </p>
          </div>
          <button className="btn-secondary" data-tour="upcoming.not-scheduled" onClick={() => setOnlyProblems(true)}>
            {t('upcoming.showOnlyThese')}
          </button>
        </div>
      )}

      {data?.healthScanTruncated && (
        <div className="upcoming-banner info">
          <Icon name="info" size={20} />
          <div>
            <p>
              {t('upcoming.truncated')}
            </p>
          </div>
        </div>
      )}

      <div className="mv-table-card">
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th className="mv-col-tight">{t('upcoming.columns.when')}</th>
                <th>{t('common:fields.name')}</th>
                <th className="mv-col-tight">{t('common:fields.type')}</th>
                <th>{t('upcoming.columns.schedule')}</th>
                <th>{t('upcoming.columns.target')}</th>
                <th className="mv-col-tight">{t('common:fields.status')}</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 && (
                <TableEmpty
                  colSpan={6}
                  icon="event_available"
                  message={onlyProblems
                    ? t('upcoming.emptyProblems')
                    : t('upcoming.empty')}
                />
              )}

              {items.map((item, index) => {
                const health = normalize(HEALTH, item.health)
                const meta = HEALTH_META[health] ?? HEALTH_META.Scheduled
                const itemKind = normalize(KIND, item.kind)
                const overdue = isOverdue(item)

                return (
                  <tr
                    key={`${item.id}-${index}`}
                    /* A run the dispatcher is not holding is the reason to read this page,
                       so it is marked down the row edge rather than only in the last
                       column. */
                    className={`mv-table-row is-clickable tone-${meta.tone}`}
                    onClick={() => openItem(item)}
                  >
                    <td className="mv-col-tight">
                      {item.scheduledAt ? (
                        <>
                          <span
                            className={'mv-table-primary' + (overdue ? ' upcoming-overdue' : '')}
                            title={formatDateTime(item.scheduledAt)}
                          >
                            {formatCountdown(item.scheduledAt)}
                          </span>
                          <span className="mv-table-muted">{formatDateTime(item.scheduledAt)}</span>
                          {item.timeZoneId && item.timeZoneId !== 'UTC' && (
                            <span className="mv-table-muted" title={t('upcoming.wallClock', { zone: item.timeZoneId })}>
                              {formatInZone(item.scheduledAt, item.timeZoneId)} {item.timeZoneId}
                            </span>
                          )}
                          {item.shiftedByCalendar && (
                            <span className="mv-table-muted" title={t('upcoming.shiftedTitle')}>
                              <Icon name="event_busy" size={12} /> {t('upcoming.shifted')}
                            </span>
                          )}
                        </>
                      ) : (
                        <span className="mv-table-dim">{t('upcoming.never')}</span>
                      )}
                    </td>

                    <td>
                      <span className="mv-table-primary">{item.displayName}</span>
                      {item.tags && <span className="mv-table-muted">{item.tags}</span>}
                    </td>

                    <td className="mv-col-tight">
                      <span className="mv-status tone-idle">
                        <Icon name={itemKind === 'Workflow' ? 'account_tree' : 'work'} size={14} />
                        {itemKind === 'Workflow' ? t('upcoming.kind.workflow') : itemKind === 'Job' ? t('upcoming.kind.job') : itemKind}
                      </span>
                    </td>

                    <td>
                      {item.cronExpression
                        ? <code className="mv-table-code">{item.cronExpression}</code>
                        : <span className="mv-table-dim">{t('upcoming.oneTime')}</span>}
                      {item.cronExpression && item.timeZoneId && (
                        <span className="mv-table-muted">{item.timeZoneId}</span>
                      )}
                    </td>

                    <td>
                      {itemKind === 'Workflow'
                        ? <span className="mv-table-dim">—</span>
                        : (
                          <>
                            <span className="mv-table-primary">{item.workerId || '—'}</span>
                            {item.jobNameInWorker && (
                              <span className="mv-table-muted">{item.jobNameInWorker}</span>
                            )}
                          </>
                        )}
                    </td>

                    <td className="mv-col-tight">
                      <span className={`mv-status tone-${meta.tone}`} title={t(meta.titleKey)}>
                        <Icon name={meta.icon} size={14} />
                        {t(meta.labelKey)}
                      </span>
                      {item.isExternal && (
                        <span className="mv-table-muted" title={t('upcoming.externalTitle')}>
                          {t('upcoming.external')}
                        </span>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>

        {data?.hasMore && (
          <div className="mv-table-footer">
            {t('upcoming.hasMore')}
          </div>
        )}
      </div>

      <AutoRefreshIndicator
        enabled={autoRefreshEnabled}
        onToggle={handleAutoRefreshToggle}
        lastRefreshTime={lastRefreshTime}
        intervalSeconds={30}
      />
    </div>
  )
}

export default UpcomingExecutions

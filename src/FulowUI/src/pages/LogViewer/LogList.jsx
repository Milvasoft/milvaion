import { Fragment, useState, useEffect, useCallback, useRef, useMemo } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import logService from '../../services/logService'
import AskAiButton from '../../components/AskAiButton'
import Icon from '../../components/Icon'
import JobSelect from '../../components/JobSelect'
import { SkeletonTable } from '../../components/Skeleton'
import { Spacer } from '../../components/TableParts'
import { ListHeader, ListToolbar, ListSearch, SegmentedFilter, FilterPanel, FilterField, ActiveFilterChip, ClearFilters, ToolbarEnd } from '../../components/ListPage'
import { formatRelativeTime } from '../../utils/dateUtils'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { t as translate, intlLocale } from '../../i18n'
import './LogList.css'

/*
 * A live tail of worker execution logs.
 *
 * There is no websocket for logs, so "realtime" here is HTTP polling: every few seconds the
 * newest page is fetched and merged into what is already on screen, deduped by id. Newest
 * lines sit at the top, so new activity appears without the reader having to scroll. Paging
 * older is a separate, explicit action - a tail that keeps growing on its own would fight
 * the reader trying to look at something further up.
 */

const POLL_MS = 3000
const PAGE_SIZE = 100
const HARD_CAP = 2000

const levelOptions = (t) => [
  { value: '', label: t('common:values.all') },
  { value: 'Information', label: t('logs:levels.info') },
  { value: 'Warning', label: t('logs:levels.warning') },
  { value: 'Error', label: t('logs:levels.error') },
]

/** Maps a worker-reported level onto one of the shared status tones. */
const levelTone = (level) => {
  const l = (level || '').toLowerCase()
  if (l.startsWith('err') || l.startsWith('crit') || l.startsWith('fatal') || l.startsWith('fail')) return 'danger'
  if (l.startsWith('warn')) return 'warning'
  if (l.startsWith('info')) return 'info'
  return 'idle'
}

const levelRank = (level) => {
  const t = levelTone(level)
  return t === 'danger' ? 3 : t === 'warning' ? 2 : t === 'info' ? 1 : 0
}

const shortId = (id) => (id ? String(id).slice(0, 8) : '')

/*
 * Log timestamps. A line from today shows only its time; an older line also shows its day, so a
 * time is never mistaken for today. The flat list also gets a divider at the start of each day.
 */
const toDate = (value) => {
  if (!value) return null
  const date = value instanceof Date ? value : new Date(value)
  return Number.isNaN(date.getTime()) ? null : date
}

const startOfDay = (date) => new Date(date.getFullYear(), date.getMonth(), date.getDate())

const daysAgo = (date) => Math.round((startOfDay(new Date()) - startOfDay(date)) / 86400000)

const dayKey = (value) => {
  const date = toDate(value)
  return date ? `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}` : ''
}

const capitalize = (text) => (text ? text.charAt(0).toLocaleUpperCase(intlLocale()) + text.slice(1) : text)

const fmt = (date, options) => new Intl.DateTimeFormat(intlLocale(), options).format(date)

/** "14:05:12" today, "3 Dec 14:05:12" on another day this year, "3 Dec 2025 14:05:12" before that. */
const formatLineStamp = (value) => {
  const date = toDate(value)
  if (!date) return '—'
  const time = fmt(date, { hour: 'numeric', minute: '2-digit', second: '2-digit' })
  if (daysAgo(date) === 0) return time
  const sameYear = date.getFullYear() === new Date().getFullYear()
  return `${fmt(date, sameYear ? { day: 'numeric', month: 'short' } : { day: 'numeric', month: 'short', year: 'numeric' })} ${time}`
}

/** Full date and time with seconds, for tooltips. */
const formatFullStamp = (value) => {
  const date = toDate(value)
  return date ? fmt(date, { dateStyle: 'full', timeStyle: 'medium' }) : ''
}

/** "Today · Friday, December 4, 2026", "Yesterday · …", or just the date for older days. */
const formatDayLabel = (value) => {
  const date = toDate(value)
  if (!date) return ''
  const full = fmt(date, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })
  const ago = daysAgo(date)
  if (ago === 0 || ago === 1) {
    const relative = new Intl.RelativeTimeFormat(intlLocale(), { numeric: 'auto' }).format(-ago, 'day')
    return `${capitalize(relative)} · ${full}`
  }
  return full
}

const byTimestampDesc = (a, b) => {
  const d = new Date(b.timestamp) - new Date(a.timestamp)
  return d !== 0 ? d : (String(a.id) < String(b.id) ? 1 : -1)
}

/** Adds only unseen lines, keeps the list newest-first, and caps how much is held. */
const mergeDesc = (existing, incoming) => {
  const map = new Map(existing.map((l) => [l.id, l]))
  let added = 0
  for (const line of incoming) {
    if (!map.has(line.id)) { map.set(line.id, line); added += 1 }
  }
  if (!added) return existing
  return Array.from(map.values()).sort(byTimestampDesc).slice(0, HARD_CAP)
}

function LogList() {
  const { t } = useTranslation('logs')
  const location = useLocation()

  // Filters. A job id can arrive from another page (e.g. "view logs for this job").
  const [jobId, setJobId] = useState(location.state?.jobId || '')
  const [level, setLevel] = useState('')
  const [searchTerm, setSearchTerm] = useState('')
  const [debouncedSearch, setDebouncedSearch] = useState('')
  const [groupByOccurrence, setGroupByOccurrence] = useState(false)
  const [includeData, setIncludeData] = useState(false)
  const [live, setLive] = useState(true)

  // Data.
  const [logs, setLogs] = useState([])
  const [loading, setLoading] = useState(true)
  const [refreshing, setRefreshing] = useState(false)
  const [loadingOlder, setLoadingOlder] = useState(false)
  const [hasMore, setHasMore] = useState(false)
  const [error, setError] = useState(null)
  const [lastRefresh, setLastRefresh] = useState(null)

  const [expanded, setExpanded] = useState(() => new Set())
  const [collapsedGroups, setCollapsedGroups] = useState(() => new Set())

  const olderPageRef = useRef(1)

  // Debounce the free-text box so a poll does not fire on every keystroke.
  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearch(searchTerm.trim()), 400)
    return () => clearTimeout(timer)
  }, [searchTerm])

  const baseParams = useCallback((extra = {}) => ({
    jobId: jobId || undefined,
    level: level || undefined,
    searchTerm: debouncedSearch || undefined,
    includeData: includeData || undefined,
    rowCount: PAGE_SIZE,
    ...extra,
  }), [jobId, level, debouncedSearch, includeData])

  // Full reload whenever the filter set changes.
  const reload = useCallback(async () => {
    setLoading(true)
    setError(null)
    olderPageRef.current = 1
    try {
      const res = await logService.search(baseParams({ pageNumber: 1 }))
      const dto = res?.data || {}
      setLogs([...(dto.logs || [])].sort(byTimestampDesc))
      setHasMore(!!dto.hasMore)
      setLastRefresh(new Date())
    } catch (err) {
      setError(getApiErrorMessage(err, translate('logs:errors.load')))
      setLogs([])
      setHasMore(false)
    } finally {
      setLoading(false)
    }
  }, [baseParams])

  useEffect(() => { reload() }, [reload])

  // The poll body reads current filters through a ref so the interval never goes stale and
  // never needs tearing down on every filter change.
  const pollRef = useRef(null)
  pollRef.current = async () => {
    setRefreshing(true)
    try {
      const res = await logService.search(baseParams({ pageNumber: 1 }))
      const dto = res?.data || {}
      setLogs((prev) => mergeDesc(prev, dto.logs || []))
      setLastRefresh(new Date())
      setError(null)
    } catch (err) {
      // A dropped poll is not worth interrupting the view over; the next one recovers.
      console.debug('Log poll failed:', err)
    } finally {
      setRefreshing(false)
    }
  }

  useEffect(() => {
    if (!live || loading) return undefined
    const id = setInterval(() => { pollRef.current?.() }, POLL_MS)
    return () => clearInterval(id)
  }, [live, loading])

  const loadOlder = useCallback(async () => {
    if (loadingOlder || !hasMore) return
    setLoadingOlder(true)
    try {
      const next = olderPageRef.current + 1
      const res = await logService.search(baseParams({ pageNumber: next }))
      const dto = res?.data || {}
      olderPageRef.current = next
      setLogs((prev) => mergeDesc(prev, dto.logs || []))
      setHasMore(!!dto.hasMore)
    } catch (err) {
      console.error(err)
    } finally {
      setLoadingOlder(false)
    }
  }, [baseParams, hasMore, loadingOlder])

  const toggleExpand = (id) => setExpanded((prev) => {
    const next = new Set(prev)
    if (next.has(id)) next.delete(id); else next.add(id)
    return next
  })

  const toggleGroup = (id) => setCollapsedGroups((prev) => {
    const next = new Set(prev)
    if (next.has(id)) next.delete(id); else next.add(id)
    return next
  })

  // Group the loaded lines by occurrence, newest occurrence first. `logs` is already sorted
  // newest-first, so first-seen insertion order gives exactly that.
  const groups = useMemo(() => {
    if (!groupByOccurrence) return null
    const map = new Map()
    for (const line of logs) {
      let group = map.get(line.occurrenceId)
      if (!group) {
        group = { occurrenceId: line.occurrenceId, jobId: line.jobId, jobName: line.jobName, lines: [], latest: line.timestamp, worst: 0 }
        map.set(line.occurrenceId, group)
      }
      group.lines.push(line)
      if (new Date(line.timestamp) > new Date(group.latest)) group.latest = line.timestamp
      const rank = levelRank(line.level)
      if (rank > group.worst) group.worst = rank
    }
    return Array.from(map.values())
  }, [logs, groupByOccurrence])

  const rankTone = (rank) => (rank === 3 ? 'danger' : rank === 2 ? 'warning' : rank === 1 ? 'info' : 'idle')

  const hasActiveFilters = !!(jobId || level || debouncedSearch)
  const filterCount = (jobId ? 1 : 0) + (level ? 1 : 0)

  const clearFilters = () => {
    setJobId('')
    setLevel('')
  }

  // The chip names the job from a loaded line when there is one; the id stands in until then.
  const jobLabel = jobId ? (logs.find(line => line.jobId === jobId)?.jobName || shortId(jobId)) : ''

  const renderValue = (line, key) => {
    if (!line.data || !(key in line.data)) return includeData ? 'null' : '·'
    const value = line.data[key]
    return typeof value === 'object' ? JSON.stringify(value) : String(value)
  }

  const renderLine = (line) => {
    const tone = levelTone(line.level)
    const keys = line.dataKeys || []
    const isOpen = expanded.has(line.id)
    return (
      <div className={`log-row tone-${tone}`} key={line.id}>
        <div className="log-line-bar">
        <button
          type="button"
          className="log-line"
          onClick={() => keys.length > 0 && toggleExpand(line.id)}
        >
          <span className="log-time" title={formatFullStamp(line.timestamp)}>{formatLineStamp(line.timestamp)}</span>
          <span className={`log-level tone-${tone}`}>
            <span className="log-dot" />
            {line.level || t('line.noLevel')}
          </span>
          {!groupByOccurrence && line.jobName && (
            <span className="log-job" title={line.jobName}>{line.jobName}</span>
          )}
          {line.category && <span className="log-cat">{line.category}</span>}
          <span className="log-msg">{line.message}</span>
          {line.exceptionType && <span className="log-exc" title={line.exceptionType}>{line.exceptionType}</span>}
          {keys.length > 0 && (
            <span className="log-fields">
              <Icon name={isOpen ? 'expand_less' : 'expand_more'} size={14} />
              {keys.length}
            </span>
          )}
        </button>
        {line.occurrenceId && (
          <Link
            to={`/occurrences/${line.occurrenceId}`}
            className="log-open"
            title={t('line.openOccurrence')}
            aria-label={t('line.openOccurrence')}
          >
            <Icon name="open_in_new" size={15} />
          </Link>
        )}
        </div>
        {isOpen && keys.length > 0 && (
          <div className="log-data">
            {keys.map((key) => (
              <div className="log-data-row" key={key}>
                <span className="log-data-key">{key}</span>
                <span className="log-data-val">{renderValue(line, key)}</span>
              </div>
            ))}
            {!includeData && (
              <p className="log-data-hint">{t('line.dataHint')}</p>
            )}
          </div>
        )}
      </div>
    )
  }

  return (
    <div className="page log-list">
      <ListHeader
        icon="terminal"
        title={t('title')}
        meta={logs.length > 0 && <span>{hasMore ? t('header.linesMore', { count: logs.length }) : t('header.lines', { count: logs.length })}</span>}
      />

      <ListToolbar>
        <ListSearch value={searchTerm} onChange={setSearchTerm} placeholder={t('filters.search')} />
        <SegmentedFilter label={t('filters.level')} options={levelOptions(t)} value={level} onChange={setLevel} />

        <FilterPanel count={jobId ? 1 : 0} onClear={() => setJobId('')}>
          <FilterField label={t('filters.job')} wide>
            <JobSelect value={jobId} onChange={(id) => setJobId(id)} placeholder={t('filters.allJobs')} />
          </FilterField>
        </FilterPanel>

        {jobId && (
          <ActiveFilterChip icon="work" onRemove={() => setJobId('')}>
            {jobLabel}
          </ActiveFilterChip>
        )}

        <ClearFilters count={filterCount} onClear={clearFilters} />

        <ToolbarEnd>
          {logs.length > 0 && (
            <AskAiButton
              className="log-toggle"
              iconSize={16}
              subject={{
                kind: 'logs',
                title: jobLabel ? t('assistant:subject.jobLogsTitle', { name: jobLabel }) : t('assistant:subject.logsTitle'),
                jobId: jobId || undefined,
                level: level || undefined,
                searchTerm: debouncedSearch || undefined
              }}
              text={jobLabel ? t('assistant:subject.jobLogsAsk', { name: jobLabel }) : t('assistant:subject.logsAsk')}
              label={t('assistant:subject.summarize')}
              data-tour="logs.summarize"
            />
          )}
          <button
            type="button"
            className={`log-toggle ${groupByOccurrence ? 'is-active' : ''}`}
            data-tour="logs.group"
            onClick={() => setGroupByOccurrence((v) => !v)}
            title={t('filters.groupTitle')}
          >
            <Icon name="workspaces" size={16} />
            <span>{t('filters.group')}</span>
          </button>
          <button
            type="button"
            className={`log-toggle ${includeData ? 'is-active' : ''}`}
            data-tour="logs.show-data"
            onClick={() => setIncludeData((v) => !v)}
            title={t('filters.showDataTitle')}
          >
            <Icon name="data_object" size={16} />
            <span>{t('filters.showData')}</span>
          </button>
          {lastRefresh && (
            <span className="log-updated" title={formatFullStamp(lastRefresh)}>
              {refreshing ? t('common:state.updating') : t('header.updated', { time: formatRelativeTime(lastRefresh) })}
            </span>
          )}
          <button
            type="button"
            className={`log-live ${live ? 'is-live' : ''}`}
            data-tour="logs.live"
            onClick={() => setLive((v) => !v)}
            title={live ? t('header.pause') : t('header.resume')}
          >
            <span className="log-live-dot" />
            {live ? t('header.live') : t('header.paused')}
          </button>
        </ToolbarEnd>
      </ListToolbar>

      {loading ? (
        <SkeletonTable rows={12} columns={4} />
      ) : error && logs.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="error" size={64} /></div>
          <h3>{t('empty.loadFailedTitle')}</h3>
          <p>{error}</p>
          <button type="button" className="empty-action-btn" onClick={reload}>{t('common:actions.tryAgain')}</button>
        </div>
      ) : logs.length === 0 ? (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="terminal" size={64} /></div>
          <h3>{t('empty.title')}</h3>
          <p>{hasActiveFilters ? t('empty.filtered') : t('empty.text')}</p>
        </div>
      ) : (
        <div className="log-console">
          {groupByOccurrence && groups ? (
            groups.map((group) => {
              const tone = rankTone(group.worst)
              const collapsed = collapsedGroups.has(group.occurrenceId)
              return (
                <div className={`log-group tone-${tone}`} key={group.occurrenceId}>
                  <button type="button" className="log-group-head" onClick={() => toggleGroup(group.occurrenceId)}>
                    <Icon name={collapsed ? 'chevron_right' : 'expand_more'} size={18} />
                    <span className="log-group-job">{group.jobName || t('group.unknownJob')}</span>
                    <span className="log-group-occ" title={group.occurrenceId}>#{shortId(group.occurrenceId)}</span>
                    <span className={`log-level tone-${tone}`}>
                      <span className="log-dot" />
                      {t('group.lines', { count: group.lines.length })}
                    </span>
                    <Spacer />
                    <span className="log-group-time" title={formatFullStamp(group.latest)}>
                      {formatLineStamp(group.latest)} · {formatRelativeTime(group.latest)}
                    </span>
                  </button>
                  {!collapsed && <div className="log-group-body">{group.lines.map(renderLine)}</div>}
                </div>
              )
            })
          ) : (
            logs.map((line, index) => {
              const day = dayKey(line.timestamp)
              const newDay = index === 0 || day !== dayKey(logs[index - 1].timestamp)
              return newDay ? (
                <Fragment key={`day-${line.id}`}>
                  <div className="log-day">{formatDayLabel(line.timestamp)}</div>
                  {renderLine(line)}
                </Fragment>
              ) : renderLine(line)
            })
          )}

          {hasMore ? (
            <div className="log-more">
              <button type="button" className="log-more-btn" onClick={loadOlder} disabled={loadingOlder}>
                {loadingOlder ? t('common:state.loading') : t('more.loadOlder')}
              </button>
            </div>
          ) : (
            <div className="log-end">{t('more.end')}</div>
          )}
        </div>
      )}
    </div>
  )
}

export default LogList

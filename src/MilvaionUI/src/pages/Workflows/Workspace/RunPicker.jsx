import { useEffect, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { Link, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { formatDate, formatDurationMs } from '../../../utils/dateUtils'
import { RelativeTime, RunStatusBadge } from '../WorkflowViewParts'

/** One run in the picker's list. */
function RunItem({ run, active, to, onPick }) {
  const { t } = useTranslation('workflows')

  return (
    <Link to={to} onClick={onPick} className={'wsx-run' + (active ? ' is-active' : '')} aria-current={active ? 'page' : undefined}>
      <div className="wsx-run-top">
        <RunStatusBadge status={run.status} />
        <code className="wsx-mono">{run.id.substring(0, 8)}</code>
      </div>
      <div className="wsx-run-sub">
        {run.startTime ? <RelativeTime value={run.startTime} /> : run.scheduledAt ? <span title={formatDate(run.scheduledAt)}><Icon name="schedule" size={12} /> {formatDate(run.scheduledAt)}</span> : '—'}
        <span>{run.durationMs ? formatDurationMs(run.durationMs) : ''}</span>
        <span className="wsx-dim">v{run.workflowVersion}</span>
      </div>
      <div className="wsx-run-reason" title={run.triggerReason || undefined}>{run.triggerReason || t('detail.runs.noReason')}</div>
    </Link>
  )
}

RunItem.propTypes = { run: PropTypes.object.isRequired, active: PropTypes.bool, to: PropTypes.string.isRequired, onPick: PropTypes.func }

/**
 * The run shown in runs mode, beside the mode tabs: the arrows step to the newer or the older run, and the
 * button opens the list of runs to pick another. It takes the place of the list that was beside the run.
 */
function RunPicker({ runs, runId, pathOf, onRefresh }) {
  const { t } = useTranslation('workflows')
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const rootRef = useRef(null)

  useEffect(() => {
    if (!open) return undefined

    const onDown = (event) => { if (!rootRef.current?.contains(event.target)) setOpen(false) }
    const onKey = (event) => { if (event.key === 'Escape') setOpen(false) }
    document.addEventListener('mousedown', onDown)
    document.addEventListener('keydown', onKey)

    return () => {
      document.removeEventListener('mousedown', onDown)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  if (!runs?.length) return null

  // Newest first, as the API lists them.
  const index = runs.findIndex(run => run.id === runId)
  const current = index >= 0 ? runs[index] : null
  const newer = index > 0 ? runs[index - 1] : null
  const older = index >= 0 && index < runs.length - 1 ? runs[index + 1] : null

  return (
    <div className="wsx-runpick" ref={rootRef}>
      <button type="button" className="wsx-icon-btn wsx-icon-btn--sm" disabled={!older} onClick={() => older && navigate(pathOf(older.id))} title={t('workspace.olderRun')} aria-label={t('workspace.olderRun')}>
        <Icon name="chevron_left" size={18} />
      </button>
      <button type="button" className={'wsx-runpick-btn' + (open ? ' is-open' : '')} onClick={() => setOpen(o => !o)} aria-haspopup="listbox" aria-expanded={open} title={t('workspace.pickRun')}>
        {current ? (
          <>
            <RunStatusBadge status={current.status} />
            <code className="wsx-mono">{current.id.substring(0, 8)}</code>
            <span className="wsx-dim">{current.startTime ? <RelativeTime value={current.startTime} /> : ''}</span>
            <span className="wsx-dim">{t('workspace.runOf', { index: index + 1, count: runs.length })}</span>
          </>
        ) : <span>{t('workspace.pickRun')}</span>}
        <Icon name="expand_more" size={16} />
      </button>
      <button type="button" className="wsx-icon-btn wsx-icon-btn--sm" disabled={!newer} onClick={() => newer && navigate(pathOf(newer.id))} title={t('workspace.newerRun')} aria-label={t('workspace.newerRun')}>
        <Icon name="chevron_right" size={18} />
      </button>

      {open && (
        <div className="wsx-runpick-menu" role="listbox" aria-label={t('workspace.runs')}>
          <div className="wsx-runpick-head">
            <span>{t('workspace.runs')} <span className="wsx-count">{runs.length}</span></span>
            <button type="button" className="wsx-icon-btn wsx-icon-btn--sm" onClick={onRefresh} title={t('workspace.refresh')} aria-label={t('workspace.refresh')}>
              <Icon name="refresh" size={16} />
            </button>
          </div>
          <div className="wsx-runpick-list">
            {runs.map(run => <RunItem key={run.id} run={run} active={run.id === runId} to={pathOf(run.id)} onPick={() => setOpen(false)} />)}
          </div>
        </div>
      )}
    </div>
  )
}

RunPicker.propTypes = {
  runs: PropTypes.array,
  runId: PropTypes.string,
  pathOf: PropTypes.func.isRequired,
  onRefresh: PropTypes.func.isRequired,
}

export default RunPicker

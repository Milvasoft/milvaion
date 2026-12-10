import { useTranslation } from 'react-i18next'
import { formatDate, parseApiInstant } from '../../utils/dateUtils'
import { formatRelativeIntl } from '../../i18n/format'
import { runStatus } from './workflowListStats'
import { RUN_TONE, STEP_TONE } from './workflowView'
import './WorkflowView.css'

/** The status of a workflow run as a badge; a running one pulses. */
export function RunStatusBadge({ status, children }) {
  const { label } = runStatus(status)
  const tone = RUN_TONE[status] ?? 'idle'

  return (
    <span className={`wv-badge is-${tone}`}>
      <span className={'wv-dot' + (tone === 'run' ? ' is-pulse' : '')} />
      {label}
      {children}
    </span>
  )
}

/** The status of a step run as a badge. `color` is a key of the run page's step colours. */
export function StepStatusBadge({ color, label }) {
  const tone = STEP_TONE[color] ?? 'idle'

  return (
    <span className={`wv-badge is-${tone}`}>
      <span className={'wv-dot' + (tone === 'run' ? ' is-pulse' : '')} />
      {label}
    </span>
  )
}

/** One tile of a stats row. */
export function StatTile({ label, value, sub, tone, small = false, title }) {
  return (
    <div className={`wv-stat${tone ? ` wv-stat--${tone}` : ''}`} title={title}>
      <div className="wv-stat-l">{label}</div>
      <div className={'wv-stat-v' + (small ? ' wv-stat-v--sm' : '')}>{value}</div>
      {sub != null && <div className="wv-stat-s">{sub}</div>}
    </div>
  )
}

/** "3 hours ago", with the full date on hover. */
export function RelativeTime({ value }) {
  const { t } = useTranslation('common')
  const date = parseApiInstant(value)

  if (!date) return <span className="wv-dim">{t('state.never')}</span>

  return <span title={formatDate(date)}>{formatRelativeIntl(date)}</span>
}

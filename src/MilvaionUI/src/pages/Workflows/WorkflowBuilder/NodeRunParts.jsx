import Icon from '../../../components/Icon'
import { formatDate } from '../../../utils/dateUtils'

/**
 * Node kartlarının çalışma durumuyla ilgili ortak parçaları.
 *
 * Üç node tipi de aynı rozeti ve aynı meta satırını gösteriyor; ayrı ayrı yazıldığında
 * biri güncellenip diğerleri unutuluyordu.
 */

const statusLabels = {
  0: 'Pending',
  1: 'Running',
  2: 'Done',
  3: 'Failed',
  4: 'Skipped',
  5: 'Cancelled',
  6: 'Delayed',
}

const statusIcons = {
  0: 'hourglass_empty',
  1: 'sync',
  2: 'check_circle',
  3: 'error',
  4: 'skip_next',
  5: 'cancel',
  6: 'schedule',
}

function formatDuration(ms) {
  if (ms == null) return null
  if (ms < 1000) return `${ms}ms`
  if (ms < 60000) return `${(ms / 1000).toFixed(1)}s`

  const minutes = Math.floor(ms / 60000)
  const seconds = Math.round((ms % 60000) / 1000)

  return `${minutes}m ${seconds}s`
}

/**
 * Kartın sağ üstündeki durum rozeti. Çalışmamış bir adım için "Idle" gösterir -
 * rozeti hiç göstermemek, adımı tanım ekranındaki gibi durumsuz gösterirdi.
 */
 
export function RunStatusBadge({ run, waiting = false, label = 'Waiting' }) {
  if (!run) {
    return (
      <span className="wfb-node-badge wfb-node-badge--idle">
        <span className="wfb-node-badge-dot" /> Idle
      </span>
    )
  }

  // A node that waits for an event or an answer is running for the engine, but nothing runs.
  if (waiting) {
    return (
      <span className="wfb-node-badge wfb-node-badge--waiting">
        <Icon name={label === 'Waiting' ? 'notifications_paused' : 'pending_actions'} size={11} /> {label}
      </span>
    )
  }

  return (
    <span className={`wfb-node-badge wfb-node-badge--${run.status}`}>
      <Icon name={statusIcons[run.status] ?? 'help'} size={11} />
      {statusLabels[run.status] ?? 'Unknown'}
    </span>
  )
}

/**
 * Süre ve retry sayısı. Retry yalnızca sıfırdan büyükse gösteriliyor, çünkü her kartta
 * duran bir "0 retry" hiçbir şey anlatmadan yer kaplıyor.
 */
export function RunMetaRow({ run }) {
  if (!run) return null

  const duration = formatDuration(run.durationMs)
  const hasRetries = run.retryCount > 0
  // A Delay or a WaitForEvent with a timeout goes on by itself at this time.
  const wakeAt = run.wakeAt && (run.status === 1 || run.status === 6) ? run.wakeAt : null
  const port = ['received', 'approved', 'rejected', 'timeout'].includes(run.port) ? run.port : null
  // A ForEach: how many of its items ended.
  const items = run.iterations?.length > 0 ? run.iterations : null
  const itemsEnded = items ? items.filter(i => [2, 3, 4, 5].includes(i.status)).length : 0
  const itemsFailed = items ? items.filter(i => i.status === 3 || i.status === 5).length : 0

  const tokens = run.agent?.tokens > 0 ? run.agent.tokens : null

  if (!duration && !hasRetries && !run.error && !wakeAt && !port && !items && !tokens) return null

  return (
    <div className="wfb-node-meta">
      {duration && (
        <span className="wfb-node-tag">
          <Icon name="timer" size={11} /> {duration}
        </span>
      )}

      {tokens && (
        <span className="wfb-node-tag" title={`${tokens} tokens`}>
          <Icon name="token" size={11} /> {tokens >= 1000 ? `${(tokens / 1000).toFixed(1)}k` : tokens}
        </span>
      )}

      {items && (
        <span className={`wfb-node-tag ${itemsFailed ? 'wfb-node-tag--error' : ''}`} title={`${itemsEnded} of ${items.length} items ended, ${itemsFailed} failed`}>
          <Icon name="repeat" size={11} /> {itemsEnded}/{items.length}{itemsFailed ? ` · ${itemsFailed} failed` : ''}
        </span>
      )}

      {wakeAt && (
        <span className="wfb-node-tag" title={`Goes on by itself at ${formatDate(wakeAt)}`}>
          <Icon name="alarm" size={11} /> {formatDate(wakeAt)}
        </span>
      )}

      {port && (
        <span className={`wfb-node-tag ${port === 'timeout' ? 'wfb-node-tag--warn' : port === 'rejected' ? 'wfb-node-tag--error' : ''}`} title={`Took the ${port} port`}>
          <Icon name={{ timeout: 'timer_off', received: 'mark_email_read', approved: 'thumb_up', rejected: 'thumb_down' }[port]} size={11} /> {port}
        </span>
      )}

      {hasRetries && (
        <span className="wfb-node-tag wfb-node-tag--warn">
          <Icon name="replay" size={11} /> {run.retryCount}
        </span>
      )}

      {run.error && (
        // A skipped step has the reason it was skipped here.
        <span className={`wfb-node-tag ${run.status === 4 ? '' : 'wfb-node-tag--error'}`} title={run.error}>
          <Icon name={run.status === 4 ? 'info' : 'error'} size={11} /> {run.status === 4 ? 'Reason' : 'Error'}
        </span>
      )}
    </div>
  )
}

/**
 * Kartın altında duran dal etiketleri ("On Success", "On Failure").
 *
 * Bu etiketler eskiden kenarların üzerindeydi; uzaklaştırınca okunmuyor, kenarlar
 * kesiştiğinde hangi etiketin hangi kenara ait olduğu belirsizleşiyordu. Kaynak
 * düğümün içinde durduklarında ikisi de olmuyor.
 */
export function BranchLabels({ branches }) {
  if (!branches?.length) return null

  return (
    <div className="wfb-node-branches">
      {branches.map((branch, index) => (
        <span
          key={`${branch.label}-${index}`}
          className={`wfb-node-branch wfb-node-branch--${branch.tone ?? 'neutral'}`}
          title={branch.label}
        >
          {branch.label}
        </span>
      ))}
    </div>
  )
}

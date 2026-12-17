import { t } from '../i18n'

/**
 * Execution statuses, as the tables render them.
 *
 * The same eight states were written out in `OccurrenceTable`, `ExecutionList` and
 * `FailedOccurrenceList`, each with its own icon and its own idea of which colour meant
 * what - so the same run could be amber on one screen and red on another. One map.
 *
 * `tone` is the shared vocabulary from `table.css`: it colours both the status label and
 * the row's left edge, so the two can never disagree.
 *
 * `label` is a getter, so it is read in the language of the moment it is rendered.
 */
const status = (key, tone, icon) => ({
  get label() { return t(`shared:occurrenceStatus.${key}`) },
  tone,
  icon,
})

export const OCCURRENCE_STATUS = {
  0: status('queued', 'idle', 'schedule'),
  1: status('running', 'active', 'sync'),
  2: status('completed', 'success', 'check_circle'),
  3: status('failed', 'danger', 'error'),
  4: status('cancelled', 'idle', 'block'),
  5: status('timedOut', 'warning', 'timer_off'),
  6: status('unknown', 'idle', 'help'),
  7: status('skipped', 'idle', 'skip_next'),
  8: status('suspended', 'warning', 'pause_circle'),
}

/** Falls back to "Unknown" rather than rendering an empty cell for a status we don't know. */
export const statusOf = (status) => OCCURRENCE_STATUS[status] ?? OCCURRENCE_STATUS[6]

/** A workflow step that is not dispatched yet: it waits for the steps before it, an approval or its delay. */
export const WAITING_STEP = status('waiting', 'idle', 'hourglass_empty')

/**
 * The status of a row of the occurrence list. A workflow step is created as Queued with its run, long before it is
 * dispatched; until then (step status Pending 0 or Delayed 6) it is shown as waiting, not as queued for a worker.
 */
/** A workflow step whose run is scheduled for later: nothing is late, the run starts at `scheduledAt`. */
export const SCHEDULED_STEP = status('scheduled', 'idle', 'event')

export const occurrenceStatusOf = (occurrence, now = Date.now()) => {
  if (occurrence?.status !== 0) return statusOf(occurrence?.status)

  if (occurrence.scheduledAt && new Date(occurrence.scheduledAt).getTime() > now) return SCHEDULED_STEP

  return occurrence.stepStatus === 0 || occurrence.stepStatus === 6 ? WAITING_STEP : statusOf(0)
}

/**
 * The statuses worth putting in a segmented filter, in the order people reach for them.
 *
 * Not all eight: cancelled, unknown and skipped are rare enough that including them would
 * push the control past the width where one glance takes it in. They remain reachable
 * through search and the status column.
 */
const filter = (value, key) => ({ value, get label() { return t(key) } })

export const OCCURRENCE_STATUS_FILTERS = [
  filter(null, 'common:values.all'),
  filter(1, 'shared:occurrenceStatus.running'),
  filter(2, 'shared:occurrenceStatus.completed'),
  filter(3, 'shared:occurrenceStatus.failed'),
  filter(0, 'shared:occurrenceStatus.queued'),
  filter(5, 'shared:occurrenceStatus.timedOut'),
]

/**
 * How long a run took, in milliseconds.
 *
 * Running rows count up from their start, which is why this takes a `now` - the caller
 * ticks a timer and passes it in, so the cell re-renders each second instead of freezing
 * at whatever the duration was when the page loaded.
 */
export const occurrenceDurationMs = (occurrence, now = Date.now()) => {
  if (!occurrence?.startTime || occurrence.status === 0) return null

  if (occurrence.durationMs != null) return occurrence.durationMs < 0 ? null : occurrence.durationMs

  if (occurrence.status === 1) return Math.max(0, now - new Date(occurrence.startTime).getTime())

  if (!occurrence.endTime) return null

  const ms = new Date(occurrence.endTime) - new Date(occurrence.startTime)

  return ms < 0 ? null : ms
}

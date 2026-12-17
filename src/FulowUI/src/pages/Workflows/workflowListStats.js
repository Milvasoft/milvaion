/** What the workflow list shows about the recent runs of a workflow and its next one. */

import { parseApiInstant } from '../../utils/dateUtils'
import { isScheduledForLater } from './runSchedule'
import { t } from '../../i18n'

export const RECENT_RUNS = 20

/** How far ahead the API is asked for the next runs; the most it accepts. */
export const UPCOMING_HOURS = 720
export const UPCOMING_LIMIT = 500

const RUN_TONES = { 0: 'pending', 1: 'running', 2: 'completed', 3: 'failed', 4: 'cancelled', 5: 'partial' }

/** The status of a run in words, and the tone it is drawn in. */
export function runStatus(status) {
  const tone = RUN_TONES[status]

  return tone ? { label: t(`workflows:runStatus.${tone}`), tone } : { label: t('workflows:runStatus.unknown'), tone: 'pending' }
}

/**
 * @param {object[]} runs Runs from the API, the newest first.
 * @returns {{runs: object[], scheduled: object[], averageMs: number|null, averagedOver: number}}
 *   `runs` has the oldest first and leaves out those that wait for their time, which are in `scheduled`.
 */
export function summarizeRuns(runs) {
  const scheduled = runs.filter(isScheduledForLater)
  const started = runs.filter(run => !isScheduledForLater(run)).slice(0, RECENT_RUNS)

  // A failed or cancelled run stopped early, so its duration says nothing about a whole one.
  const durations = started.filter(r => (r.status === 2 || r.status === 5) && r.durationMs != null).map(r => r.durationMs)

  return {
    runs: started.reverse(),
    scheduled,
    averageMs: durations.length > 0 ? durations.reduce((sum, ms) => sum + ms, 0) / durations.length : null,
    averagedOver: durations.length,
  }
}

/** "3 completed, 1 failed", for a strip that otherwise says it with colours only. */
export function describeRuns(runs) {
  const counts = new Map()

  for (const run of runs) {
    const tone = RUN_TONES[run.status] ?? 'unknown'

    counts.set(tone, (counts.get(tone) ?? 0) + 1)
  }

  return [...counts].map(([tone, count]) => t(`workflows:runCounts.${tone}`, { count })).join(t('workflows:listSeparator'))
}

/** Does the list carry the runs itself? A server from before 2.0 does not. */
export const listHasRuns = (workflows) => workflows.length > 0 && workflows.every(w => Array.isArray(w.recentRuns))

/** The summary from what the list carries: the last runs, the newest first, and their average as the server worked it out. */
export function summaryFromList(workflow) {
  const runs = [...workflow.recentRuns].reverse()

  return { runs, scheduled: [], averageMs: workflow.averageDurationMs ?? null, averagedOver: runs.filter(r => r.durationMs != null && r.status >= 2).length }
}

/** When a workflow runs next, from what the list carries. */
export function nextRunFromList(workflow) {
  if (workflow.nextRunAt) return { at: parseApiInstant(workflow.nextRunAt) }
  if (!workflow.cronExpression) return { text: t('workflows:nextRun.manual') }
  if (!workflow.isActive) return { text: t('workflows:nextRun.paused') }

  return { text: '–' }
}

/**
 * When a workflow runs next.
 *
 * @param {object} workflow
 * @param {object[]|undefined} scheduled Runs already triggered for later, when known.
 * @param {{byId: Map<string, object>, complete: boolean}|null} upcoming What the API projects from
 *   the schedules; null when it is not known.
 * @returns {{at: Date}|{text: string}}
 */
export function nextRun(workflow, scheduled, upcoming) {
  const entry = workflow.cronExpression && workflow.isActive ? upcoming?.byId.get(workflow.id) : null

  const times = (scheduled ?? []).map(run => parseApiInstant(run.scheduledAt))

  if (entry?.scheduledAt) times.push(parseApiInstant(entry.scheduledAt))
  if (times.length > 0) return { at: new Date(Math.min(...times)) }

  if (!workflow.cronExpression) return { text: t('workflows:nextRun.manual') }
  if (!workflow.isActive) return { text: t('workflows:nextRun.paused') }
  if (entry) return { text: t('workflows:nextRun.invalidSchedule') }

  return { text: upcoming?.complete ? t('workflows:nextRun.notWithin', { count: UPCOMING_HOURS / 24 }) : '–' }
}

/**
 * What the workflow list, detail and run pages work out from runs and step runs. No React in here.
 */

import { parseApiInstant } from '../../utils/dateUtils'

/** Run statuses (WorkflowStatus) by the tone their badge and bar are drawn in. */
export const RUN_TONE = { 0: 'idle', 1: 'run', 2: 'good', 3: 'bad', 4: 'idle', 5: 'warn' }

/** Step colours of the run page (stepStatusColors and "waiting") by tone. */
export const STEP_TONE = { pending: 'idle', running: 'run', completed: 'good', failed: 'bad', skipped: 'idle', cancelled: 'idle', delayed: 'warn', waiting: 'warn' }

const FINISHED = new Set([2, 3, 4, 5])

/**
 * How many of the runs that ended completed. Runs still pending or running are left out.
 *
 * @param {object[]} runs
 * @returns {{rate: number|null, completed: number, finished: number}}
 */
export function successOf(runs) {
  const finished = (runs ?? []).filter(run => FINISHED.has(run.status))
  const completed = finished.filter(run => run.status === 2).length

  return { rate: finished.length > 0 ? completed / finished.length : null, completed, finished: finished.length }
}

/** good, warn or bad for a success rate between 0 and 1; idle when there is none. */
export const rateTone = (rate) => rate == null ? 'idle' : rate >= 0.95 ? 'good' : rate >= 0.8 ? 'warn' : 'bad'

/**
 * The step that took longest in a run, and its share of the run's time.
 *
 * @param {object|null} run A run detail with its step runs.
 * @returns {{stepName: string, durationMs: number, share: number|null}|null}
 */
export function slowestStep(run) {
  const timed = (run?.stepRuns ?? []).filter(step => step.durationMs > 0)

  if (timed.length === 0) return null

  const slowest = timed.reduce((a, b) => b.durationMs > a.durationMs ? b : a)

  return {
    stepName: slowest.stepName,
    durationMs: slowest.durationMs,
    share: run.durationMs > 0 ? Math.min(1, slowest.durationMs / run.durationMs) : null,
  }
}

/** The jobs the steps of a workflow run, each once, with how many steps use it. */
export function jobsOfSteps(steps) {
  const jobs = new Map()

  for (const step of steps ?? []) {
    if (!step.jobId) continue

    const job = jobs.get(step.jobId) ?? { jobId: step.jobId, name: step.jobDisplayName || step.jobNameInWorker || step.jobId, worker: step.workerId, steps: 0 }

    job.steps++
    jobs.set(step.jobId, job)
  }

  return [...jobs.values()].sort((a, b) => b.steps - a.steps || String(a.name).localeCompare(String(b.name)))
}

/** How many step runs have ended, out of all of them. */
export function stepProgress(stepRuns) {
  const list = stepRuns ?? []

  return { done: list.filter(step => FINISHED.has(step.status)).length, total: list.length }
}

/** The newest run that has started, from a summary whose runs are the oldest first. */
export const newestRun = (summary) => summary?.runs?.length ? summary.runs[summary.runs.length - 1] : null

/** Milliseconds of an API instant, or null. */
export const millis = (value) => parseApiInstant(value)?.getTime() ?? null

/** What a workflow in the list is: idle (paused), failing (its last run failed) or active. */
export function workflowState(workflow, lastRun) {
  if (!workflow.isActive) return 'inactive'
  if (lastRun && (lastRun.status === 3 || lastRun.status === 5)) return 'failing'

  return 'active'
}

/** The earlier versions of a workflow as stored: objects, or JSON text from an older server. */
export const parseVersions = (versions) => (versions ?? []).map((value, index) => {
  try {
    return { index, version: typeof value === 'string' ? JSON.parse(value) : value }
  } catch (err) {
    console.error(`Failed to parse version ${index + 1}:`, err)
    return { index, version: null }
  }
})

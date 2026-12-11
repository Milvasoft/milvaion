/**
 * Routing rules of the workflow workspace, kept free of React so they can be tested.
 *
 * The workspace answers to the same addresses as the classic pages, so links and bookmarks
 * keep working whichever view a user picked:
 *   /workflows/:id            the canvas (edit mode)
 *   /workflows/:id/builder    the canvas (edit mode)
 *   /workflows/:id?mode=runs  runs mode; opens the newest run
 *   /workflows/:id/runs/:run  runs mode on that run
 */

/** The tabs of the dock under the canvas, in order: the last run first, as the canvas is edited after it. */
export const DOCK_TABS = ['lastRun', 'logs', 'problems', 'runs', 'triggers', 'versions']

/** The dock tab a classic link asks for (?tab=…); the detail page's other tabs open the last run. */
export function pickDockTab(tab) {
  return DOCK_TABS.includes(tab) ? tab : 'lastRun'
}

/** The run the "last run" tab shows: the newest that has started; one only scheduled has nothing to show yet. */
export function lastStartedRun(runs) {
  return (runs ?? []).find(run => run.startTime) ?? null
}

export function isRunsMode({ runId, mode }) {
  return !!runId || mode === 'runs'
}

export function workspacePaths(id) {
  return {
    edit: `/workflows/${id}/builder`,
    runs: `/workflows/${id}?mode=runs`,
    run: (runId) => `/workflows/${id}/runs/${runId}`,
  }
}

/** True when the page should be the classic one: the user's choice, or ?view=classic once. */
export function wantsClassic(viewMode, viewParam) {
  return viewMode === 'classic' || viewParam === 'classic'
}

const LEVEL_RANK = { trace: 0, verbose: 0, debug: 1, information: 2, info: 2, warning: 3, warn: 3, error: 4, critical: 5, fatal: 5 }

/** How severe a log level is, so "warnings and up" can be picked; an unknown level counts as information. */
export function logLevelRank(level) {
  return LEVEL_RANK[String(level ?? '').toLowerCase()] ?? 2
}

/** The logs of each step of a run on one time line, oldest first, each line carrying its step. */
/**
 * The engine's own lines for a run, one per thing that happened to a step: it started, finished (and by which port),
 * failed, was skipped or cancelled. Steps that run no job (a condition, a file read) have no other lines, so without
 * these a run made of them shows no logs at all. `label(key, values)` words a line.
 */
export function stepEventLines(stepRuns, label) {
  const lines = []

  for (const step of stepRuns ?? []) {
    const base = { stepId: step.workflowStepId, stepName: step.stepName ?? '', engine: true }

    if (step.startTime) lines.push({ ...base, timestamp: step.startTime, level: 'Information', message: label('started') })

    const end = step.endTime ?? step.startTime

    if (step.status === 2) lines.push({ ...base, timestamp: end, level: 'Information', message: step.port && step.port !== 'success' ? label('completedPort', { port: step.port }) : label('completed') })
    else if (step.status === 3) lines.push({ ...base, timestamp: end, level: 'Error', message: step.error || label('failed') })
    else if (step.status === 4) lines.push({ ...base, timestamp: end, level: 'Warning', message: step.error || label('skipped') })
    else if (step.status === 5) lines.push({ ...base, timestamp: end, level: 'Warning', message: step.error || label('cancelled') })
  }

  return lines.filter(line => line.timestamp)
}

export function mergeStepLogs(perStep) {
  return (perStep ?? [])
    .flatMap(step => (step.logs ?? []).map(line => ({ ...line, stepId: step.stepId ?? line.stepId, stepName: step.stepName ?? line.stepName })))
    .sort((a, b) => String(a.timestamp ?? '').localeCompare(String(b.timestamp ?? '')))
}

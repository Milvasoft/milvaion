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
export function mergeStepLogs(perStep) {
  return (perStep ?? [])
    .flatMap(step => (step.logs ?? []).map(line => ({ ...line, stepId: step.stepId, stepName: step.stepName })))
    .sort((a, b) => String(a.timestamp ?? '').localeCompare(String(b.timestamp ?? '')))
}

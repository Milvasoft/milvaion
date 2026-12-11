/**
 * How the workspace's step palette talks to the builder on its canvas.
 *
 * A palette item is dragged with the node type's id under NODE_DRAG_TYPE and dropped on the canvas,
 * which adds the step there. A click on an item fires ADD_STEP_EVENT on window with `{ typeId }`,
 * which the embedded builder answers by adding the step in the middle of the view.
 */
export const NODE_DRAG_TYPE = 'application/x-milvaion-node'

export const ADD_STEP_EVENT = 'milvaion:workspace-add-step'

/**
 * Fired by the workspace's problems tab with `{ stepId, inSettings }`: the embedded builder selects that
 * step (and brings it into view), or opens the settings for a problem there.
 */
export const SHOW_PROBLEM_EVENT = 'milvaion:workspace-show-problem'

/**
 * Fired by the workspace when the user opens the dock (a tab, its toggle, or dragging it up). The dock and the
 * step panel or the settings share the height, and the last one asked for wins: the builder closes its panel.
 */
export const DOCK_CLAIM_EVENT = 'milvaion:workspace-dock-claim'

/** Fired by the builder with `{ runId }` when it starts a test run: the workspace reloads its runs and shows the run. */
export const RUN_STARTED_EVENT = 'milvaion:workspace-run-started'

/** Fired by the builder's add-step panel: the workspace opens its triggers tab with a new trigger's form. */
export const ADD_TRIGGER_EVENT = 'milvaion:workspace-add-trigger'

/**
 * How workflows open: in the workspace (one canvas for editing, runs and versions) or in the
 * classic pages (detail, builder and run detail apart).
 *
 * The choice is one of the user's preferences (services/preferenceStore), kept in the API under
 * WORKFLOW_VIEW_MODE_KEY. Nothing saved means the workspace. Pages use hooks/useWorkflowViewMode.
 */
export const WORKFLOW_VIEW_MODES = {
  WORKSPACE: 'workspace',
  CLASSIC: 'classic',
}

export const DEFAULT_WORKFLOW_VIEW_MODE = WORKFLOW_VIEW_MODES.WORKSPACE

/** The preference key of the choice. */
export const WORKFLOW_VIEW_MODE_KEY = 'workflowView'

/** A saved value, or the default when it is missing or not one of the modes. */
export function parseViewMode(value) {
  return Object.values(WORKFLOW_VIEW_MODES).includes(value) ? value : DEFAULT_WORKFLOW_VIEW_MODE
}

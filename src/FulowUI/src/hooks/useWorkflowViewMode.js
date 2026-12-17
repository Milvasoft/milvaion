import { useCallback } from 'react'
import { getPreference } from '../services/preferenceStore'
import { DEFAULT_WORKFLOW_VIEW_MODE, parseViewMode, WORKFLOW_VIEW_MODE_KEY } from '../utils/workflowViewMode'
import usePreference from './usePreference'

/** The signed-in user's choice right now, for code outside React. */
export function currentWorkflowViewMode() {
  return parseViewMode(getPreference(WORKFLOW_VIEW_MODE_KEY, DEFAULT_WORKFLOW_VIEW_MODE))
}

/** The signed-in user's workflow view (workspace or classic) and a setter; kept in the user's preferences. */
export function useWorkflowViewMode() {
  const [stored, setStored] = usePreference(WORKFLOW_VIEW_MODE_KEY, DEFAULT_WORKFLOW_VIEW_MODE)

  const set = useCallback((next) => {
    const value = parseViewMode(next)
    // The default is not stored, so a later change of default reaches users who never chose.
    setStored(value === DEFAULT_WORKFLOW_VIEW_MODE ? null : value)
  }, [setStored])

  return [parseViewMode(stored), set]
}

export default useWorkflowViewMode

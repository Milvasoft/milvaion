import { useEffect, useState } from 'react'
import workflowService from '../../services/workflowService'

/**
 * Workflows that another one names: the one a SubWorkflow step runs, the parent of a run. Each
 * is asked for once per page; a workflow that cannot be read is null.
 */

const details = new Map()

export function loadWorkflow(id) {
  if (!id) return Promise.resolve(null)

  if (!details.has(id)) {
    details.set(id, workflowService.getById(id)
      .then(r => r?.data ?? null)
      .catch(() => null))
  }

  return details.get(id)
}

/** Forget a workflow, after it was saved. */
export const forgetWorkflow = (id) => details.delete(id)

/** The detail of a workflow: undefined while it loads, null when it cannot be read. */
export function useWorkflow(id) {
  const [state, setState] = useState({ id: null, workflow: undefined })

  useEffect(() => {
    let active = true

    loadWorkflow(id).then(workflow => { if (active) setState({ id, workflow }) })

    return () => { active = false }
  }, [id])

  return state.id === id ? state.workflow : undefined
}

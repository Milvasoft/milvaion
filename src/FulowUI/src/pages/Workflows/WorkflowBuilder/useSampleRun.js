import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import workflowService from '../../../services/workflowService'

// Completed, Failed, Cancelled, PartiallyCompleted
const FINISHED = new Set([2, 3, 4, 5])

/** A step result as a value, the way expressions see it: JSON when it is JSON, otherwise text. */
export function parseResult(text) {
  if (text == null || text === '') return { present: false, value: null }

  try {
    return { present: true, value: JSON.parse(text) }
  } catch {
    return { present: true, value: text }
  }
}

/**
 * Step results of the workflow's last finished run. This is the only sample data the editor
 * has; a step that did not run in it has none.
 *
 * `state` is `idle` (a new workflow, or not asked for yet), `loading`, `none` (no finished
 * run), `error` or `ready`.
 */
export default function useSampleRun(workflowId, enabled) {
  const [sample, setSample] = useState({ workflowId: null, state: 'idle', run: null })
  const requestRef = useRef(0)

  const reload = useCallback(async () => {
    if (!workflowId) return

    const request = ++requestRef.current

    setSample(prev => ({ workflowId, state: 'loading', run: prev.workflowId === workflowId ? prev.run : null }))

    let next

    try {
      const runs = (await workflowService.getRuns(workflowId, { pageNumber: 1, rowCount: 20 }))?.data ?? []
      const last = runs.find(r => FINISHED.has(r.status))
      const run = last ? (await workflowService.getRunDetail(last.id))?.data ?? null : null

      next = { workflowId, state: run ? 'ready' : 'none', run }
    } catch (err) {
      console.error('Failed to load sample data:', err)
      next = { workflowId, state: 'error', run: null }
    }

    if (request === requestRef.current) setSample(next)
  }, [workflowId])

  const isCurrent = sample.workflowId === workflowId

  useEffect(() => {
    if (enabled && workflowId && !isCurrent) reload()
  }, [enabled, workflowId, isCurrent, reload])

  const run = isCurrent ? sample.run : null

  const results = useMemo(() => {
    const map = new Map()

    for (const stepRun of run?.stepRuns ?? [])
      if (stepRun.workflowStepId) map.set(stepRun.workflowStepId, stepRun)

    return map
  }, [run])

  return { state: isCurrent && workflowId ? sample.state : 'idle', run, results, reload }
}

import { useCallback, useEffect, useRef, useState } from 'react'
import jobService from '../../services/jobService'
import workflowService from '../../services/workflowService'
import { RECENT_RUNS, UPCOMING_HOURS, UPCOMING_LIMIT, summarizeRuns } from './workflowListStats'

const PARALLEL = 4

/**
 * Recent runs and next runs of the workflows in a list. The API has no list of both, so the runs
 * are read per workflow, a few at a time and after the list itself is on screen.
 *
 * @param {object[]} workflows Workflows on screen.
 * @returns {{stats: Map<string, object>, upcoming: object|null, refresh: (id: string) => void}}
 */
export default function useWorkflowListStats(workflows, enabled = true) {
  const [stats, setStats] = useState(new Map())
  const [upcoming, setUpcoming] = useState(null)
  const requested = useRef(new Set())
  const queue = useRef([])
  const active = useRef(0)
  const alive = useRef(true)

  const pump = useCallback(() => {
    while (alive.current && active.current < PARALLEL && queue.current.length > 0) {
      const id = queue.current.shift()

      active.current++

      // A few more than are shown, because runs triggered for later are among the newest.
      workflowService.getRuns(id, { rowCount: RECENT_RUNS + 10 })
        .then(response => summarizeRuns(response?.data?.data || response?.data || []))
        // Without its runs the row just says less.
        .catch(() => null)
        .then(summary => {
          active.current--

          if (!alive.current) return

          setStats(prev => new Map(prev).set(id, summary))
          pump()
        })
    }
  }, [])

  const refresh = useCallback((id) => {
    queue.current.push(id)
    pump()
  }, [pump])

  useEffect(() => {
    alive.current = true

    return () => { alive.current = false }
  }, [])

  useEffect(() => {
    if (!enabled) return

    for (const { id } of workflows) {
      if (requested.current.has(id)) continue

      requested.current.add(id)
      queue.current.push(id)
    }

    pump()
  }, [workflows, pump, enabled])

  useEffect(() => {
    if (!enabled) return

    let current = true

    jobService.getUpcoming({ kind: 1, withinHours: UPCOMING_HOURS, limit: UPCOMING_LIMIT })
      .then(response => {
        const list = response?.data

        if (current && list) setUpcoming({ byId: new Map((list.items ?? []).map(item => [item.id, item])), complete: !list.hasMore })
      })
      .catch(() => {})

    return () => { current = false }
  }, [enabled])

  return { stats, upcoming, refresh }
}

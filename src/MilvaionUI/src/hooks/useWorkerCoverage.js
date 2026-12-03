import { useEffect, useState } from 'react'
import workerService from '../services/workerService'
import { unservedMap } from '../utils/workerCoverage'
import { userCan } from '../utils/permissions'

/**
 * The worker ids no worker of the current project serves, as a map (see utils/workerCoverage).
 * Empty while loading, or when the user may see neither jobs nor workers.
 */
export function useWorkerCoverage(refreshKey) {
  const [map, setMap] = useState(() => new Map())

  useEffect(() => {
    if (!userCan('ScheduledJobManagement.List') && !userCan('WorkerManagement.List')) return undefined

    let cancelled = false

    workerService.getCoverage()
      .then(response => { if (!cancelled) setMap(unservedMap(response?.data)) })
      .catch(() => { if (!cancelled) setMap(new Map()) })

    return () => { cancelled = true }
  }, [refreshKey])

  return map
}

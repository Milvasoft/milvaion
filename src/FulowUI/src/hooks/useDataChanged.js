import { useEffect, useLayoutEffect, useRef } from 'react'
import { onDataChange } from '../utils/dataChanges'

/**
 * Reads the page's data again when the assistant changed something. `reload` must be silent: no spinner, no scroll to
 * the top, and nothing of what the user is typing replaced.
 */
export default function useDataChanged(reload) {
  const latest = useRef(reload)

  useLayoutEffect(() => { latest.current = reload })

  useEffect(() => onDataChange(() => latest.current()), [])
}

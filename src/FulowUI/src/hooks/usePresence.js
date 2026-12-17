import { useEffect, useRef, useState } from 'react'

/**
 * Keeps something on screen for `ms` after it goes away, so it can animate out. Returns what to show and
 * whether it is leaving; while leaving, what is shown is the last value it had. With `enabled` false it
 * goes at once.
 */
export default function usePresence(value, ms, enabled = true) {
  const [last, setLast] = useState(value || null)
  const [gone, setGone] = useState(!value)
  const present = !!value

  if (value && value !== last) setLast(value)
  if (present && gone) setGone(false)

  const timer = useRef(null)

  useEffect(() => {
    if (present) return undefined
    timer.current = setTimeout(() => setGone(true), enabled ? ms : 0)
    return () => clearTimeout(timer.current)
  }, [present, ms, enabled])

  if (value) return [value, false]
  if (gone || !enabled) return [null, false]
  return [last, true]
}

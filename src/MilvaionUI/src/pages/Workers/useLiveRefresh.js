import { useEffect, useState } from 'react'
import { REFRESH_SECONDS } from './workerHealth'

const isHidden = () => typeof document !== 'undefined' && document.visibilityState === 'hidden'

/**
 * Calls load every few seconds while the page is visible and auto-refresh is on.
 * Stops while the tab is hidden and loads again as soon as it becomes visible.
 * The first load is the caller's.
 */
export function useLiveRefresh(load, enabled, seconds = REFRESH_SECONDS) {
  useEffect(() => {
    if (!enabled) return undefined

    let timer = null
    const start = () => {
      if (!timer) timer = setInterval(load, seconds * 1000)
    }
    const stop = () => {
      clearInterval(timer)
      timer = null
    }
    const onVisibility = () => {
      if (isHidden()) {
        stop()
      } else {
        load()
        start()
      }
    }

    if (!isHidden()) start()
    document.addEventListener('visibilitychange', onVisibility)

    return () => {
      stop()
      document.removeEventListener('visibilitychange', onVisibility)
    }
  }, [load, enabled, seconds])
}

/** The current time, ticking every second while the page is visible. Only for "N seconds ago" texts. */
export function useClock() {
  const [now, setNow] = useState(() => new Date())

  useEffect(() => {
    const timer = setInterval(() => {
      if (!isHidden()) setNow(new Date())
    }, 1000)

    return () => clearInterval(timer)
  }, [])

  return now
}

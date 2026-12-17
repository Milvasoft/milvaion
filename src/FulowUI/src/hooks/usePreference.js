import { useCallback, useEffect, useSyncExternalStore } from 'react'
import { getPreference, loadPreferences, preferencesSnapshot, setPreference, subscribePreferences } from '../services/preferenceStore'

/**
 * One preference of the signed-in user and a setter. Renders at once from the cache and updates when the
 * API answers or another tab changes it.
 */
export function usePreference(key, fallback) {
  const all = useSyncExternalStore(subscribePreferences, preferencesSnapshot)

  useEffect(() => {
    loadPreferences()
  }, [])

  const value = all[key] === undefined ? fallback : all[key]
  const set = useCallback((next) => setPreference(key, next), [key])

  return [value, set]
}

export { getPreference }

export default usePreference

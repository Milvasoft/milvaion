import api from './api'
import authService from './authService'

/**
 * The signed-in user's panel preferences, kept in the API (Users.Preferences, a JSON object) and cached here.
 *
 * Reads never wait for the network: the last known preferences come from memory, or from localStorage on a
 * fresh page, and the API is asked once per page load (and again when the user changes) to catch changes
 * made in another browser. A change is applied at once, saved to localStorage, and sent as a PATCH holding
 * only the keys that changed; changes made within a short moment go out together.
 */

const CACHE_PREFIX = 'milvaion.preferences.'
const FLUSH_DELAY_MS = 300

/**
 * Older builds kept these in their own localStorage keys; a non-default choice is moved to the API once.
 */
const LEGACY_KEYS = {
  workflowView: { key: (userId) => `milvaion.workflowViewMode.${userId}`, keep: (value) => value === 'classic', remove: true },
  // The theme key stays: it is also the device's theme before anyone signs in.
  theme: { key: () => 'milvaion-theme', keep: (value) => value === 'light' || value === 'dark', remove: false },
}

let userId = null
let prefs = {}
let loaded = false
let loading = null
let pending = {}
let flushTimer = null
const listeners = new Set()

function storage() {
  try {
    return window.localStorage
  } catch {
    return null
  }
}

function readCache(id) {
  try {
    const parsed = JSON.parse(storage()?.getItem(CACHE_PREFIX + id) ?? 'null')
    return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : {}
  } catch {
    return {}
  }
}

function writeCache() {
  try {
    storage()?.setItem(CACHE_PREFIX + userId, JSON.stringify(prefs))
  } catch {
    // Kept in memory for this page.
  }
}

function emit() {
  listeners.forEach((listener) => listener())
}

/** Switches the store to the signed-in user, reading that user's cached preferences. */
function ensureUser() {
  const id = authService.getCurrentUser()?.id ?? null

  if (id === userId) return

  userId = id
  prefs = id == null ? {} : readCache(id)
  loaded = false
  loading = null
  pending = {}
  clearTimeout(flushTimer)
}

function legacyChanges(server) {
  const changes = {}

  for (const [key, legacy] of Object.entries(LEGACY_KEYS)) {
    if (server[key] !== undefined) continue

    try {
      const value = storage()?.getItem(legacy.key(userId))
      if (legacy.keep(value)) changes[key] = value
    } catch {
      // Nothing to move.
    }
  }

  return changes
}

/** Fetches the preferences from the API once per user; later calls share the same request. */
export function loadPreferences() {
  ensureUser()

  if (userId == null || loaded) return Promise.resolve(prefs)
  if (loading) return loading

  const forUser = userId

  loading = api.get('/account/preferences')
    .then((response) => {
      if (forUser !== userId) return prefs

      const server = response?.data ?? {}
      // Changes not sent yet win over what the API had.
      prefs = { ...server, ...pending }
      loaded = true
      writeCache()
      emit()

      const moved = legacyChanges(server)
      Object.entries(moved).forEach(([key, value]) => setPreference(key, value))
      Object.values(LEGACY_KEYS).filter((legacy) => legacy.remove).forEach((legacy) => {
        try { storage()?.removeItem(legacy.key(forUser)) } catch { /* ignore */ }
      })

      return prefs
    })
    .catch(() => {
      // Offline or an older API: keep the cached values and try again on the next page load.
      loading = null
      return prefs
    })

  return loading
}

/** A preference right now, or the fallback when it was never set. */
export function getPreference(key, fallback) {
  ensureUser()
  return prefs[key] === undefined ? fallback : prefs[key]
}

function flush() {
  const changes = pending
  pending = {}

  if (!Object.keys(changes).length || userId == null) return Promise.resolve()

  return api.patch('/account/preferences', { changes }).catch(() => {
    // Not saved: the value stays for this browser, and is sent again with the next change.
    pending = { ...changes, ...pending }
  })
}

/** Changes a preference; null or undefined removes it, so the panel default applies again. */
export function setPreference(key, value) {
  ensureUser()

  const next = { ...prefs }
  if (value == null) delete next[key]
  else next[key] = value

  prefs = next
  pending = { ...pending, [key]: value ?? null }
  writeCache()
  emit()

  clearTimeout(flushTimer)
  flushTimer = setTimeout(flush, FLUSH_DELAY_MS)
}

/** For useSyncExternalStore. */
export function subscribePreferences(listener) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** For useSyncExternalStore: changes whenever any preference changes. */
export function preferencesSnapshot() {
  ensureUser()
  return prefs
}

if (typeof window !== 'undefined') {
  // Another tab changed a preference.
  window.addEventListener('storage', (event) => {
    if (userId == null || event.key !== CACHE_PREFIX + userId) return
    prefs = readCache(userId)
    emit()
  })

  // Send what is waiting before the page goes away.
  window.addEventListener('pagehide', () => {
    if (Object.keys(pending).length) {
      clearTimeout(flushTimer)
      flush()
    }
  })
}

/** Test hook: forget everything held in memory. */
export function resetPreferenceStore() {
  userId = null
  prefs = {}
  loaded = false
  loading = null
  pending = {}
  clearTimeout(flushTimer)
  listeners.clear()
}

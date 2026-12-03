/**
 * The project the dashboard works in. Kept outside React so the API client, the SignalR
 * connection and the permission checks read the same value.
 *
 * The slug is remembered per browser. Every API request names it in the X-Milvaion-Project
 * header while projects are on; the server checks the caller may work there.
 */

const STORAGE_KEY = 'milvaion.project'
export const PROJECT_HEADER = 'X-Milvaion-Project'

let state = {
  loaded: false,
  enabled: false,
  source: 0,
  isSuperAdmin: false,
  projects: [],
  current: null,
}

const listeners = new Set()

function readStoredSlug() {
  try {
    return globalThis.localStorage?.getItem(STORAGE_KEY) || null
  } catch {
    return null
  }
}

function writeStoredSlug(slug) {
  try {
    if (slug) globalThis.localStorage?.setItem(STORAGE_KEY, slug)
    else globalThis.localStorage?.removeItem(STORAGE_KEY)
  } catch {
    // Private windows may refuse storage; the choice then lasts until the page is reloaded.
  }
}

function emit() {
  listeners.forEach(listener => listener(state))
}

export function getProjectState() {
  return state
}

export function subscribeProjects(listener) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/**
 * The slug requests should name: the chosen project once loaded, the remembered one before.
 * Null while projects are off, so requests run in the Default project as before.
 */
export function currentProjectSlug() {
  if (state.loaded) return state.enabled ? state.current?.slug ?? null : null

  return readStoredSlug()
}

/**
 * Applies the answer of GET /projects/mine. The remembered project is kept when the caller can
 * still work in it; otherwise the first one (Default) is chosen.
 */
export function applyMyProjects(mine) {
  const projects = mine?.projects ?? []
  const enabled = !!mine?.enabled
  const wanted = readStoredSlug()

  const current = projects.find(p => p.slug === wanted)
    ?? projects.find(p => p.slug === mine?.currentSlug)
    ?? projects[0]
    ?? null

  state = { loaded: true, enabled, source: mine?.source ?? 0, isSuperAdmin: !!mine?.isSuperAdmin, projects, current }

  writeStoredSlug(enabled ? current?.slug : null)
  emit()

  return state
}

/** Chooses another project. Returns false when the caller cannot work in it. */
export function selectProject(slug) {
  const next = state.projects.find(p => p.slug === slug)

  if (!next) return false

  state = { ...state, current: next }
  writeStoredSlug(next.slug)
  emit()

  return true
}

/** Forgets everything, at sign-out. */
export function resetProjects() {
  state = { loaded: false, enabled: false, source: 0, isSuperAdmin: false, projects: [], current: null }
  writeStoredSlug(null)
  emit()
}

/**
 * The permissions of the signed-in user in the current project, or null when the server has
 * not said (projects not loaded yet): the token's permissions apply then.
 */
export function currentProjectPermissions() {
  if (!state.loaded || !state.current) return null

  return new Set(state.current.permissions ?? [])
}

/** True when the switcher is worth showing: projects are on and there is somewhere else to go. */
export function shouldShowSwitcher(s = state) {
  return s.loaded && s.enabled && s.projects.length > 1
}

/**
 * Where to land after switching: the list of the section the user was in. A detail page
 * (a job, a run) belongs to the project that was left.
 */
export function landingPathAfterSwitch(pathname) {
  const segments = (pathname || '/').split('/').filter(Boolean)

  if (segments.length === 0) return '/dashboard'
  if (segments[0] === 'settings') return segments.length > 1 ? `/settings/${segments[1]}` : '/settings'

  return `/${segments[0]}`
}

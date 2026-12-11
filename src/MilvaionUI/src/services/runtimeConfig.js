/**
 * Settings the dashboard reads at run time from config.js (window.__MILVAION_CONFIG__), written either by the API
 * when it serves the dashboard or by the milvaion-ui container when the dashboard is hosted on its own.
 *
 * - basePath: the prefix the dashboard is served under ("" for the root).
 * - apiUrl: where the API is, when it is not under the dashboard's own address: an absolute address with the API's
 *   own prefix, e.g. "https://api.example.com" or "https://example.com/milvaion-api". Empty when the API answers on
 *   the dashboard's address, either because it serves the dashboard or because the dashboard's proxy forwards to it.
 */

const config = () => (typeof window !== 'undefined' ? window.__MILVAION_CONFIG__ : undefined) ?? {}

const trimSlash = value => (value ?? '').replace(/\/+$/, '')

/** The prefix the dashboard is served under, without a trailing slash. */
export function basePath() {
  return trimSlash(config().basePath ?? import.meta.env.VITE_BASE_PATH ?? '')
}

/** The configured address of the API, without a trailing slash, or "" when it is the dashboard's own. */
export function configuredApiUrl() {
  const value = trimSlash(config().apiUrl || import.meta.env.VITE_API_URL || '')

  return /^https?:\/\//i.test(value) ? value : ''
}

/** The root the API's routes hang off: the configured API address, or the dashboard's own origin and prefix. */
export function apiRoot() {
  return configuredApiUrl() || `${window.location.origin}${basePath()}`
}

/**
 * Where the API can be reached from outside, for addresses shown to people. Like apiRoot, except that the Vite dev server
 * forwards to the API without being it: a webhook address on the dev server would not work, so it is the API's own.
 */
export function publicApiRoot() {
  const devTarget = trimSlash(import.meta.env.DEV ? import.meta.env.VITE_DEV_API_TARGET || '' : '')

  const configured = configuredApiUrl()
  // The dev server set as the API (so that calls go through its proxy) is not where the API is reached from outside.
  const isPage = configured && new URL(configured).origin === window.location.origin

  if (/^https?:\/\//i.test(devTarget) && (!configured || isPage)) return `${devTarget}${basePath()}`

  return configured || `${window.location.origin}${basePath()}`
}

/**
 * The public address of a path the API answers, such as a webhook (/hooks/...). An absolute address is kept. A path
 * that already starts with the API's prefix is not prefixed twice.
 */
export function apiPublicUrl(path, root = publicApiRoot()) {
  if (!path) return ''
  if (/^https?:\/\//i.test(path)) return path

  const relative = path.startsWith('/') ? path : `/${path}`
  const url = new URL(root)
  const prefix = trimSlash(url.pathname)

  return `${url.origin}${prefix && (relative === prefix || relative.startsWith(`${prefix}/`)) ? '' : prefix}${relative}`
}

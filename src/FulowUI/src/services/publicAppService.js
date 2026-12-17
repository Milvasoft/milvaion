/**
 * Calls of a published app (/a/{token}). The app's token goes in a header, so it is not written to logs with the
 * path. A signed-in user's token goes along when there is one: apps open only to users read it.
 */

import { apiLanguage } from '../i18n'
import { apiRoot } from './runtimeConfig'
import authService from './authService'

export const APP_TOKEN_HEADER = 'X-Fulow-App'

const apiBase = () => (import.meta.env.VITE_API_BASE_URL || `${apiRoot()}/api/v1`).replace(/\/+$/, '')

/** Answers `{ status, ok, data }`; status 0 when the API could not be reached. */
async function post(token, path, body, signal) {
  const headers = { 'Content-Type': 'application/json', 'Accept-Language': apiLanguage(), [APP_TOKEN_HEADER]: token }
  const access = authService.getAccessToken?.()

  if (access) headers.Authorization = `Bearer ${access}`

  try {
    const response = await fetch(`${apiBase()}/public/apps${path}`, { method: 'POST', headers, body: JSON.stringify(body ?? {}), signal })
    let data = null

    try {
      data = await response.json()
    } catch {
      // No body, or not JSON.
    }

    return { status: response.status, ok: response.ok, data }
  } catch (error) {
    if (error?.name === 'AbortError') throw error

    return { status: 0, ok: false, data: null }
  }
}

/** The client of an app page for a token: the same calls as the designer's preview. */
export const publicAppClient = (token) => ({
  describe: (signal) => post(token, '/describe', {}, signal),
  run: (componentId, input, action) => post(token, '/run', { componentId, input, ...(action ? { action } : {}) }),
  result: (runId, componentId, action) => post(token, `/run/${runId}`, { componentId, ...(action ? { action } : {}) }),
  data: (componentId) => post(token, '/data', { componentId }),
})

export default publicAppClient

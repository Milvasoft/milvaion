/**
 * Calls of the public form and chat pages. They are anonymous: plain fetch, no sign-in header and no project; the
 * page's token goes in a header, so it is not written to logs with the path.
 */

import { apiLanguage } from '../i18n'
import { apiRoot } from './runtimeConfig'
import { pagesEndpoint } from '../pages/PublicPages/publicPage'

export const PAGE_TOKEN_HEADER = 'X-Milvaion-Page'

const apiBase = () => import.meta.env.VITE_API_BASE_URL || `${apiRoot()}/api/v1`

/** Answers `{ status, ok, data }`; status 0 when the API could not be reached. */
async function post(token, path, body, signal) {
  try {
    const response = await fetch(pagesEndpoint(apiBase(), path), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'Accept-Language': apiLanguage(), [PAGE_TOKEN_HEADER]: token },
      body: JSON.stringify(body ?? {}),
      signal,
    })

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

const wait = (ms, signal) => new Promise((resolve, reject) => {
  const timer = setTimeout(resolve, ms)

  signal?.addEventListener('abort', () => {
    clearTimeout(timer)
    reject(new DOMException('Aborted', 'AbortError'))
  }, { once: true })
})

/** Longest a chat message waits for its reply, in all, before it is given up. */
const CHAT_GIVE_UP_MS = 10 * 60 * 1000

const publicPageService = {
  /** What the page shows: `{ kind, title, description, submitLabel, successMessage, welcome, placeholder, schema }`. */
  describe: (token, signal) => post(token, '/describe', {}, signal),

  /**
   * Sends the answers of a form; they are the input of a new run. A form that shows its result waits for it: the API
   * answers 202 while the run is not done, and the result is asked for again.
   * @returns {{ status, ok, data }} with data `{ ok, message, runId, status, result, error }`.
   */
  submitForm: async (token, answers, signal) => {
    let result = await post(token, '/form', answers, signal)
    const until = Date.now() + CHAT_GIVE_UP_MS

    while (result.status === 202 && result.data?.runId && Date.now() < until) {
      await wait(1000, signal)
      result = await post(token, `/form/${encodeURIComponent(result.data.runId)}`, {}, signal)
    }

    return result
  },

  /**
   * Uploads the file of a form's file field. Answers `{ status, ok, data }` with data `{ ref, name, size }`; the ref is
   * the field's answer.
   */
  uploadFile: async (token, field, file, signal) => {
    const body = new FormData()

    body.append('field', field)
    body.append('file', file)

    try {
      const response = await fetch(pagesEndpoint(apiBase(), '/upload'), {
        method: 'POST',
        headers: { 'Accept-Language': apiLanguage(), [PAGE_TOKEN_HEADER]: token },
        body,
        signal,
      })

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
  },

  /**
   * Sends a chat message and waits for its reply. The API answers 202 while the run is not done; the reply is then
   * asked for again (the API itself waits a while on each call).
   * @returns {{ status, ok, data }} with data `{ runId, status, reply, error }` once the run ended.
   */
  chat: async (token, session, message, signal) => {
    let result = await post(token, '/chat', { session, message }, signal)
    const until = Date.now() + CHAT_GIVE_UP_MS

    while (result.status === 202 && result.data?.runId && Date.now() < until) {
      await wait(1000, signal)
      result = await post(token, `/chat/${encodeURIComponent(result.data.runId)}`, {}, signal)
    }

    return result
  },
}

export default publicPageService

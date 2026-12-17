import { useEffect, useState } from 'react'
import axios from 'axios'
import workflowService from '../../../services/workflowService'

const DEBOUNCE_MS = 400

// Set once the API has answered that it has no such endpoint. Asking again on every keystroke
// would only repeat the answer; a reload of the page asks again.
let endpointMissing = false

/**
 * What an expression evaluates to. The API evaluates it; there is no evaluator in the UI.
 *
 * `state` is `loading`, `value` (with `value` and `type`), `error` (the expression is wrong,
 * with `message`), `unavailable` (the API has no preview), `forbidden` or `failed`.
 *
 * A change within the debounce time sends nothing, and one after it cancels the request that is
 * still open, so an old answer never replaces a newer one.
 *
 * @param {string} template
 * @param {string|null} contextJson The data to evaluate against, as JSON text so that it compares by
 *   value. Null while it is still being loaded: nothing is sent before.
 */
export default function useExpressionPreview(template, contextJson) {
  const [preview, setPreview] = useState({ state: 'loading' })

  useEffect(() => {
    if (endpointMissing) {
      setPreview({ state: 'unavailable' })
      return
    }

    setPreview({ state: 'loading' })

    if (contextJson === null) return

    const controller = new AbortController()

    const request = async () => {
      let next

      try {
        const response = await workflowService.previewExpression(template, JSON.parse(contextJson), controller.signal)
        const data = response?.data

        // Anything but the documented answer, such as a page from a proxy, is not a preview.
        if (data === null || typeof data !== 'object') next = { state: 'failed' }
        else if (data.error) next = { state: 'error', message: data.error }
        else next = { state: 'value', value: data.value ?? null, type: data.type ?? 'null' }
      } catch (err) {
        if (axios.isCancel(err)) return

        const status = err.response?.status

        if (status === 404 || status === 405) {
          endpointMissing = true
          next = { state: 'unavailable' }
        } else if (status === 403) {
          next = { state: 'forbidden' }
        } else {
          console.error('Expression preview failed:', err)
          next = { state: 'failed' }
        }
      }

      if (!controller.signal.aborted) setPreview(next)
    }

    const timer = setTimeout(request, DEBOUNCE_MS)

    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [template, contextJson])

  return preview
}

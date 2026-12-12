import { useEffect, useState } from 'react'
import publicPageService from '../../services/publicPageService'
import { pageErrorMessage } from './publicPage'

/**
 * What a public page shows, read once: `{ page, error, loading }`. A page of another kind than the address says
 * (a chat token under /f/) is not found.
 */
export default function usePublicPage(token, kind) {
  const [state, setState] = useState({ page: null, error: '', loading: true })

  useEffect(() => {
    const controller = new AbortController()

    async function load() {
      try {
        const { ok, status, data } = await publicPageService.describe(token, controller.signal)

        if (!ok || !data) return setState({ page: null, error: pageErrorMessage(status, data), loading: false })
        if (data.kind !== kind) return setState({ page: null, error: pageErrorMessage(404), loading: false })

        setState({ page: data, error: '', loading: false })
      } catch (error) {
        if (error?.name !== 'AbortError') setState({ page: null, error: pageErrorMessage(0), loading: false })
      }
    }

    load()

    return () => controller.abort()
  }, [token, kind])

  // The tab shows the page's own title.
  useEffect(() => {
    if (state.page?.title) document.title = state.page.title
  }, [state.page])

  return state
}

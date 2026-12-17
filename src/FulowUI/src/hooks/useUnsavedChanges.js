import { useContext, useEffect, useRef } from 'react'
import { UNSAFE_NavigationContext } from 'react-router-dom'
import { setPopStateGuard } from '../utils/popStateGuard'

/**
 * Asks before the page is left while it has unsaved changes.
 *
 * Closing or reloading the tab shows the browser's own question. Links and `navigate` calls ask
 * through `confirmLeave`, and so do the browser's back and forward buttons.
 *
 * The router's own `useBlocker` needs a data router, which this application does not use, so
 * the two navigator methods are wrapped while there is something to lose.
 *
 * @param {boolean} isDirty
 * @param {() => Promise<boolean>} confirmLeave Resolves to true when the user wants to leave.
 */
export default function useUnsavedChanges(isDirty, confirmLeave) {
  const { navigator } = useContext(UNSAFE_NavigationContext)
  const confirmRef = useRef(confirmLeave)

  useEffect(() => {
    confirmRef.current = confirmLeave
  })

  useEffect(() => {
    if (!isDirty) return

    const { push, replace } = navigator
    const pageIndex = window.history.state?.idx ?? 0
    let restoring = false

    const onBeforeUnload = (event) => {
      event.preventDefault()
      event.returnValue = ''
    }

    // By the time popstate fires the address has already changed. The router must not see it,
    // so the entry is put back first and the move is repeated if the user confirms.
    const onPopState = async (event) => {
      event.stopImmediatePropagation()

      if (restoring) {
        restoring = false
        return
      }

      const delta = (window.history.state?.idx ?? 0) - pageIndex

      if (delta === 0) return

      restoring = true
      window.history.go(-delta)

      if (await confirmRef.current()) {
        release()
        window.history.go(delta)
      }
    }

    const releasePopState = setPopStateGuard(onPopState)

    const release = () => {
      navigator.push = push
      navigator.replace = replace
      window.removeEventListener('beforeunload', onBeforeUnload)
      releasePopState()
    }

    const guard = (original) => async (...args) => {
      // The session is already over when something leads to the login page; there is nothing
      // left to save with.
      const signedOut = String(args[0]?.pathname ?? args[0]).endsWith('/login')

      if (!signedOut && !(await confirmRef.current())) return

      release()
      original(...args)
    }

    navigator.push = guard(push)
    navigator.replace = guard(replace)
    window.addEventListener('beforeunload', onBeforeUnload)

    return release
  }, [isDirty, navigator])
}

let guard = null

/*
 * Browsers call the popstate listeners of `window` in the order they were added, capturing or
 * not. This module is imported before the router exists, so its listener sees the event first
 * and can keep it from the router.
 */
window.addEventListener('popstate', event => guard?.(event))

/** Sends popstate events to `handler` before anything else sees them, until it is released. */
export function setPopStateGuard(handler) {
  guard = handler

  return () => {
    if (guard === handler) guard = null
  }
}

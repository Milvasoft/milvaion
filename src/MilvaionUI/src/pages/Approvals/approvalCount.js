/**
 * The number of approvals that wait for the signed-in user, for the menu. Pages that answer one
 * say so, and the menu counts again.
 */

const EVENT = 'milvaion:approvals-changed'

export const notifyApprovalsChanged = () => window.dispatchEvent(new Event(EVENT))

export function onApprovalsChanged(handler) {
  window.addEventListener(EVENT, handler)

  return () => window.removeEventListener(EVENT, handler)
}

/** The badge text: nothing for none, at most "99+". */
export const countLabel = (count) => !count ? null : count > 99 ? '99+' : String(count)

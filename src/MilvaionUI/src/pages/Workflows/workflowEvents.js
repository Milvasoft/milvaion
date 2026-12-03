/**
 * WaitForEvent nodes in a run: whether one waits, until when, and the event a user sends it.
 * No React in here.
 */

export const WAIT_FOR_EVENT = 5

const RUNNING = 1

/** Whether the step run is a WaitForEvent node that still waits for its event. */
export const isWaitingForEvent = (stepRun) =>
  !!stepRun && stepRun.status === RUNNING && !stepRun.occurrenceId && !!stepRun.eventName

/** A duration in words: "3 h 20 min", "45 s". */
export function formatSpan(ms) {
  const seconds = Math.max(0, Math.round(ms / 1000))

  if (seconds < 60) return `${seconds} s`

  const minutes = Math.floor(seconds / 60)

  if (minutes < 60) return `${minutes} min`

  const hours = Math.floor(minutes / 60)

  if (hours < 48) return minutes % 60 ? `${hours} h ${minutes % 60} min` : `${hours} h`

  const days = Math.floor(hours / 24)

  return hours % 24 ? `${days} d ${hours % 24} h` : `${days} d`
}

/**
 * When a waiting node goes on by itself. `wakeAt` is the end of its timeout; without one it waits
 * until the event comes or the run ends.
 */
export function wakeDescription(stepRun, now = Date.now(), awaited = 'the event') {
  if (!stepRun?.wakeAt) return `No timeout: it waits for ${awaited} until the run ends.`

  const left = new Date(stepRun.wakeAt).getTime() - now

  return left > 0
    ? `Takes the timeout port in ${formatSpan(left)} without ${awaited}.`
    : 'Its timeout has passed; it takes the timeout port at the next check.'
}

/** What a finished WaitForEvent node did, from the port it took. */
export function waitOutcome(stepRun) {
  if (!stepRun || stepRun.status === RUNNING) return null
  if (stepRun.port === 'received') return 'Received the event'
  if (stepRun.port === 'timeout') return 'Timed out'

  return null
}

/** The payload typed for an event: empty is no payload, anything else must be JSON. */
export function parsePayload(text) {
  if (!text?.trim()) return { value: null, error: null }

  try {
    return { value: JSON.parse(text), error: null }
  } catch (err) {
    return { value: undefined, error: err.message }
  }
}

/** The body of `POST /workflows/events`, or the reason it cannot be sent. */
export function eventRequest({ eventName, correlation, payloadText }) {
  const name = eventName?.trim() ?? ''

  if (!name) return { error: 'Name the event.' }
  if (name.length > 100) return { error: 'The event name is at most 100 characters.' }
  if ((correlation ?? '').length > 200) return { error: 'The correlation is at most 200 characters.' }

  const payload = parsePayload(payloadText)

  if (payload.error) return { error: `The payload is not JSON: ${payload.error}` }

  return { body: { eventName: name, correlation: correlation ? correlation : null, payload: payload.value } }
}

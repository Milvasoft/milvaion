/**
 * WaitForEvent nodes in a run: whether one waits, until when, and the event a user sends it.
 * No React in here.
 */

import { t } from '../../i18n'

export const WAIT_FOR_EVENT = 5

const RUNNING = 1

/** Whether the step run is a WaitForEvent node that still waits for its event. */
export const isWaitingForEvent = (stepRun) =>
  !!stepRun && stepRun.status === RUNNING && !stepRun.occurrenceId && !!stepRun.eventName

/** A duration in words: "3 h 20 min", "45 s". */
export function formatSpan(ms) {
  const seconds = Math.max(0, Math.round(ms / 1000))

  if (seconds < 60) return t('workflows:events.span.s', { s: seconds })

  const minutes = Math.floor(seconds / 60)

  if (minutes < 60) return t('workflows:events.span.min', { min: minutes })

  const hours = Math.floor(minutes / 60)

  if (hours < 48) return minutes % 60 ? t('workflows:events.span.hMin', { h: hours, min: minutes % 60 }) : t('workflows:events.span.h', { h: hours })

  const days = Math.floor(hours / 24)

  return hours % 24 ? t('workflows:events.span.dH', { d: days, h: hours % 24 }) : t('workflows:events.span.d', { d: days })
}

/**
 * When a waiting node goes on by itself. `wakeAt` is the end of its timeout; without one it waits
 * until the event comes or the run ends. `awaited` is 'event' or 'answer' (an Approval node).
 */
export function wakeDescription(stepRun, now = Date.now(), awaited = 'event') {
  const what = awaited === 'answer' || awaited === 'an answer' ? 'Answer' : 'Event'

  if (!stepRun?.wakeAt) return t(`workflows:events.noTimeout${what}`)

  const left = new Date(stepRun.wakeAt).getTime() - now

  return left > 0
    ? t(`workflows:events.takesTimeout${what}`, { span: formatSpan(left) })
    : t('workflows:events.timeoutPassed')
}

/** What a finished WaitForEvent node did, from the port it took. */
export function waitOutcome(stepRun) {
  if (!stepRun || stepRun.status === RUNNING) return null
  if (stepRun.port === 'received') return t('workflows:events.received')
  if (stepRun.port === 'timeout') return t('workflows:events.timedOut')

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

  if (!name) return { error: t('workflows:events.errors.nameRequired') }
  if (name.length > 100) return { error: t('workflows:events.errors.nameTooLong') }
  if ((correlation ?? '').length > 200) return { error: t('workflows:events.errors.correlationTooLong') }

  const payload = parsePayload(payloadText)

  if (payload.error) return { error: t('workflows:events.errors.payloadNotJson', { error: payload.error }) }

  return { body: { eventName: name, correlation: correlation ? correlation : null, payload: payload.value } }
}

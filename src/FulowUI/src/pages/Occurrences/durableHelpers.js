/**
 * The durable timeline of an occurrence, without React: what each checkpoint shows and which wait is open.
 */

import { t } from '../../i18n'

/** DurableCheckpointKind of the SDK. */
export const KIND = { step: 0, sleep: 1, event: 2 }

/** done, timedOut, received (an event came), sleeping or waiting. */
export function checkpointState(checkpoint) {
  if (!checkpoint) return 'waiting'

  if (checkpoint.kind === KIND.event) {
    if (!checkpoint.done) return 'waiting'

    return checkpoint.timedOut ? 'timedOut' : 'received'
  }

  if (checkpoint.kind === KIND.sleep && !checkpoint.done) return 'sleeping'

  return 'done'
}

/** The event wait the suspended occurrence is at, if it waits for one. */
export function pendingWait(timeline) {
  if (!timeline?.suspended || timeline.waitEvent == null) return null

  return (timeline.checkpoints ?? []).find(c => c.kind === KIND.event && !c.done && c.name === timeline.waitEvent) ?? null
}

/** Why the payload text cannot be sent, or null. Empty is allowed: the event has no payload. */
export function eventPayloadProblem(text) {
  if (!text || !text.trim()) return null

  try {
    JSON.parse(text)
    return null
  } catch {
    return t('executions:durable.send.payloadInvalid')
  }
}

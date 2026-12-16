/**
 * Pinned step outputs: a test run takes a pinned output as the step's result instead of running the step. They are kept
 * in this browser, per workflow and step key, and sent with every test run; the workflow itself does not hold them.
 * No React in here.
 */

import { NODE_TYPE } from './workflowDoc'

/** The largest output that can be pinned, as the API allows: 256 KB of JSON. */
export const MAX_PIN_LENGTH = 256 * 1024

const KEY_PREFIX = 'milvaion.workflow.pins.'

/**
 * Whether a step's output can be pinned. A Condition or a Switch picks a port rather than giving an output, and the steps
 * inside a box run in a run of their own, which a test does not pin.
 */
export const canBePinned = (step) => !!step && !step.parentId && step.nodeType !== NODE_TYPE.condition && step.nodeType !== NODE_TYPE.switch

/** The pins of a workflow, `{ stepKey: output }`. */
export function readPins(workflowId, storage = globalThis.localStorage) {
  if (!workflowId || !storage) return {}

  try {
    const value = JSON.parse(storage.getItem(KEY_PREFIX + workflowId) ?? '{}')

    return value && typeof value === 'object' && !Array.isArray(value) ? value : {}
  } catch {
    return {}
  }
}

/** Saves the pins of a workflow; none removes the entry. */
export function writePins(workflowId, pins, storage = globalThis.localStorage) {
  if (!workflowId || !storage) return

  if (Object.keys(pins).length === 0) storage.removeItem(KEY_PREFIX + workflowId)
  else storage.setItem(KEY_PREFIX + workflowId, JSON.stringify(pins))
}

/** The pins with one set, or removed when the value is undefined. */
export function withPin(pins, stepKey, value) {
  const rest = { ...pins }

  delete rest[stepKey]

  return value === undefined ? rest : { ...rest, [stepKey]: value }
}

/**
 * The pins a test sends: of steps that are still there and can be pinned, never the tested step itself (it is what the
 * test is for). Null when there are none.
 */
export function pinsForTest(pins, steps, testedKey = null) {
  const sent = {}

  for (const step of steps) {
    if (step.key === testedKey || !canBePinned(step) || !(step.key in pins)) continue

    sent[step.key] = pins[step.key]
  }

  return Object.keys(sent).length > 0 ? sent : null
}

/** A key renamed on the canvas takes its pin along. */
export function renamePin(pins, from, to) {
  return from in pins && from !== to ? withPin(withPin(pins, from, undefined), to, pins[from]) : pins
}

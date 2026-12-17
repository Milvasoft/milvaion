import { describe, it, expect } from 'vitest'
import { KIND, checkpointState, eventPayloadProblem, pendingWait } from './durableHelpers'

describe('checkpointState', () => {
  it('tells a received event from a timed out one', () => {
    expect(checkpointState({ kind: KIND.event, done: true })).toBe('received')
    expect(checkpointState({ kind: KIND.event, done: true, timedOut: true })).toBe('timedOut')
    expect(checkpointState({ kind: KIND.event, done: false })).toBe('waiting')
  })

  it('shows an open sleep as sleeping and a step as done', () => {
    expect(checkpointState({ kind: KIND.sleep, done: false })).toBe('sleeping')
    expect(checkpointState({ kind: KIND.sleep, done: true })).toBe('done')
    expect(checkpointState({ kind: KIND.step, done: true })).toBe('done')
  })
})

describe('pendingWait', () => {
  const timeline = {
    suspended: true,
    waitEvent: 'order.approved',
    checkpoints: [
      { seq: 0, kind: KIND.event, name: 'order.approved', done: true },
      { seq: 1, kind: KIND.event, name: 'order.approved', done: false, correlation: 'o-1' },
    ],
  }

  it('finds the open wait', () => {
    expect(pendingWait(timeline)?.seq).toBe(1)
  })

  it('is null when the occurrence sleeps or is not suspended', () => {
    expect(pendingWait({ ...timeline, waitEvent: null })).toBeNull()
    expect(pendingWait({ ...timeline, suspended: false })).toBeNull()
  })
})

describe('eventPayloadProblem', () => {
  it('allows an empty payload and valid JSON', () => {
    expect(eventPayloadProblem('')).toBeNull()
    expect(eventPayloadProblem('{"a":1}')).toBeNull()
  })

  it('refuses text that is not JSON', () => {
    expect(eventPayloadProblem('{a:1')).toBeTruthy()
  })
})

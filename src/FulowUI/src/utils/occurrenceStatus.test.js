import { describe, expect, it } from 'vitest'
import { occurrenceStatusOf } from './occurrenceStatus'

describe('occurrenceStatusOf', () => {
  it('shows a workflow step that is not dispatched yet as waiting, not as queued', () => {
    expect(occurrenceStatusOf({ status: 0, stepStatus: 0 }).label).toBe('Waiting')
    expect(occurrenceStatusOf({ status: 0, stepStatus: 6 }).label).toBe('Waiting')
  })

  it('shows a dispatched step and a job alone by their own status', () => {
    expect(occurrenceStatusOf({ status: 0, stepStatus: 1 }).label).toBe('Queued')
    expect(occurrenceStatusOf({ status: 0, stepStatus: null }).label).toBe('Queued')
    expect(occurrenceStatusOf({ status: 0 }).label).toBe('Queued')
  })

  it('names skipped steps', () => {
    expect(occurrenceStatusOf({ status: 7, stepStatus: 4 }).label).toBe('Skipped')
  })

  it('shows a step of a run scheduled for later as scheduled', () => {
    const now = Date.parse('2026-12-10T12:00:00Z')
    expect(occurrenceStatusOf({ status: 0, stepStatus: 0, scheduledAt: '2026-12-11T09:00:00Z' }, now).label).toBe('Scheduled')
    expect(occurrenceStatusOf({ status: 0, stepStatus: 0, scheduledAt: '2026-12-10T11:00:00Z' }, now).label).toBe('Waiting')
  })
})

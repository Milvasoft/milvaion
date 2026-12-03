import { describe, expect, it } from 'vitest'
import { eventRequest, formatSpan, isWaitingForEvent, parsePayload, wakeDescription, waitOutcome } from './workflowEvents'
import { allows, tokenPermissions } from '../../utils/permissions'

describe('isWaitingForEvent', () => {
  it('is a running node with an event and no occurrence', () => {
    expect(isWaitingForEvent({ status: 1, eventName: 'order.paid' })).toBe(true)
    expect(isWaitingForEvent({ status: 2, eventName: 'order.paid', port: 'received' })).toBe(false)
    expect(isWaitingForEvent({ status: 1, occurrenceId: 'o', eventName: 'x' })).toBe(false)
    expect(isWaitingForEvent({ status: 1 })).toBe(false)
    expect(isWaitingForEvent(null)).toBe(false)
  })
})

describe('wakeDescription', () => {
  const now = Date.parse('2026-12-03T10:00:00Z')

  it('says how long is left before the timeout', () => {
    expect(wakeDescription({ wakeAt: '2026-12-03T13:20:00Z' }, now)).toBe('Takes the timeout port in 3 h 20 min without the event.')
    expect(wakeDescription({ wakeAt: '2026-12-03T10:00:45Z' }, now)).toBe('Takes the timeout port in 45 s without the event.')
  })

  it('says when there is no timeout or it has passed', () => {
    expect(wakeDescription({}, now)).toMatch(/No timeout/)
    expect(wakeDescription({ wakeAt: '2026-12-03T09:00:00Z' }, now)).toMatch(/has passed/)
  })
})

describe('formatSpan', () => {
  it('uses the largest units that fit', () => {
    expect(formatSpan(59_000)).toBe('59 s')
    expect(formatSpan(5 * 60_000)).toBe('5 min')
    expect(formatSpan(2 * 3600_000)).toBe('2 h')
    expect(formatSpan(50 * 3600_000)).toBe('2 d 2 h')
    expect(formatSpan(-5)).toBe('0 s')
  })
})

describe('waitOutcome', () => {
  it('names the port taken', () => {
    expect(waitOutcome({ status: 2, port: 'received' })).toBe('Received the event')
    expect(waitOutcome({ status: 2, port: 'timeout' })).toBe('Timed out')
    expect(waitOutcome({ status: 1 })).toBeNull()
    expect(waitOutcome({ status: 4 })).toBeNull()
  })
})

describe('eventRequest', () => {
  it('builds the body', () => {
    expect(eventRequest({ eventName: ' order.paid ', correlation: 'o-1', payloadText: '{"amount":50}' }))
      .toEqual({ body: { eventName: 'order.paid', correlation: 'o-1', payload: { amount: 50 } } })
  })

  it('sends no correlation and no payload when they are empty', () => {
    expect(eventRequest({ eventName: 'x', correlation: '', payloadText: '  ' }))
      .toEqual({ body: { eventName: 'x', correlation: null, payload: null } })
  })

  it('refuses what the API refuses', () => {
    expect(eventRequest({ eventName: ' ' }).error).toBe('Name the event.')
    expect(eventRequest({ eventName: 'x'.repeat(101) }).error).toMatch(/100/)
    expect(eventRequest({ eventName: 'x', correlation: 'c'.repeat(201) }).error).toMatch(/200/)
    expect(eventRequest({ eventName: 'x', payloadText: '{nope' }).error).toMatch(/^The payload is not JSON/)
  })

  it('keeps JSON values that are not objects', () => {
    expect(parsePayload('42')).toEqual({ value: 42, error: null })
    expect(parsePayload('"text"')).toEqual({ value: 'text', error: null })
  })
})

describe('allows', () => {
  const token = (claims) => `h.${btoa(JSON.stringify(claims)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')}.s`

  it('reads the permissions of a Milvaion token', () => {
    expect(allows(token({ role: ['WorkflowManagement.Trigger', 'WorkflowManagement.List'] }), 'WorkflowManagement.Trigger')).toBe(true)
    expect(allows(token({ role: ['WorkflowManagement.List'] }), 'WorkflowManagement.Trigger')).toBe(false)
    expect(allows(token({ 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role': 'WorkflowManagement.Trigger' }), 'WorkflowManagement.Trigger')).toBe(true)
  })

  it('lets a super admin do anything', () => {
    expect(allows(token({ role: 'App.SuperAdmin' }), 'WorkflowManagement.Trigger')).toBe(true)
  })

  it('leaves a token without permissions to the API', () => {
    expect(tokenPermissions(token({ sub: '1' }))).toBeNull()
    expect(allows(token({ sub: '1' }), 'WorkflowManagement.Trigger')).toBe(true)
    expect(allows('not a token', 'WorkflowManagement.Trigger')).toBe(true)
  })
})

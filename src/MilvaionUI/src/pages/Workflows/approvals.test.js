import { describe, expect, it } from 'vitest'
import { addName, approvalAnswer, approvalsByStepKey, decisionRequest, formFromText, formText, isWaitingNode, sameForm } from './approvals'
import { countLabel } from '../Approvals/approvalCount'

describe('form schema text', () => {
  it('reads an object, nothing, or says why not', () => {
    expect(formFromText('')).toEqual({ value: null })
    expect(formFromText('{"type":"object"}')).toEqual({ value: { type: 'object' } })
    expect(formFromText('[1]').error).toBe('It must be a JSON object.')
    expect(formFromText('{').error).toBeTruthy()
  })

  it('compares what the text holds, not how it is laid out', () => {
    const form = { type: 'object', properties: { a: { type: 'string' } } }

    expect(sameForm(formText(form), form)).toBe(true)
    expect(sameForm(JSON.stringify(form), form)).toBe(true)
    expect(sameForm('', null)).toBe(true)
    expect(sameForm('{', form)).toBe(false)
    expect(sameForm('{"type":"object"}', form)).toBe(false)
  })
})

describe('addName', () => {
  it('adds a trimmed name once', () => {
    const names = ['finance']

    expect(addName(names, ' managers ')).toEqual(['finance', 'managers'])
    expect(addName(names, 'Finance')).toBe(names)
    expect(addName(names, '  ')).toBe(names)
  })
})

describe('isWaitingNode', () => {
  it('is a running node without a job that waits for an answer or an event', () => {
    expect(isWaitingNode({ status: 1 }, 6)).toBe(true)
    expect(isWaitingNode({ status: 1 }, 5)).toBe(true)
    expect(isWaitingNode({ status: 1 }, 0)).toBe(false)
    expect(isWaitingNode({ status: 1, occurrenceId: 'o' }, 6)).toBe(false)
    expect(isWaitingNode({ status: 2, port: 'approved' }, 6)).toBe(false)
    expect(isWaitingNode(null, 6)).toBe(false)
  })
})

describe('approvalAnswer', () => {
  it('reads an answer by a user', () => {
    const output = JSON.stringify({ approved: true, comment: 'ok', form: { reference: 'R-1' }, respondedBy: 'user', userName: 'ayse', respondedAt: '2026-12-03T10:00:00Z' })

    expect(approvalAnswer({ status: 2, port: 'approved', outputData: output })).toEqual({
      approved: true, comment: 'ok', form: { reference: 'R-1' }, by: 'ayse', at: '2026-12-03T10:00:00Z',
    })
  })

  it('names the channel once when the address is the channel', () => {
    const output = JSON.stringify({ approved: true, respondedBy: 'link', channel: 'Ops', address: 'Ops' })

    expect(approvalAnswer({ status: 2, port: 'approved', outputData: output }).by).toBe('a link from Ops')
  })

  it('reads an answer through a link with its channel and address', () => {
    const output = JSON.stringify({ approved: false, respondedBy: 'link', channel: 'Finance hook', address: 'http://hook' })

    expect(approvalAnswer({ status: 2, port: 'rejected', outputData: output })).toMatchObject({ approved: false, by: 'a link from Finance hook (http://hook)' })
  })

  it('knows a timeout and a node that still waits', () => {
    expect(approvalAnswer({ status: 2, port: 'timeout' })).toEqual({ timedOut: true })
    expect(approvalAnswer({ status: 1 })).toBeNull()
    expect(approvalAnswer({ status: 2, port: 'rejected', outputData: 'not json' })).toEqual({ approved: false })
  })
})

describe('decisionRequest', () => {
  const approval = { approvalId: 'a1', form: null }
  const withForm = { approvalId: 'a2', form: { type: 'object', required: ['reference'] } }

  it('approves and rejects without a form', () => {
    expect(decisionRequest({ approval, approved: true, comment: '  fine ' })).toEqual({ body: { approvalId: 'a1', approved: true, comment: 'fine', form: null } })
    expect(decisionRequest({ approval, approved: false, comment: '' })).toEqual({ body: { approvalId: 'a1', approved: false, comment: null, form: null } })
  })

  it('needs the form to approve, not to reject', () => {
    expect(decisionRequest({ approval: withForm, approved: true, formState: { error: 'Some fields need a value.' } }).error).toBe('Some fields need a value.')
    expect(decisionRequest({ approval: withForm, approved: true, formState: null }).error).toBe('Fill in the form to approve.')
    expect(decisionRequest({ approval: withForm, approved: true, formState: { value: { reference: 'R' } } }).body.form).toEqual({ reference: 'R' })
    expect(decisionRequest({ approval: withForm, approved: false, formState: { error: 'x' } }).body).toEqual({ approvalId: 'a2', approved: false, comment: null, form: null })
  })

  it('refuses a comment the API refuses', () => {
    expect(decisionRequest({ approval, approved: true, comment: 'c'.repeat(2001) }).error).toMatch(/2000/)
  })
})

describe('lists and counts', () => {
  it('finds a run\'s approvals by step key', () => {
    expect(approvalsByStepKey([{ stepKey: 'pay', approvalId: 'x' }]).get('pay').approvalId).toBe('x')
    expect(approvalsByStepKey(null).size).toBe(0)
  })

  it('shows no badge for none and caps it', () => {
    expect(countLabel(0)).toBeNull()
    expect(countLabel(3)).toBe('3')
    expect(countLabel(120)).toBe('99+')
  })
})

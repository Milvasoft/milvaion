import { describe, expect, it } from 'vitest'
import {
  buildSetPayload, expiryState, isValidKey, isValidNamespace, isVersionConflict, messageOf,
  normalizeNamespace, parseValueText, ttlSeconds, valueText, valueTypeName,
} from './kvHelpers'

describe('kvHelpers', () => {
  it('checks keys and namespaces like the API', () => {
    expect(isValidKey('orders/last-id')).toBe(true)
    expect(isValidKey('a@b:c.d_e')).toBe(true)
    expect(isValidKey('-starts-with-dash')).toBe(false)
    expect(isValidKey('has space')).toBe(false)
    expect(isValidKey('x'.repeat(201))).toBe(false)
    expect(isValidNamespace('')).toBe(true)
    expect(isValidNamespace('Billing')).toBe(true)
    expect(isValidNamespace('bad/ns')).toBe(false)
    expect(normalizeNamespace('  Billing ')).toBe('billing')
    expect(normalizeNamespace('')).toBe('default')
  })

  it('reads typed values as JSON', () => {
    expect(parseValueText('42')).toEqual({ ok: true, value: 42 })
    expect(parseValueText('"done"')).toEqual({ ok: true, value: 'done' })
    expect(parseValueText('{"a":1}')).toEqual({ ok: true, value: { a: 1 } })
    expect(parseValueText('done')).toEqual({ ok: false, error: 'invalidJson' })
    expect(parseValueText('  ')).toEqual({ ok: false, error: 'empty' })
    expect(valueText({ a: 1 })).toBe('{\n  "a": 1\n}')
    expect(valueText(undefined)).toBe('')
  })

  it('names value types from numbers and names', () => {
    expect(valueTypeName(1)).toBe('string')
    expect(valueTypeName('Object')).toBe('object')
    expect(valueTypeName(99)).toBe('null')
  })

  it('turns a time to live into seconds', () => {
    expect(ttlSeconds(2, 'hours')).toBe(7200)
    expect(ttlSeconds(1.5, 'minutes')).toBe(90)
    expect(ttlSeconds('', 'days')).toBeNull()
    expect(ttlSeconds(5, 'never')).toBeNull()
    expect(ttlSeconds(-1, 'days')).toBeNull()
  })

  it('places an expiry', () => {
    const now = Date.parse('2026-01-01T00:00:00Z')

    expect(expiryState(null, now)).toBe('never')
    expect(expiryState('2025-12-31T00:00:00Z', now)).toBe('expired')
    expect(expiryState('2026-01-01T00:30:00Z', now)).toBe('soon')
    expect(expiryState('2026-01-03T00:00:00Z', now)).toBe('later')
  })

  it('builds the save request with the version it edits', () => {
    expect(buildSetPayload({ namespace: 'Billing', key: ' last-id ', valueText: '10', ttlAmount: 1, ttlUnit: 'days', version: 4 }))
      .toEqual({ payload: { namespace: 'billing', key: 'last-id', value: 10, ttlSeconds: 86400, expectedVersion: 4 } })
    // A new key must not exist yet.
    expect(buildSetPayload({ namespace: '', key: 'k', valueText: 'true' }).payload.expectedVersion).toBe(0)
    expect(buildSetPayload({ key: 'k', valueText: 'nope' })).toEqual({ error: 'invalidJson' })
    expect(buildSetPayload({ key: '', valueText: '1' })).toEqual({ error: 'key' })
    expect(buildSetPayload({ key: 'k', namespace: 'a b', valueText: '1' })).toEqual({ error: 'namespace' })
  })

  it('recognizes a version conflict and strips the prefix', () => {
    const conflict = { isSuccess: false, messages: [{ message: 'VersionConflict: the key is at version 5.' }] }

    expect(isVersionConflict(conflict)).toBe(true)
    expect(isVersionConflict({ isSuccess: false, messages: [{ message: 'Other' }] })).toBe(false)
    expect(isVersionConflict({ isSuccess: true })).toBe(false)
    expect(messageOf(conflict)).toBe('the key is at version 5.')
    expect(messageOf({ messages: [{ message: 'NotFound: gone' }] })).toBe('gone')
  })
})

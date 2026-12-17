import { describe, expect, it } from 'vitest'
import { getAt, labelOf, parseData, parseLoose, requiredOf, setAt } from './jobDataModel'

describe('parseData', () => {
  it('reads objects, treats empty text as an empty object and rejects the rest', () => {
    expect(parseData('{"a":1}')).toEqual({ a: 1 })
    expect(parseData('')).toEqual({})
    expect(parseData('[1]')).toBeNull()
    expect(parseData('{oops')).toBeNull()
  })
})

describe('getAt / setAt', () => {
  it('reads and writes nested paths ignoring key case', () => {
    const data = { Authentication: { Type: 'Bearer' } }
    expect(getAt(data, 'authentication.type')).toBe('Bearer')

    const next = setAt(data, 'authentication.credential', 'abc')
    expect(next).toEqual({ Authentication: { Type: 'Bearer', credential: 'abc' } })
    expect(data).toEqual({ Authentication: { Type: 'Bearer' } })
  })

  it('removes cleared values and the empty objects they leave', () => {
    const data = { url: 'x', authentication: { type: 'Basic' } }
    expect(setAt(data, 'authentication.type', undefined)).toEqual({ url: 'x' })
    expect(setAt(data, 'url', '')).toEqual({ authentication: { type: 'Basic' } })
  })

  it('keeps false and zero', () => {
    expect(setAt({}, 'followRedirects', false)).toEqual({ followRedirects: false })
    expect(setAt({}, 'maxRows', 0)).toEqual({ maxRows: 0 })
  })
})

describe('requiredOf', () => {
  it('merges the required list and per-property flags', () => {
    expect(requiredOf({ required: ['a'], properties: { a: {}, b: { required: true }, c: {} } })).toEqual(['a', 'b'])
  })
})

describe('labelOf', () => {
  it('turns property names into labels', () => {
    expect(labelOf('maxRetries')).toBe('Max retries')
    expect(labelOf('url')).toBe('URL')
    expect(labelOf('ignoreSslErrors')).toBe('Ignore SSL errors')
  })
})

describe('parseLoose', () => {
  it('keeps numbers, booleans, null and JSON typed', () => {
    expect(parseLoose('42')).toBe(42)
    expect(parseLoose('true')).toBe(true)
    expect(parseLoose('null')).toBeNull()
    expect(parseLoose('{"a":1}')).toEqual({ a: 1 })
    expect(parseLoose('007')).toBe('007')
    expect(parseLoose('hello')).toBe('hello')
  })
})

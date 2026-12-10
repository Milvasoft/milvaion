import { describe, it, expect } from 'vitest'
import {
  base64OfDataUrl, base64Size, comparePlaceholders, contentIdOf, contentTypeOf, enumOf, formatBytes, isBase64,
  isEmailAddress, isSecretReference, matchOption, moveItem, previewCommandLine, promptPlaceholders, sqlPlaceholders,
  withKeys, withoutKey,
} from './workerFormUtils'

describe('sqlPlaceholders', () => {
  it('finds @ and : parameters once, in order', () => {
    expect(sqlPlaceholders('SELECT * FROM t WHERE id = @Id AND name = :name OR id = @id')).toEqual(['Id', 'name'])
  })

  it('ignores strings, comments, quoted identifiers and system variables', () => {
    const sql = `-- @inComment
      SELECT '@inString', "col@x", [weird@name], @@ROWCOUNT /* :block */
      FROM t WHERE a = @real AND b = 'it''s @still'`
    expect(sqlPlaceholders(sql)).toEqual(['real'])
  })

  it('ignores PostgreSQL casts, assignments, dollar quotes and mid-word signs', () => {
    expect(sqlPlaceholders("SELECT x::text, y := 1, $$ @no $$, mail@host FROM t WHERE z = :z")).toEqual(['z'])
  })

  it('handles empty input', () => {
    expect(sqlPlaceholders(undefined)).toEqual([])
  })
})

describe('promptPlaceholders', () => {
  it('collects names from every text and skips secret references', () => {
    expect(promptPlaceholders('Hi {{ name }}, {{topic}}', '{{Name}} {{secret:key}} {{steps.0.out}}')).toEqual(['name', 'topic', 'steps.0.out'])
  })
})

describe('comparePlaceholders', () => {
  it('reports missing and unused names case-insensitively', () => {
    expect(comparePlaceholders(['Id', 'name'], { id: 1, extra: 2 })).toEqual({ missing: ['name'], unused: ['extra'] })
  })

  it('works without values', () => {
    expect(comparePlaceholders(['a'], undefined)).toEqual({ missing: ['a'], unused: [] })
  })
})

describe('object helpers', () => {
  it('adds and removes keys without touching the rest', () => {
    expect(withKeys({ a: 1 }, ['a', 'b'])).toEqual({ a: 1, b: '' })
    expect(withoutKey({ a: 1, b: 2 }, 'a')).toEqual({ b: 2 })
  })
})

describe('enumOf / matchOption', () => {
  const schema = { properties: { ConnectionName: { enum: ['main', 'reporting'] }, free: { type: 'string' } } }

  it('reads enums by any casing and treats missing ones as free text', () => {
    expect(enumOf(schema, 'connectionName')).toEqual(['main', 'reporting'])
    expect(enumOf(schema, 'free')).toEqual([])
    expect(enumOf(null, 'x')).toEqual([])
  })

  it('matches casing and enum numbers', () => {
    const options = ['Text', 'StoredProcedure']
    expect(matchOption('storedprocedure', options, 'Text')).toBe('StoredProcedure')
    expect(matchOption(1, options, 'Text')).toBe('StoredProcedure')
    expect(matchOption(undefined, options, 'Text')).toBe('Text')
    expect(matchOption('Other', options, 'Text')).toBe('Other')
  })
})

describe('isEmailAddress', () => {
  it('accepts plain and named addresses and placeholders', () => {
    expect(isEmailAddress('ada@example.com')).toBe(true)
    expect(isEmailAddress('Ada Lovelace <ada@example.com>')).toBe(true)
    expect(isEmailAddress('{{recipient}}')).toBe(true)
  })

  it('rejects other text', () => {
    expect(isEmailAddress('ada')).toBe(false)
    expect(isEmailAddress('ada@example')).toBe(false)
    expect(isEmailAddress('a b@example.com')).toBe(false)
    expect(isEmailAddress('')).toBe(false)
  })
})

describe('list and command helpers', () => {
  it('moves items', () => {
    expect(moveItem(['a', 'b', 'c'], 0, 2)).toEqual(['b', 'c', 'a'])
    expect(moveItem(['a', 'b'], 0, 5)).toEqual(['a', 'b'])
  })

  it('previews a command line with quoting', () => {
    expect(previewCommandLine('/bin/echo', ['hello world', '-n', ''])).toBe('/bin/echo "hello world" -n ""')
    expect(previewCommandLine('', ['x'])).toBe('x')
  })
})

describe('attachment helpers', () => {
  it('reads base64 out of a data URL and sizes it', () => {
    expect(base64OfDataUrl('data:text/plain;base64,aGVsbG8=')).toBe('aGVsbG8=')
    expect(base64Size('aGVsbG8=')).toBe(5)
    expect(base64Size('')).toBe(0)
    expect(isBase64('aGVsbG8=')).toBe(true)
    expect(isBase64('not base64!')).toBe(false)
  })

  it('formats sizes and guesses types and content ids', () => {
    expect(formatBytes(0)).toBe('0 B')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(contentTypeOf('report.PDF')).toBe('application/pdf')
    expect(contentTypeOf('noext')).toBeUndefined()
    expect(contentIdOf('Logo 1.png')).toBe('logo-1')
  })

  it('recognises secret references', () => {
    expect(isSecretReference('{{secret:openai-key}}')).toBe(true)
    expect(isSecretReference('sk-123')).toBe(false)
  })
})

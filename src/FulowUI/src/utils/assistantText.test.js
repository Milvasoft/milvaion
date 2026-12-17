import { describe, expect, it } from 'vitest'
import { diffLines, visible } from './assistantText'

describe('visible', () => {
  it('shows characters that hide or reorder text', () => {
    expect(visible('a\u202Eb')).toBe('a\\u{202e}b')
    expect(visible('a\u200Bb')).toBe('a\\u{200b}b')
    expect(visible('a\u0000b')).toBe('a\\u{0}b')
    expect(visible('a\u2028b')).toBe('a\\u{2028}b')
  })

  it('keeps tabs and line breaks, also those of Windows', () => {
    expect(visible('a\tb\nc')).toBe('a\tb\nc')
    expect(visible('{\r\n  "a": 1\r\n}')).toBe('{\n  "a": 1\n}')
  })

  it('shows a carriage return that is not part of a line break', () => {
    expect(visible('safe\rhidden')).toBe('safe\\u{d}hidden')
    expect(visible('a\r\r\nb')).toBe('a\\u{d}\nb')
  })

  it('keeps letters of other languages, and takes nothing for empty', () => {
    expect(visible('ığüşöç 漢字')).toBe('ığüşöç 漢字')
    expect(visible(null)).toBe('')
  })
})

describe('diffLines', () => {
  const text = (before, after) => diffLines(before, after).map(l => `${l.kind[0]}:${l.text}`)

  it('marks what is kept, removed and added', () => {
    expect(text('a\nb\nc', 'a\nx\nc')).toEqual(['k:a', 'r:b', 'a:x', 'k:c'])
  })

  it('handles a missing side', () => {
    expect(text(null, 'a')).toEqual(['a:a'])
    expect(text('a', null)).toEqual(['r:a'])
    expect(text('', '')).toEqual([])
  })

  it('puts long texts one after the other', () => {
    const lines = diffLines(Array(600).fill('a').join('\n'), Array(600).fill('a').join('\n'))

    expect(lines).toHaveLength(1200)
    expect(lines[0].kind).toBe('removed')
    expect(lines[1199].kind).toBe('added')
  })
})

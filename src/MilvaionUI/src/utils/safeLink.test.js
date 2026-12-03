import { describe, expect, it } from 'vitest'
import { safeLink } from './safeLink'

describe('safe links', () => {
  it('keeps http and https links', () => {
    expect(safeLink('https://example.com/jobs/1')).toBe('https://example.com/jobs/1')
    expect(safeLink('http://example.com/')).toBe('http://example.com/')
  })

  it('resolves a relative link against the panel', () => {
    expect(safeLink('/jobs/1', 'https://milvaion.example.com')).toBe('https://milvaion.example.com/jobs/1')
  })

  it('refuses script and data links, whatever their case or padding', () => {
    expect(safeLink('javascript:alert(1)')).toBeNull()
    expect(safeLink('  JavaScript:alert(1)')).toBeNull()
    expect(safeLink('data:text/html,<script>alert(1)</script>')).toBeNull()
    expect(safeLink('vbscript:x')).toBeNull()
  })

  it('refuses nothing at all', () => {
    expect(safeLink('')).toBeNull()
    expect(safeLink(null)).toBeNull()
    expect(safeLink(undefined)).toBeNull()
  })
})

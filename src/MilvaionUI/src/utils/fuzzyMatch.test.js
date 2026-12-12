import { describe, it, expect } from 'vitest'
import { fuzzyFilter, fuzzyScore, normalizeText } from './fuzzyMatch'

describe('normalizeText', () => {
  it('drops case and accents', () => {
    expect(normalizeText('Paramètres')).toBe('parametres')
    expect(normalizeText('ÇALIŞTIRMALAR')).toBe('calistirmalar')
  })

  it('treats the Turkish dotted and dotless i as i', () => {
    expect(normalizeText('İş akışları')).toBe('is akislari')
    expect(normalizeText('ılık')).toBe('ilik')
  })

  it('accepts anything', () => {
    expect(normalizeText(null)).toBe('')
    expect(normalizeText(42)).toBe('42')
  })
})

describe('fuzzyScore', () => {
  it('matches every word of the query, ignoring diacritics', () => {
    expect(fuzzyScore('is akis', 'İş akışları')).not.toBeNull()
    expect(fuzzyScore('akis is', 'İş akışları')).not.toBeNull()
    expect(fuzzyScore('cron', 'İş akışları')).toBeNull()
  })

  it('prefers a match at the start, then at a word start', () => {
    const start = fuzzyScore('work', 'Workers')
    const word = fuzzyScore('work', 'AI Workers')
    const inside = fuzzyScore('ork', 'Workers')
    expect(start).toBeGreaterThan(word)
    expect(word).toBeGreaterThan(inside)
  })

  it('falls back to the letters in order with a low score', () => {
    const loose = fuzzyScore('wfl', 'Workflows')
    expect(loose).not.toBeNull()
    expect(loose).toBeLessThan(fuzzyScore('flow', 'Workflows'))
    expect(fuzzyScore('xz', 'Workflows')).toBeNull()
  })

  it('scores an empty query as a match', () => {
    expect(fuzzyScore('  ', 'Anything')).toBe(0)
  })
})

describe('fuzzyFilter', () => {
  const items = ['Jobs', 'Failed Executions', 'Executions', 'Upcoming Executions']

  it('keeps everything, in order, for an empty query', () => {
    expect(fuzzyFilter(items, '', x => x)).toEqual(items)
  })

  it('puts the best match first and drops the others', () => {
    expect(fuzzyFilter(items, 'exec', x => x)).toEqual(['Executions', 'Failed Executions', 'Upcoming Executions'])
  })

  it('uses the best of several texts', () => {
    const rows = [{ label: 'Branding', subtitle: 'Settings' }, { label: 'Settings' }]
    expect(fuzzyFilter(rows, 'settings', r => [r.label, r.subtitle])).toHaveLength(2)
    expect(fuzzyFilter(rows, 'settings', r => [r.label, r.subtitle])[0]).toEqual({ label: 'Settings' })
  })
})

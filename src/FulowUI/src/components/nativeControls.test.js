import { readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'

const ROOT = join(import.meta.dirname, '..')

const sources = readdirSync(ROOT, { recursive: true })
  .filter(name => /\.jsx$/.test(name))
  .map(name => ({ name, text: readFileSync(join(ROOT, name), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '') }))

// The browser's own lists, suggestions, calendars and dialogs do not look like the panel; each has a component.
describe('native controls', () => {
  it.each([
    ['a <select>, use Select', /<select\b/],
    ['a <datalist>, use SuggestInput', /<datalist\b/],
    ['a date or time input, use DateTimePicker', /type="(date|time|datetime-local|month|week)"/],
    ['a color input', /type="color"/],
    ['a browser dialog, use useModal', /window\.(confirm|alert|prompt)\(/],
  ])('has no %s', (_, pattern) => {
    expect(sources.filter(s => pattern.test(s.text)).map(s => s.name)).toEqual([])
  })
})

import { describe, it, expect } from 'vitest'
import {
  GO_TARGETS,
  SHORTCUT_GROUPS,
  createSequenceTracker,
  formatShortcut,
  hasModifier,
  isEditableTarget,
  isHelpShortcut,
  isMacPlatform,
  isSaveShortcut,
  isSearchShortcut,
  keyLabel,
  moveIndex,
  paletteShortcutKind,
  shouldTogglePalette,
} from './shortcuts'

const key = (k, extra = {}) => ({ key: k, ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...extra })

describe('isMacPlatform', () => {
  it('reads the platform, then the user agent', () => {
    expect(isMacPlatform({ platform: 'MacIntel' })).toBe(true)
    expect(isMacPlatform({ userAgentData: { platform: 'macOS' } })).toBe(true)
    expect(isMacPlatform({ platform: '', userAgent: 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_0)' })).toBe(true)
    expect(isMacPlatform({ platform: 'Win32' })).toBe(false)
    expect(isMacPlatform({ userAgentData: { platform: 'Linux' } })).toBe(false)
    expect(isMacPlatform(undefined)).toBe(false)
  })
})

describe('labels', () => {
  it('shows ⌘ on a Mac and Ctrl elsewhere', () => {
    expect(keyLabel('mod', true)).toBe('⌘')
    expect(keyLabel('mod', false)).toBe('Ctrl')
    expect(keyLabel('Shift', true)).toBe('⇧')
    expect(formatShortcut(['mod', 'K'], true)).toBe('⌘K')
    expect(formatShortcut(['mod', 'Shift', 'K'], false)).toBe('Ctrl+Shift+K')
    expect(formatShortcut(['mod', 'Shift', 'K'], true)).toBe('⌘⇧K')
  })
})

describe('modifier keys', () => {
  it('uses ⌘ on a Mac and Ctrl elsewhere, never with Alt', () => {
    expect(hasModifier(key('k', { metaKey: true }), true)).toBe(true)
    expect(hasModifier(key('k', { ctrlKey: true }), true)).toBe(false)
    expect(hasModifier(key('k', { ctrlKey: true }), false)).toBe(true)
    expect(hasModifier(key('k', { ctrlKey: true, altKey: true }), false)).toBe(false)
  })

  it('tells the two palette shortcuts apart', () => {
    expect(paletteShortcutKind(key('k', { ctrlKey: true }), false)).toBe('plain')
    expect(paletteShortcutKind(key('K', { ctrlKey: true, shiftKey: true }), false)).toBe('everywhere')
    expect(paletteShortcutKind(key('k', { metaKey: true }), true)).toBe('plain')
    expect(paletteShortcutKind(key('k'), false)).toBeNull()
    expect(paletteShortcutKind(key('j', { ctrlKey: true }), false)).toBeNull()
  })

  it('leaves plain Ctrl+K to the workflow builder while the palette is closed', () => {
    expect(shouldTogglePalette('plain', { builderActive: false })).toBe(true)
    expect(shouldTogglePalette('plain', { builderActive: true })).toBe(false)
    expect(shouldTogglePalette('plain', { builderActive: true, paletteOpen: true })).toBe(true)
    expect(shouldTogglePalette('everywhere', { builderActive: true })).toBe(true)
    expect(shouldTogglePalette(null)).toBe(false)
  })

  it('recognises save, search and help', () => {
    expect(isSaveShortcut(key('s', { ctrlKey: true }), false)).toBe(true)
    expect(isSaveShortcut(key('s', { ctrlKey: true, shiftKey: true }), false)).toBe(false)
    expect(isSearchShortcut(key('/'))).toBe(true)
    expect(isSearchShortcut(key('/', { ctrlKey: true }))).toBe(false)
    expect(isHelpShortcut(key('?', { shiftKey: true }))).toBe(true)
    expect(isHelpShortcut(key('?', { metaKey: true }))).toBe(false)
  })
})

describe('isEditableTarget', () => {
  const el = (tagName, extra = {}) => ({ tagName, getAttribute: (name) => extra.attrs?.[name] ?? null, closest: () => extra.inside ?? null, ...extra })

  it('counts text fields, selects and editable content', () => {
    expect(isEditableTarget(el('INPUT', { type: 'text' }))).toBe(true)
    expect(isEditableTarget(el('input', { type: 'search' }))).toBe(true)
    expect(isEditableTarget(el('TEXTAREA'))).toBe(true)
    expect(isEditableTarget(el('SELECT'))).toBe(true)
    expect(isEditableTarget(el('DIV', { isContentEditable: true }))).toBe(true)
    expect(isEditableTarget(el('SPAN', { inside: {} }))).toBe(true)
    expect(isEditableTarget(el('DIV', { attrs: { role: 'textbox' } }))).toBe(true)
  })

  it('does not count buttons, checkboxes or the page', () => {
    expect(isEditableTarget(el('INPUT', { type: 'checkbox' }))).toBe(false)
    expect(isEditableTarget(el('BUTTON'))).toBe(false)
    expect(isEditableTarget(el('BODY'))).toBe(false)
    expect(isEditableTarget(null)).toBe(false)
  })
})

describe('createSequenceTracker', () => {
  const clock = () => {
    let time = 0
    return { now: () => time, advance: (ms) => { time += ms } }
  }

  it('goes to a page for g then a letter in time', () => {
    const c = clock()
    const tracker = createSequenceTracker({ now: c.now })
    expect(tracker.press('g')).toEqual({ type: 'pending' })
    expect(tracker.pending).toBe(true)
    c.advance(400)
    expect(tracker.press('j')).toEqual({ type: 'go', to: '/jobs' })
    expect(tracker.pending).toBe(false)
  })

  it('knows every target', () => {
    for (const [letter, to] of Object.entries(GO_TARGETS)) {
      const tracker = createSequenceTracker({ now: () => 0 })
      tracker.press('g')
      expect(tracker.press(letter.toUpperCase())).toEqual({ type: 'go', to })
    }
  })

  it('forgets a g that waited too long', () => {
    const c = clock()
    const tracker = createSequenceTracker({ now: c.now, timeout: 1000 })
    tracker.press('g')
    c.advance(1001)
    expect(tracker.press('j')).toBeNull()
  })

  it('starts over on another key and after a reset', () => {
    const tracker = createSequenceTracker({ now: () => 0 })
    tracker.press('g')
    expect(tracker.press('x')).toBeNull()
    expect(tracker.press('j')).toBeNull()
    tracker.press('g')
    tracker.reset()
    expect(tracker.press('w')).toBeNull()
  })

  it('treats g g as a new start', () => {
    const tracker = createSequenceTracker({ now: () => 0 })
    tracker.press('g')
    expect(tracker.press('g')).toEqual({ type: 'pending' })
    expect(tracker.press('d')).toEqual({ type: 'go', to: '/dashboard' })
  })

  it('ignores letters without a g', () => {
    const tracker = createSequenceTracker({ now: () => 0 })
    expect(tracker.press('j')).toBeNull()
    expect(tracker.press(undefined)).toBeNull()
  })
})

describe('moveIndex', () => {
  it('wraps at both ends', () => {
    expect(moveIndex(0, 1, 3)).toBe(1)
    expect(moveIndex(2, 1, 3)).toBe(0)
    expect(moveIndex(0, -1, 3)).toBe(2)
  })

  it('starts from the right end without a selection and has none without items', () => {
    expect(moveIndex(-1, 1, 3)).toBe(0)
    expect(moveIndex(-1, -1, 3)).toBe(2)
    expect(moveIndex(0, 1, 0)).toBe(-1)
  })
})

describe('SHORTCUT_GROUPS', () => {
  it('gives every shortcut an id and at least one combo', () => {
    const ids = SHORTCUT_GROUPS.flatMap(g => g.shortcuts.map(s => s.id))
    expect(new Set(ids).size).toBe(ids.length)
    for (const group of SHORTCUT_GROUPS) {
      for (const shortcut of group.shortcuts) expect(shortcut.combos.length).toBeGreaterThan(0)
    }
  })
})

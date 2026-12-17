/*
 * The keyboard shortcuts of the panel and the pure logic behind them: which key a press is, whether
 * the focus is in a field, and the two-key "g then x" sequences. The hook that listens to the
 * keyboard (hooks/useGlobalShortcuts) and the help dialog both read from here.
 */

/** Where "g" followed by a letter goes. */
export const GO_TARGETS = {
  d: '/dashboard',
  j: '/jobs',
  w: '/workflows',
  r: '/executions',
  s: '/settings',
}

/** How long the second key of a sequence may wait, in milliseconds. */
export const SEQUENCE_TIMEOUT_MS = 1000

/**
 * The shortcuts the help dialog lists, grouped. Each shortcut has one or more `combos` (keys pressed
 * together; any combo works) and, for a sequence, `then` (keys pressed after). "mod" is ⌘ on a Mac
 * and Ctrl elsewhere.
 */
export const SHORTCUT_GROUPS = [
  {
    id: 'general',
    shortcuts: [
      { id: 'paletteEverywhere', combos: [['mod', 'Shift', 'K']] },
      { id: 'palette', combos: [['mod', 'K']] },
      { id: 'search', combos: [['/']] },
      { id: 'help', combos: [['?']] },
      { id: 'close', combos: [['Esc']] },
    ],
  },
  {
    id: 'navigation',
    shortcuts: Object.entries(GO_TARGETS).map(([key, to]) => ({ id: `go.${key}`, combos: [['G']], then: [key.toUpperCase()], to })),
  },
  {
    id: 'palette',
    shortcuts: [
      { id: 'paletteMove', combos: [['↑'], ['↓']] },
      { id: 'paletteOpen', combos: [['Enter']] },
      { id: 'paletteNewTab', combos: [['mod', 'Enter']] },
    ],
  },
  {
    // The builder's own keys (pages/Workflows/WorkflowBuilder); listed here, handled there.
    id: 'builder',
    shortcuts: [
      { id: 'builderAddStep', combos: [['mod', 'K']] },
      { id: 'builderSave', combos: [['mod', 'S']] },
      { id: 'builderUndo', combos: [['mod', 'Z']] },
      { id: 'builderRedo', combos: [['mod', 'Shift', 'Z'], ['mod', 'Y']] },
      { id: 'builderCopy', combos: [['mod', 'C']] },
      { id: 'builderPaste', combos: [['mod', 'V']] },
      { id: 'builderDuplicate', combos: [['mod', 'D']] },
      { id: 'builderEditNote', combos: [['Enter']] },
      { id: 'builderDelete', combos: [['Delete'], ['Backspace']] },
    ],
  },
]

/** True on macOS and iOS, where ⌘ takes the place of Ctrl. */
export function isMacPlatform(nav = globalThis.navigator) {
  if (!nav) return false
  const platform = nav.userAgentData?.platform || nav.platform || nav.userAgent || ''
  return /mac|iphone|ipad|ipod/i.test(platform)
}

/** The text of a key for the user: "mod" becomes ⌘ or Ctrl. */
export function keyLabel(key, mac) {
  if (key === 'mod') return mac ? '⌘' : 'Ctrl'
  if (key === 'Shift' && mac) return '⇧'
  return key
}

/** A short hint such as "Ctrl+Shift+K" or "⌘⇧K". */
export function formatShortcut(keys, mac) {
  const labels = keys.map(key => keyLabel(key, mac))
  return mac ? labels.join('') : labels.join('+')
}

/** The platform's command key is down (⌘ on a Mac, Ctrl elsewhere), without Alt. */
export function hasModifier(event, mac) {
  if (!event || event.altKey) return false
  return mac ? !!event.metaKey : !!event.ctrlKey
}

const anyModifier = (event) => !!(event.ctrlKey || event.metaKey || event.altKey)

/**
 * Which palette shortcut a key press is: "everywhere" for Ctrl+Shift+K (⌘⇧K), which opens the
 * palette on every page; "plain" for Ctrl+K (⌘K), which the workflow builder keeps for its own
 * add-step panel; null for anything else.
 */
export function paletteShortcutKind(event, mac) {
  if (!hasModifier(event, mac) || String(event.key).toLowerCase() !== 'k') return null
  return event.shiftKey ? 'everywhere' : 'plain'
}

/** Should this key press open or close the palette? Plain Ctrl+K belongs to the builder while it is on screen and the palette is closed. */
export function shouldTogglePalette(kind, { builderActive = false, paletteOpen = false } = {}) {
  if (kind === 'everywhere') return true
  if (kind === 'plain') return paletteOpen || !builderActive
  return false
}

/** "/" without a modifier: focuses the page's search box. */
export function isSearchShortcut(event) {
  return event?.key === '/' && !anyModifier(event)
}

/** "?" (Shift+/): opens the list of shortcuts. */
export function isHelpShortcut(event) {
  return event?.key === '?' && !anyModifier(event)
}

/** Ctrl+S (⌘S on a Mac). */
export function isSaveShortcut(event, mac) {
  return hasModifier(event, mac) && !event.shiftKey && String(event.key).toLowerCase() === 's'
}

const TEXT_INPUT_TYPES = new Set(['', 'text', 'search', 'email', 'url', 'tel', 'password', 'number', 'date', 'datetime-local', 'month', 'time', 'week'])

/**
 * True when a key press belongs to a field: a text input, textarea, select or editable content
 * (a code editor). Works with any element-like object, so it can be tested without a DOM.
 */
export function isEditableTarget(target) {
  if (!target || typeof target !== 'object') return false

  const tag = String(target.tagName || '').toUpperCase()

  if (tag === 'TEXTAREA' || tag === 'SELECT') return true
  if (tag === 'INPUT') return TEXT_INPUT_TYPES.has(String(target.type ?? '').toLowerCase())
  if (target.isContentEditable) return true

  const role = typeof target.getAttribute === 'function' ? target.getAttribute('role') : null
  if (role === 'textbox' || role === 'combobox' || role === 'searchbox') return true

  return typeof target.closest === 'function' && !!target.closest('[contenteditable=""], [contenteditable="true"]')
}

/**
 * Follows "g then x" sequences. `press(key)` answers:
 * - `{ type: 'pending' }` after "g", waiting for the second key,
 * - `{ type: 'go', to }` when the second key names a page in time,
 * - `null` for anything else (the sequence starts over).
 */
export function createSequenceTracker({ timeout = SEQUENCE_TIMEOUT_MS, now = () => Date.now(), targets = GO_TARGETS } = {}) {
  let startedAt = null

  return {
    press(key) {
      const k = String(key ?? '').toLowerCase()
      const waiting = startedAt !== null && now() - startedAt <= timeout

      if (waiting) {
        startedAt = null
        if (Object.prototype.hasOwnProperty.call(targets, k)) return { type: 'go', to: targets[k] }
        if (k !== 'g') return null
      }

      if (k === 'g') {
        startedAt = now()
        return { type: 'pending' }
      }

      startedAt = null
      return null
    },
    reset() {
      startedAt = null
    },
    get pending() {
      return startedAt !== null && now() - startedAt <= timeout
    },
  }
}

/** The next selected index when moving by `delta` through `count` items; wraps around at both ends. */
export function moveIndex(index, delta, count) {
  if (!count) return -1
  if (index < 0) return delta > 0 ? 0 : count - 1
  return (((index + delta) % count) + count) % count
}

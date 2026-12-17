/**
 * Reads the screen for the guided tour: the elements the user can use now, each with an id for this read, and a short
 * summary of the page. In tagged mode only elements with a data-tour name are listed; in untagged mode every visible
 * control is, named by its role, label and text. The assistant panel and the tour itself are left out. Personal data in
 * labels is masked before it leaves the browser.
 */

export const TOUR_START_EVENT = 'fulow:tour-start'
export const WORKFLOW_SAVED_EVENT = 'fulow:workflow-saved'

const MAX_ELEMENTS = 120
const CONTROLS = [
  'a[href]', 'button', 'input:not([type=hidden])', 'select', 'textarea', 'summary',
  '[role=button]', '[role=link]', '[role=option]', '[role=tab]', '[role=menuitem]', '[role=checkbox]', '[role=switch]',
  '[role=combobox]', '[contenteditable=true]'
].join(',')
const EXCLUDED = '.as-dock-host, .tour-root, .mv-select-panel[data-tour-ignore]'
// Only modal dialogs block the page; a side panel with role=dialog (the step palette) does not.
const DIALOGS = '[aria-modal=true], [role=alertdialog], .modal-overlay, dialog[open]'
// Untagged mode reads the content area and the main navigation only: the header, footers and side panels of
// other features would double the list without helping the step.
const UNTAGGED_SCOPE = 'main, nav.sidebar a[href]'
const MAX_UNTAGGED = 60

/**
 * What stops the current goal, as a page reports it: for the workflow builder, everything that stops saving, from
 * the same check the Save button runs. Keyed by the page, so a page that goes away takes its list with it.
 */
const requirements = new Map()

/** Sets (or, with an empty list, clears) what a page says is still missing. */
export const setTourRequirements = (key, list) => {
  if (list?.length) requirements.set(key, list)
  else requirements.delete(key)
}

/** Masks e-mail addresses, long numbers, ids and tokens. */
export const maskPersonal = (text) => (text || '')
  .replace(/[\w.+-]+@[\w-]+(\.[\w-]+)+/g, '[email]')
  .replace(/\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b/gi, '[id]')
  .replace(/\+?\d[\d\s-]{6,}\d/g, '[number]')
  .replace(/\b[A-Za-z0-9_-]{32,}\b/g, '[token]')

const clean = (text, length = 80) => maskPersonal((text || '').replace(/\s+/g, ' ').trim()).slice(0, length)

const isVisible = (el) => {
  const rect = el.getBoundingClientRect()
  if (rect.width < 2 || rect.height < 2) return false
  if (rect.bottom < 0 || rect.right < 0 || rect.top > window.innerHeight || rect.left > window.innerWidth) return false
  const style = window.getComputedStyle(el)
  return style.visibility !== 'hidden' && style.display !== 'none' && Number(style.opacity) > 0.05
}

const roleOf = (el) => {
  const role = el.getAttribute('role')
  if (role) return role
  const tag = el.tagName.toLowerCase()
  if (tag === 'a') return 'link'
  if (tag === 'input') return `input:${el.type || 'text'}`
  if (tag === 'summary') return 'button'
  return tag
}

const labelOf = (el) => {
  const aria = el.getAttribute('aria-label')
  const labelledBy = el.getAttribute('aria-labelledby')
  const byId = labelledBy ? labelledBy.split(' ').map(id => document.getElementById(id)?.textContent || '').join(' ') : ''
  const forLabel = el.id ? document.querySelector(`label[for="${CSS.escape(el.id)}"]`)?.textContent : ''
  const text = ['INPUT', 'TEXTAREA', 'SELECT'].includes(el.tagName) ? '' : el.innerText
  // A field's value is the user's own text: only its placeholder and label are read.
  const placeholder = el.getAttribute('placeholder')
  const parts = [aria, byId, forLabel, text, placeholder, el.getAttribute('title')].map(p => clean(p, 80)).filter(Boolean)
  return [...new Set(parts)].join(' · ').slice(0, 120)
}

/** The dialog in front, if one is open: everything behind it cannot be used until it is closed or answered. */
const frontDialog = () => {
  const open = [...document.querySelectorAll(DIALOGS)].filter(d => !d.closest(EXCLUDED) && !d.parentElement?.closest(DIALOGS) && isVisible(d))
  return open[open.length - 1] ?? null
}

const stateOf = (dialog) => {
  const parts = []
  if (dialog) {
    const title = dialog.getAttribute('aria-label') || dialog.querySelector('h1, h2, h3, .modal-title')?.textContent
    const body = dialog.querySelector('.modal-body, [class*=body], p')?.textContent
    parts.push(`BLOCKING dialog in front: ${clean(title, 60) || 'untitled'}${body ? ` - ${clean(body, 200)}` : ''}. Only its controls are listed; it must be closed or answered first`)
  }
  // Marks a page sets for the tour, such as unsaved changes.
  document.querySelectorAll('[data-tour-state]').forEach(s => {
    if (!s.closest(EXCLUDED) && isVisible(s)) parts.push(`${s.getAttribute('data-tour-state')}: ${clean(s.textContent, 60)}`)
  })
  const headings = [...document.querySelectorAll('main h1, main h2')].filter(h => !h.closest(EXCLUDED) && isVisible(h)).slice(0, 3).map(h => clean(h.textContent, 60))
  if (headings.length) parts.push(`headings: ${headings.join(' / ')}`)
  const alerts = [...document.querySelectorAll('[role=alert], .toast, .Toastify__toast')].filter(a => !a.closest(EXCLUDED) && isVisible(a)).slice(0, 2).map(a => clean(a.textContent, 100))
  if (alerts.length) parts.push(`messages: ${alerts.join(' / ')}`)
  return parts.join('; ')
}

/**
 * Reads the screen. Returns what the server gets and the map from each id to its element, to point at.
 * @param {'tagged'|'untagged'} mode
 */
export function readScreen(mode) {
  const started = performance.now()
  const seen = new Set()
  const found = []

  const add = (el) => {
    if (seen.has(el) || el.closest(EXCLUDED) || !isVisible(el)) return
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') return
    seen.add(el)
    found.push(el)
  }

  // A dialog in front hides the page: only its own controls can be used, in either mode.
  const dialog = frontDialog()
  const within = (el) => !dialog || dialog.contains(el)

  if (mode === 'untagged') {
    // Untagged mode gets no help from tags: every control of the content area and the navigation links.
    const scopes = dialog ? [dialog] : [...document.querySelectorAll(UNTAGGED_SCOPE)]
    scopes.forEach(scope => (scope.matches(CONTROLS) ? [scope] : scope.querySelectorAll(CONTROLS)).forEach(add))
  } else {
    document.querySelectorAll('[data-tour]').forEach(el => within(el) && add(el))
    // A tour scope (a step's fields) lists its controls without a tag of their own.
    document.querySelectorAll('[data-tour-scope]').forEach(scope => within(scope) && scope.querySelectorAll(CONTROLS).forEach(add))
    // A dialog's own buttons are rarely tagged: they are listed as they are, so the dialog can be answered.
    if (dialog) dialog.querySelectorAll(CONTROLS).forEach(add)
  }

  const map = new Map()
  const elements = []

  for (const el of found.slice(0, mode === 'untagged' ? MAX_UNTAGGED : MAX_ELEMENTS)) {
    const id = `e${elements.length + 1}`
    let label = labelOf(el)
    // Whether a field is filled, never what it holds: the tour must know a name was typed.
    if (el.matches('input:not([type=checkbox]):not([type=radio]), textarea')) label = `${label} (${el.value ? 'filled' : 'empty'})`
    const tour = el.getAttribute('data-tour') || (el.closest('[data-tour-scope]') ? `${el.closest('[data-tour-scope]').getAttribute('data-tour-scope')}.field` : null)
    if (!label && !tour) continue
    map.set(id, el)
    elements.push({ id, role: roleOf(el), label, tour: mode === 'tagged' ? tour : null })
  }

  return {
    route: window.location.pathname,
    title: clean(document.title, 120),
    state: stateOf(dialog),
    unmet: [...requirements.values()].flat().map(r => clean(r, 160)).slice(0, 10),
    elements,
    map,
    ms: Math.round(performance.now() - started)
  }
}

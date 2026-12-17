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

const stateOf = () => {
  const parts = []
  document.querySelectorAll('[role=dialog], .modal, dialog[open]').forEach(d => {
    if (d.closest(EXCLUDED) || !isVisible(d)) return
    const title = d.getAttribute('aria-label') || d.querySelector('h1, h2, h3')?.textContent
    const body = d.querySelector('.modal-body, [class*=body], p')?.textContent
    parts.push(`dialog open: ${clean(title, 60) || 'untitled'}${body ? ` - ${clean(body, 200)}` : ''}`)
  })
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

  // Tagged elements come first in both modes; untagged mode adds every other control after them.
  document.querySelectorAll('[data-tour]').forEach(add)
  if (mode === 'untagged') document.querySelectorAll(CONTROLS).forEach(add)

  const map = new Map()
  const elements = []

  for (const el of found.slice(0, MAX_ELEMENTS)) {
    const id = `e${elements.length + 1}`
    let label = labelOf(el)
    // Whether a field is filled, never what it holds: the tour must know a name was typed.
    if (el.matches('input:not([type=checkbox]):not([type=radio]), textarea')) label = `${label} (${el.value ? 'filled' : 'empty'})`
    const tour = el.getAttribute('data-tour') || null
    if (!label && !tour) continue
    map.set(id, el)
    elements.push({ id, role: roleOf(el), label, tour: mode === 'tagged' ? tour : null })
  }

  return {
    route: window.location.pathname,
    title: clean(document.title, 120),
    state: stateOf(),
    elements,
    map,
    ms: Math.round(performance.now() - started)
  }
}

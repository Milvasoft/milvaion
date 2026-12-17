/**
 * The frame of a code component. The author's HTML runs in an iframe with `sandbox="allow-scripts ..."` and without
 * `allow-same-origin`: its origin is opaque, so it cannot read the page, its storage, its cookies or the visitor's
 * session, and it cannot navigate the page. It talks to the page only through `window.fulow`, a small bridge over
 * postMessage that this file puts in the frame before the author's code.
 */

/** What the frame may do. No allow-same-origin and no top navigation: see above. */
export const FRAME_SANDBOX = 'allow-scripts allow-forms allow-popups allow-modals allow-downloads'

export const MIN_HEIGHT = 40
export const MAX_HEIGHT = 2000
export const AUTO_HEIGHT = 120

/** Marks the messages of the bridge among others a page may get. */
export const BRIDGE = 'fulow-app-frame'

/** A height the page accepts from the frame or from the settings. */
export const clampHeight = (value) => {
  const n = Number(value)

  return Number.isFinite(n) ? Math.max(MIN_HEIGHT, Math.min(MAX_HEIGHT, Math.ceil(n))) : AUTO_HEIGHT
}

/** The bridge, run in the frame before the author's code. Kept small and without dependencies. */
export const BRIDGE_SCRIPT = `(() => {
  const TAG = '${BRIDGE}'
  const listeners = []
  const waiting = new Map()
  let data
  let hasData = false
  let seq = 0
  const send = (message) => parent.postMessage({ ...message, [TAG]: 1 }, '*')
  const offset = window.__fulowLineOffset || 0
  const text = (value) => {
    if (typeof value === 'string') return value
    if (value instanceof Error) return value.message
    try { return JSON.stringify(value) } catch { return String(value) }
  }

  for (const level of ['log', 'info', 'warn', 'error']) {
    const original = console[level].bind(console)
    console[level] = (...args) => {
      original(...args)
      try { send({ type: 'log', level, text: args.map(text).join(' ').slice(0, 4000) }) } catch { /* not cloneable */ }
    }
  }

  addEventListener('error', (event) => {
    const line = event.lineno ? ' (line ' + Math.max(1, event.lineno - offset) + ')' : ''
    send({ type: 'log', level: 'error', text: (event.message || 'Error') + line })
  })
  addEventListener('unhandledrejection', (event) => {
    send({ type: 'log', level: 'error', text: 'Unhandled: ' + text(event.reason) })
  })

  addEventListener('message', (event) => {
    const m = event.data
    if (event.source !== parent || !m || m[TAG] !== 1) return
    if (m.type === 'data') {
      data = m.data
      hasData = true
      for (const listener of listeners) {
        try { listener(data) } catch (error) { console.error(error) }
      }
    } else if (m.type === 'result') {
      const w = waiting.get(m.id)
      if (!w) return
      waiting.delete(m.id)
      if (m.error) w.reject(new Error(m.error))
      else w.resolve(m.result)
    }
  })

  window.fulow = Object.freeze({
    get data() { return data },
    onData(listener) {
      if (typeof listener !== 'function') return
      listeners.push(listener)
      if (hasData) listener(data)
    },
    run(action, input) {
      if (typeof action !== 'string') { input = action; action = null }
      return new Promise((resolve, reject) => {
        const id = ++seq
        waiting.set(id, { resolve, reject })
        send({ type: 'run', id, action, input: input === undefined || input === null ? {} : JSON.parse(JSON.stringify(input)) })
      })
    },
    refresh() { send({ type: 'refresh' }) },
  })

  const size = () => {
    const body = document.body
    if (!body) return
    const style = getComputedStyle(body)
    send({ type: 'height', height: Math.ceil(body.getBoundingClientRect().height + parseFloat(style.marginTop) + parseFloat(style.marginBottom)) })
  }

  addEventListener('DOMContentLoaded', () => {
    size()
    if (typeof ResizeObserver === 'function') new ResizeObserver(size).observe(document.body)
  })
  addEventListener('load', size)
  send({ type: 'ready' })
})()`

/** Keeps text from closing the element it is written in. */
const safeInStyle = (text) => String(text ?? '').replace(/<\/style/gi, '<\\/style')

/**
 * The document of the frame: the page's colours as CSS variables, a plain base style, the bridge, then the author's
 * HTML as the body. `colors` are CSS values read from the page (text, muted, background, surface, border, accent).
 */
export function frameDocument(code, colors = {}) {
  const vars = Object.entries(colors)
    .filter(([, value]) => typeof value === 'string' && value.trim() && !/[;{}<>]/.test(value))
    .map(([name, value]) => `--fulow-${name}: ${value.trim()};`)
    .join(' ')

  const head = '<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">'
    + '<base target="_blank">'
    + `<style>${safeInStyle(`:root { color-scheme: light dark; ${vars} }
html, body { margin: 0; padding: 0; background: transparent; }
body { display: flow-root; color: var(--fulow-text, inherit); font: 14px/1.5 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; }
a { color: var(--fulow-accent, inherit); }`)}</style>`
    + `<script>${BRIDGE_SCRIPT}</script>`
    + '</head><body>'

  // Errors name the line of the author's code, not of this document.
  const offset = head.split('\n').length - 1

  return head.replace('<script>', `<script>window.__fulowLineOffset=${offset};`) + `${code ?? ''}</body></html>`
}

/** A message the frame sent through the bridge, or null for anything else. */
export function bridgeMessage(event, frameWindow) {
  const m = event?.data

  if (!frameWindow || event.source !== frameWindow || !m || typeof m !== 'object' || m[BRIDGE] !== 1) return null
  if (!['ready', 'run', 'refresh', 'height', 'log'].includes(m.type)) return null

  return m
}

/** Posts a message of the bridge to the frame. Its origin is opaque, so the target is '*'; the data is the frame's own. */
export function postToFrame(frameWindow, message) {
  frameWindow?.postMessage({ ...message, [BRIDGE]: 1 }, '*')
}

/** The page's colours for the frame, read from the CSS variables of the page. */
export function pageColors(element = typeof document !== 'undefined' ? document.documentElement : null) {
  if (!element || typeof getComputedStyle !== 'function') return {}

  const style = getComputedStyle(element)
  const read = (name) => style.getPropertyValue(name).trim()

  return {
    text: read('--text-primary'),
    muted: read('--text-secondary'),
    background: read('--bg-primary'),
    surface: read('--bg-card'),
    border: read('--border-color'),
    accent: read('--accent-color'),
  }
}

/** Completions of the bridge in the code editor, with the actions of the component. */
export function bridgeCompletions(actions = []) {
  return [
    { label: 'fulow.onData', type: 'function', detail: '(data => …)', info: 'Gets the data of the source chosen in the settings, now and after every refresh.', apply: 'fulow.onData((data) => {\n  \n})' },
    { label: 'fulow.data', type: 'property', info: 'The latest data of the source.' },
    { label: 'fulow.run', type: 'function', detail: '(input)', info: "Starts the component's workflow with the input and gives its result.", apply: 'await fulow.run({})' },
    { label: 'fulow.refresh', type: 'function', detail: '()', info: 'Reads the data of the source again.', apply: 'fulow.refresh()' },
    ...actions.filter(a => a?.name).map(a => ({
      label: `fulow.run('${a.name}')`, type: 'function', detail: '(action, input)', info: `Starts the action ${a.name} and gives its result.`, apply: `await fulow.run('${a.name}', {})`,
    })),
  ]
}

/** Starts for a code component, picked in the settings. */
export const CODE_TEMPLATES = {
  blank: '<div id="app"></div>\n\n<script>\n  const app = document.getElementById(\'app\')\n</script>\n',
  table: `<style>
  table { width: 100%; border-collapse: collapse; }
  th, td { padding: 6px 10px; text-align: left; border-bottom: 1px solid var(--fulow-border, #ddd); }
  th { color: var(--fulow-muted, #666); font-weight: 600; }
</style>

<input id="filter" placeholder="Filter…" style="margin-bottom: 8px; padding: 6px 8px; width: 240px;">
<table><thead id="head"></thead><tbody id="rows"></tbody></table>

<script>
  let rows = []
  const esc = (v) => String(v ?? '').replace(/[&<>"]/g, (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[ch])
  const render = () => {
    const word = document.getElementById('filter').value.toLowerCase()
    const shown = rows.filter((r) => JSON.stringify(r).toLowerCase().includes(word))
    const columns = [...new Set(rows.flatMap((r) => Object.keys(r)))]
    document.getElementById('head').innerHTML = '<tr>' + columns.map((c) => '<th>' + esc(c) + '</th>').join('') + '</tr>'
    document.getElementById('rows').innerHTML = shown
      .map((r) => '<tr>' + columns.map((c) => '<td>' + esc(typeof r[c] === 'object' ? JSON.stringify(r[c]) : r[c]) + '</td>').join('') + '</tr>')
      .join('')
  }
  document.getElementById('filter').addEventListener('input', render)
  // Choose the data in the settings: the latest run of a workflow, a key/value value, or another component.
  fulow.onData((data) => {
    rows = Array.isArray(data) ? data : data ? [data] : []
    render()
  })
</script>
`,
  form: `<form id="form">
  <label>Name <input name="name" required></label>
  <label>E-mail <input name="email" type="email" required></label>
  <button>Send</button>
</form>
<pre id="result"></pre>

<style>
  form { display: grid; gap: 8px; max-width: 360px; }
  label { display: grid; gap: 4px; }
</style>

<script>
  // Choose the workflow in the settings; the form fields become its input.
  document.getElementById('form').addEventListener('submit', async (event) => {
    event.preventDefault()
    const out = document.getElementById('result')
    out.textContent = 'Running…'
    try {
      const result = await fulow.run(Object.fromEntries(new FormData(event.target)))
      out.textContent = JSON.stringify(result, null, 2)
    } catch (error) {
      out.textContent = error.message
    }
  })
</script>
`,
  chart: `<canvas id="chart" height="120"></canvas>

<script src="https://cdn.jsdelivr.net/npm/chart.js@4"></script>
<script>
  // Choose the data in the settings: a list of objects with a label and a value.
  let chart
  fulow.onData((data) => {
    const rows = Array.isArray(data) ? data : []
    chart?.destroy()
    chart = new Chart(document.getElementById('chart'), {
      type: 'bar',
      data: {
        labels: rows.map((r) => r.label ?? r.name ?? r.date),
        datasets: [{ label: 'Value', data: rows.map((r) => r.value ?? r.count ?? r.total) }],
      },
    })
  })
</script>
`,
}

/** A start for a new code component that shows how the bridge is used. */
export const STARTER_CODE = `<div id="out">Hello from your code.</div>

<script>
  // fulow.onData(data => …) gets the data of the source chosen in the settings.
  // await fulow.run({ ... }) starts the workflow chosen in the settings and gives its result.
  fulow.onData(data => {
    document.getElementById('out').textContent = JSON.stringify(data, null, 2)
  })
</script>
`

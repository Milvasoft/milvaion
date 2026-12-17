import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { t as translate } from '../i18n'
import { formatNumber } from '../i18n/format'

/**
 * The two read views of `JsonView` for documents too large to put in the page at once.
 *
 * Only the rows in view exist as elements. Arrays and objects with more than a hundred members
 * are divided into chunks that open on their own, so a list of fifty thousand items is five
 * hundred lines until one of them is opened.
 */

const ROW_HEIGHT = 22
const OVERSCAN = 12
const CHUNK = 100
const INITIAL_DEPTH = 2
const MAX_STRING = 400
const MAX_LINE = 240

/** Rows per part of the raw view; browsers stop laying out elements beyond some height. */
const PART_LINES = 200000

/** Hits opened by a search. */
const MAX_HITS = 500

const SEPARATOR = '\u001f'

const isLong = (value) => typeof value === 'string' && value.length > MAX_STRING
const isContainer = (value) => value !== null && typeof value === 'object'

/* ── Window ──────────────────────────────────────────────────────────────── */

function VirtualRows({ count, maxHeight, className, renderRow }) {
  const [scrollTop, setScrollTop] = useState(0)

  const height = Math.min(maxHeight, count * ROW_HEIGHT + 16)
  const first = Math.max(0, Math.floor(scrollTop / ROW_HEIGHT) - OVERSCAN)
  const last = Math.min(count, Math.ceil((scrollTop + height) / ROW_HEIGHT) + OVERSCAN)

  const rows = []

  for (let index = first; index < last; index++) {
    rows.push(
      <div key={index} className="mvj-vrow" style={{ top: index * ROW_HEIGHT, height: ROW_HEIGHT }}>
        {renderRow(index)}
      </div>
    )
  }

  return (
    <div
      className={`mvj-body mvj-virtual ${className}`}
      style={{ height, maxHeight }}
      onScroll={e => setScrollTop(e.currentTarget.scrollTop)}
    >
      <div className="mvj-vspace" style={{ height: count * ROW_HEIGHT }}>{rows}</div>
    </div>
  )
}

/* ── Tree ────────────────────────────────────────────────────────────────── */

const keysOf = (value) => Array.isArray(value) ? null : Object.keys(value)
const sizeOf = (value, keys) => keys ? keys.length : value.length
const childId = (id, key) => `${id}${SEPARATOR}${key}`
const chunkId = (id, start) => `${id}${SEPARATOR}${SEPARATOR}${start}`

/** Ids of the branches that have to be open for the hits to be seen. */
function findHits(root, term) {
  const open = new Set()
  let count = 0

  const walk = (value, id, ancestors) => {
    const keys = keysOf(value)
    const size = sizeOf(value, keys)
    const here = [...ancestors, id]

    for (let i = 0; i < size && count < MAX_HITS; i++) {
      const key = keys ? keys[i] : i
      const child = value[key]
      const path = size > CHUNK ? [...here, chunkId(id, i - (i % CHUNK))] : here
      const container = isContainer(child)

      const hit = (keys && String(key).toLowerCase().includes(term))
        || (!container && String(child).toLowerCase().includes(term))

      if (hit) {
        count += 1
        for (const ancestor of path) open.add(ancestor)
      }

      if (container) walk(child, childId(id, key), path)
    }
  }

  if (isContainer(root)) walk(root, '', [])

  return open
}

/** The rows currently visible, top to bottom. */
function flatten(root, isOpen) {
  const rows = []

  const visit = (value, name, id, path, depth) => {
    const container = isContainer(value)

    if (!container) {
      rows.push({ kind: 'value', value, name, path, depth, id })
      return
    }

    const keys = keysOf(value)
    const size = sizeOf(value, keys)
    const open = isOpen(id, depth)

    rows.push({ kind: 'container', value, name, path, depth, id, open, size })

    if (!open) return

    const visitRange = (start, end, childDepth) => {
      for (let i = start; i < end; i++) {
        const key = keys ? keys[i] : i
        const childPath = keys ? (path ? `${path}.${key}` : key) : `${path}[${key}]`

        visit(value[key], key, childId(id, key), childPath, childDepth)
      }
    }

    if (size <= CHUNK) {
      visitRange(0, size, depth + 1)
    } else {
      for (let start = 0; start < size; start += CHUNK) {
        const end = Math.min(start + CHUNK, size)
        const rangeId = chunkId(id, start)
        const rangeOpen = isOpen(rangeId, Infinity)

        rows.push({ kind: 'chunk', id: rangeId, depth: depth + 1, open: rangeOpen, start, end, isArray: !keys })

        if (rangeOpen) visitRange(start, end, depth + 2)
      }
    }

    rows.push({ kind: 'close', depth, text: keys ? '}' : ']' })
  }

  visit(root, undefined, '', '', 0)

  return rows
}

const summarise = (row) => {
  const array = Array.isArray(row.value)

  if (row.size === 0) return array ? '[]' : '{}'

  return array
    ? `[ ${translate('components:json.items', { count: row.size })} ]`
    : `{ ${translate('components:json.keys', { count: row.size })} }`
}

/**
 * @param {*} value Parsed document.
 * @param {string} term Lower-case search text, or empty.
 * @param {(text: string) => void} onCopy
 * @param {React.ComponentType} Scalar Draws a value, the same way the small view does.
 * @param {React.ComponentType} Highlight Draws a key with the search hit marked.
 */
export function VirtualTree({ value, term, maxHeight, onCopy, Scalar, Highlight }) {
  const { t } = useTranslation('components')
  const [toggled, setToggled] = useState(() => new Map())

  const hitBranches = useMemo(() => term ? findHits(value, term) : null, [value, term])

  // While searching the hits decide what is open; what the user had opened comes back after.
  const rows = useMemo(
    () => flatten(value, (id, depth) => hitBranches ? hitBranches.has(id) : toggled.get(id) ?? depth < INITIAL_DEPTH),
    [value, toggled, hitBranches])

  const toggle = (row) => setToggled(current => new Map(current).set(row.id, !row.open))

  const renderRow = (index) => {
    const row = rows[index]

    if (row.kind === 'close')
      return <div className="mvj-line mvj-vline" style={{ '--depth': row.depth }}><span className="mvj-close-text">{row.text}</span></div>

    return (
      <div className="mvj-line mvj-vline" style={{ '--depth': row.depth }}>
        {row.kind === 'value' ? <span className="mvj-twisty is-empty" /> : (
          <button
            type="button"
            className="mvj-twisty"
            onClick={() => toggle(row)}
            aria-expanded={row.open}
            aria-label={row.open ? t('common:actions.collapse') : t('common:actions.expand')}
            disabled={!!term}
          >
            <Icon name={row.open ? 'expand_more' : 'chevron_right'} size={15} />
          </button>
        )}

        {row.kind === 'chunk' && (
          <span className="mvj-summary">
            {row.isArray ? `[${row.start} … ${row.end - 1}]` : t('json.keyRange', { start: row.start + 1, end: row.end })}
          </span>
        )}

        {row.name !== undefined && (
          <>
            <span className="mvj-key"><Highlight text={String(row.name)} term={term} /></span>
            <span className="mvj-colon">:</span>
          </>
        )}

        {row.kind === 'container' && (
          <span className="mvj-summary">{row.open ? (Array.isArray(row.value) ? '[' : '{') : summarise(row)}</span>
        )}

        {row.kind === 'value' && (
          <span className="mvj-vvalue">
            <Scalar value={isLong(row.value) ? `${row.value.slice(0, MAX_STRING)}…` : row.value} term={term} />
            {isLong(row.value) && <span className="mvj-summary"> {t('json.characters', { count: row.value.length, formatted: formatNumber(row.value.length) })}</span>}
          </span>
        )}

        {row.kind !== 'chunk' && (
          <span className="mvj-actions">
            <button
              type="button"
              title={t('json.copyValue')}
              aria-label={t('json.copyValue')}
              onClick={() => onCopy(row.kind === 'container' ? JSON.stringify(row.value, null, 2) : String(row.value))}
            >
              <Icon name="content_copy" size={13} />
            </button>
            {row.path && (
              <button type="button" title={t('json.copyPathTitle', { path: row.path })} aria-label={t('json.copyPath')} onClick={() => onCopy(row.path)}>
                <Icon name="alternate_email" size={13} />
              </button>
            )}
          </span>
        )}
      </div>
    )
  }

  return <VirtualRows count={rows.length} maxHeight={maxHeight} className="mvj-vtree" renderRow={renderRow} />
}

/* ── Text ────────────────────────────────────────────────────────────────── */

/** Lines of the text, with very long ones broken so that no single row is huge. */
function toLines(text) {
  const lines = []

  for (const line of text.split('\n')) {
    if (line.length <= MAX_LINE) {
      lines.push(line)
      continue
    }

    for (let at = 0; at < line.length; at += MAX_LINE) lines.push(line.slice(at, at + MAX_LINE))
  }

  return lines
}

export function VirtualText({ text, maxHeight }) {
  const { t } = useTranslation('components')
  const [part, setPart] = useState(0)
  const lines = useMemo(() => toLines(text), [text])

  const parts = Math.ceil(lines.length / PART_LINES)
  const current = Math.min(part, parts - 1)
  const offset = current * PART_LINES

  return (
    <>
      {parts > 1 && (
        <div className="mvj-parts">
          <button type="button" className="mvj-tool" onClick={() => setPart(current - 1)} disabled={current === 0}>{t('common:actions.previous')}</button>
          <span>{t('json.part', { part: current + 1, total: parts })}</span>
          <button type="button" className="mvj-tool" onClick={() => setPart(current + 1)} disabled={current === parts - 1}>{t('common:actions.next')}</button>
        </div>
      )}
      <VirtualRows
        key={current}
        count={Math.min(PART_LINES, lines.length - offset)}
        maxHeight={maxHeight}
        className="mvj-vtext"
        renderRow={index => <span className="mvj-vtext-line">{lines[offset + index]}</span>}
      />
    </>
  )
}

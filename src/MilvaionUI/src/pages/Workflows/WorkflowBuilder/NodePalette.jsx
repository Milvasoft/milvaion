import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import ServiceLogo, { hasServiceLogo } from '../../../components/ServiceLogo'
import { paletteTypes } from './nodeCatalog'
import { useAppTypes } from './useAppTypes'

/** The logo of an app, or its symbol when the brand has none here (an imported connector). */
export function AppLogo({ type, size = 20 }) {
  return hasServiceLogo(type.service) ? <ServiceLogo service={type.service} size={size} /> : <Icon name={type.icon} size={size} />
}

const WIDTH = 320

/**
 * Searchable list of the nodes that can be added, grouped by category. Apps (the connectors of the
 * catalog) come last, as logo cards; picking one adds a Task step that calls the app.
 *
 * @param {{left: number, top: number}} anchor Where to open, in window coordinates.
 * @param {(type: object) => void} onPick
 * @param {() => void} onClose
 */
function NodePalette({ anchor, onPick, onClose }) {
  const { t, i18n } = useTranslation('builder')
  const [query, setQuery] = useState('')
  const [highlight, setHighlight] = useState(0)
  const [position, setPosition] = useState({ left: anchor.left, top: anchor.top })
  const panelRef = useRef(null)
  const closeRef = useRef(onClose)
  const apps = useAppTypes()

  useEffect(() => {
    closeRef.current = onClose
  })

  const matches = useMemo(() => {
    const words = query.trim().toLowerCase().split(/\s+/).filter(Boolean)

    const found = [...paletteTypes(), ...apps].filter(type => {
      const text = `${type.label} ${type.category} ${type.description} ${type.keywords}`.toLowerCase()

      return words.every(word => text.includes(word))
    })

    // A node whose name matches comes before one that only mentions the words, within its category.
    const named = (type) => words.length > 0 && words.every(word => type.label.toLowerCase().includes(word))
    const categories = [...new Set(found.map(t => t.category))]

    return categories.flatMap(category => {
      const inCategory = found.filter(t => t.category === category)

      return [...inCategory.filter(named), ...inCategory.filter(t => !named(t))]
    })
    // The catalog's texts are read in the language in use, so a change of language searches again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, i18n.language, apps])

  // Runs of one category, so that apps can be laid out as a grid of cards.
  const groups = useMemo(() => {
    const result = []

    matches.forEach((type, index) => {
      if (result.at(-1)?.category !== type.category) result.push({ category: type.category, apps: Boolean(type.app), items: [] })
      result.at(-1).items.push({ type, index })
    })

    return result
  }, [matches])

  // Never past the edge of the window.
  useLayoutEffect(() => {
    const height = panelRef.current?.offsetHeight ?? 0

    setPosition({
      left: Math.max(8, Math.min(anchor.left, window.innerWidth - WIDTH - 8)),
      top: Math.max(8, Math.min(anchor.top, window.innerHeight - height - 8)),
    })
  }, [anchor])

  useEffect(() => {
    const onMouseDown = (event) => {
      // The toolbar button closes the palette itself; closing here too would let it reopen.
      if (panelRef.current?.contains(event.target) || event.target.closest?.('.wfb-toolbar-btn--add')) return

      closeRef.current()
    }

    // Capture: the canvas stops mousedown from bubbling.
    document.addEventListener('mousedown', onMouseDown, true)

    return () => document.removeEventListener('mousedown', onMouseDown, true)
  }, [])

  const onKeyDown = (event) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault()
      setHighlight(h => Math.min(h + 1, matches.length - 1))
    } else if (event.key === 'ArrowUp') {
      event.preventDefault()
      setHighlight(h => Math.max(h - 1, 0))
    } else if (event.key === 'Enter') {
      event.preventDefault()
      if (matches[highlight]) onPick(matches[highlight])
    } else if (event.key === 'Escape') {
      event.preventDefault()
      onClose()
    }
  }

  return createPortal(
    <div
      ref={panelRef}
      className="wfb-palette"
      style={{ ...position, width: WIDTH }}
      role="dialog"
      aria-label={t('palette.title')}
      onKeyDown={onKeyDown}
    >
      <div className="wfb-palette-search">
        <Icon name="search" size={16} />
        <input
          autoFocus
          type="text"
          value={query}
          onChange={e => { setQuery(e.target.value); setHighlight(0) }}
          placeholder={t('palette.searchPlaceholder')}
          aria-label={t('palette.search')}
        />
      </div>

      <div className="wfb-palette-list" role="listbox">
        {matches.length === 0 && <div className="wfb-palette-empty">{t('palette.noMatch', { query: query.trim() })}</div>}

        {groups.map(group => (
          <div key={group.category} className={group.apps ? 'wfb-palette-group wfb-palette-group--apps' : 'wfb-palette-group'}>
            <div className="wfb-palette-category">{group.category}</div>
            <div className={group.apps ? 'wfb-palette-apps' : undefined}>
              {group.items.map(({ type, index }) => (group.apps ? (
                <button
                  key={type.id}
                  type="button"
                  role="option"
                  aria-selected={index === highlight}
                  className={`wfb-palette-app${index === highlight ? ' is-highlighted' : ''}`}
                  title={type.description}
                  onMouseEnter={() => setHighlight(index)}
                  onClick={() => onPick(type)}
                >
                  <AppLogo type={type} size={24} />
                  <span className="wfb-palette-app-name">{type.label}</span>
                </button>
              ) : (
                <button
                  key={type.id}
                  type="button"
                  role="option"
                  aria-selected={index === highlight}
                  className={`wfb-palette-item${index === highlight ? ' is-highlighted' : ''}`}
                  onMouseEnter={() => setHighlight(index)}
                  onClick={() => onPick(type)}
                >
                  <Icon name={type.icon} size={16} />
                  <span className="wfb-palette-text">
                    <span className="wfb-palette-label">{type.label}</span>
                    <span className="wfb-palette-desc">{type.description}</span>
                  </span>
                </button>
              )))}
            </div>
          </div>
        ))}
      </div>
    </div>,
    document.body
  )
}

export default NodePalette

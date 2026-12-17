import { useEffect, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import ServiceLogo, { hasServiceLogo } from '../../../components/ServiceLogo'
import useLocalStorageState from '../../../hooks/useLocalStorageState'
import { paletteTypes } from './nodeCatalog'
import { NODE_DRAG_TYPE } from './nodeDrag'
import { useAppTypes } from './useAppTypes'

/** The logo of an app, or its symbol when the brand has none here (an imported connector). */
export function AppLogo({ type, size = 20 }) {
  return hasServiceLogo(type.service) ? <ServiceLogo service={type.service} size={size} /> : <Icon name={type.icon} size={size} />
}

AppLogo.propTypes = { type: PropTypes.object.isRequired, size: PropTypes.number }

/**
 * The sections of the panel, in order, and the node types each holds (by catalog id). Apps are every
 * connector; a type not listed here goes under Core.
 */
export const SECTIONS = [
  { key: 'ai', icon: 'smart_toy', ids: ['agent', 'knowledge'] },
  { key: 'apps', icon: 'apps', apps: true },
  { key: 'data', icon: 'data_object', ids: ['sqlQuery', 'transform', 'fileRead', 'fileWrite', 'kvStore'] },
  { key: 'flow', icon: 'alt_route', ids: ['condition', 'switch', 'merge', 'forEach', 'forEachSteps', 'tryCatch', 'subWorkflow', 'delay'] },
  { key: 'core', icon: 'work', ids: ['task', 'inlineTask', 'webScrape'] },
  { key: 'human', icon: 'how_to_reg', ids: ['approval', 'waitForEvent'] },
]

/** The section a node type or an app belongs to. */
export const sectionOf = (type) => (type.app ? 'apps' : SECTIONS.find(s => s.ids?.includes(type.id))?.key ?? 'core')

const FAVORITES_KEY = 'fulow.workflow.favoriteSteps'
// Longer than the slide-out, which ends the panel first; the timer covers reduced motion.
const EXIT_FALLBACK_MS = 400

/**
 * The panel that adds a step, on the right of the canvas. It opens on its sections (AI, apps, data,
 * flow, core, human review); a section lists its steps, a search lists every match. Favorites stay on
 * top as a compact list. A step is clicked to add it (after the port it was opened from, if any) or
 * dragged onto the canvas to add it where it is dropped; a drop keeps the panel open for the next one.
 *
 * @param {(type: object) => void} onPick
 * @param {() => void} onClose
 * @param {(() => void)|null} onAddTrigger Opens the workflow's triggers, when there are any to open.
 * @param {boolean} leaving The panel is closing: it slides out, then onExited unmounts it.
 * @param {(() => void)|null} onExited
 */
function NodePalette({ onPick, onClose, onAddTrigger = null, leaving = false, onExited = null }) {
  const { t, i18n } = useTranslation('builder')
  const [query, setQuery] = useState('')
  const [section, setSection] = useState(null)
  const [favorites, setFavorites] = useLocalStorageState(FAVORITES_KEY, [])
  const panelRef = useRef(null)
  const searchRef = useRef(null)
  const closeRef = useRef(onClose)
  const apps = useAppTypes()

  useEffect(() => {
    closeRef.current = onClose
  })

  // Focus without scrolling: while the panel slides in it is still outside the canvas, and a focus that
  // scrolls would push the whole workspace sideways for a moment.
  useEffect(() => {
    searchRef.current?.focus({ preventScroll: true })
  }, [])

  // The slide-out's end unmounts the panel; with no animation (reduced motion) this timer does.
  useEffect(() => {
    if (!leaving || !onExited) return undefined
    const id = setTimeout(onExited, EXIT_FALLBACK_MS)

    return () => clearTimeout(id)
  }, [leaving, onExited])

  const all = useMemo(
    () => [...paletteTypes(), ...apps],
    // The catalog's texts are read in the language in use.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [apps, i18n.language],
  )

  const words = query.trim().toLowerCase().split(/\s+/).filter(Boolean)
  const searching = words.length > 0

  const matches = useMemo(() => {
    if (!searching) return []
    const found = all.filter(type => {
      const text = `${type.label} ${type.category} ${type.description} ${type.keywords}`.toLowerCase()

      return words.every(word => text.includes(word))
    })
    const named = (type) => words.every(word => type.label.toLowerCase().includes(word))

    return [...found.filter(named), ...found.filter(type => !named(type))]
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [all, query])

  const favoriteTypes = useMemo(
    () => (Array.isArray(favorites) ? favorites : []).map(id => all.find(type => type.id === id)).filter(Boolean),
    [favorites, all],
  )

  const isFavorite = (type) => favoriteTypes.some(f => f.id === type.id)
  const toggleFavorite = (type) => setFavorites(prev => {
    const list = Array.isArray(prev) ? prev : []

    return list.includes(type.id) ? list.filter(id => id !== type.id) : [...list, type.id]
  })

  // A click outside closes it; a drag from it does not (the drop adds the step and keeps it open).
  useEffect(() => {
    const onMouseDown = (event) => {
      if (panelRef.current?.contains(event.target) || event.target.closest?.('.wfb-toolbar-btn--add')) return
      closeRef.current()
    }
    document.addEventListener('mousedown', onMouseDown, true)

    return () => document.removeEventListener('mousedown', onMouseDown, true)
  }, [])

  const onKeyDown = (event) => {
    if (event.key === 'Escape') {
      event.preventDefault()
      if (query) setQuery('')
      else if (section) setSection(null)
      else onClose()
    } else if (event.key === 'Enter' && searching && matches[0]) {
      event.preventDefault()
      onPick(matches[0])
    }
  }

  const onDragStart = (event, type) => {
    event.dataTransfer.setData(NODE_DRAG_TYPE, type.id)
    event.dataTransfer.effectAllowed = 'copy'
  }

  const star = (type) => (
    <button
      type="button"
      className={'wfb-add-star' + (isFavorite(type) ? ' is-on' : '')}
      onClick={event => { event.stopPropagation(); toggleFavorite(type) }}
      title={t(isFavorite(type) ? 'addPanel.unfavorite' : 'addPanel.favorite')}
      aria-label={t(isFavorite(type) ? 'addPanel.unfavorite' : 'addPanel.favorite')}
      aria-pressed={isFavorite(type)}
    >
      <Icon name="star" size={16} />
    </button>
  )

  /** A step with its description, as in a section or the search. */
  const item = (type) => (
    <div
      key={type.id}
      role="option"
      aria-selected="false"
      tabIndex={0}
      draggable
      className="wfb-add-item"
      data-tour={`palette.step.${type.id}`}
      onDragStart={event => onDragStart(event, type)}
      onClick={() => onPick(type)}
      onKeyDown={event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); event.stopPropagation(); onPick(type) } }}
      title={t('addPanel.hint')}
    >
      <span className="wfb-add-item-icon">{type.app ? <AppLogo type={type} size={20} /> : <Icon name={type.icon} size={18} />}</span>
      <span className="wfb-add-item-text">
        <span className="wfb-add-item-label">{type.label}</span>
        <span className="wfb-add-item-desc">{type.description}</span>
      </span>
      {star(type)}
    </div>
  )

  const current = SECTIONS.find(s => s.key === section)
  const inSection = current ? all.filter(type => sectionOf(type) === current.key) : []

  return (
    // The class wfb-palette keeps the builder's shortcuts and undo out of the panel's inputs.
    <aside
      ref={panelRef}
      className={'wfb-palette wfb-addpanel' + (leaving ? ' is-leaving' : '')}
      aria-hidden={leaving || undefined}
      onAnimationEnd={event => { if (leaving && event.target === event.currentTarget) onExited?.() }}
      role="dialog"
      aria-label={t('addPanel.title')}
      onKeyDown={onKeyDown}
      // A drag over the panel is not a drop on the canvas behind it.
      onDragOver={event => event.stopPropagation()}
      onDrop={event => event.stopPropagation()}
    >
      <div className="wfb-addpanel-head">
        {current && !searching ? (
          <button type="button" className="wfb-addpanel-back" onClick={() => setSection(null)} aria-label={t('addPanel.back')} title={t('addPanel.back')}>
            <Icon name="arrow_back" size={18} />
          </button>
        ) : null}
        <span className="wfb-addpanel-title">{current && !searching ? t(`addPanel.sections.${current.key}.label`) : t('addPanel.title')}</span>
        <button type="button" className="wfb-addpanel-close" onClick={onClose} aria-label={t('addPanel.close')} title={t('addPanel.close')}>
          <Icon name="close" size={18} />
        </button>
      </div>

      <div className="wfb-palette-search">
        <Icon name="search" size={16} />
        <input
          ref={searchRef}
          type="text"
          value={query}
          onChange={e => setQuery(e.target.value)}
          placeholder={t('palette.searchPlaceholder')}
          aria-label={t('palette.search')}
          data-tour="palette.search"
        />
      </div>

      <div
        // A new key per page replays the page's slide: into a section from the right, back from the left.
        key={searching ? 'search' : (section ?? 'root')}
        className={'wfb-addpanel-body ' + (searching ? 'is-search' : section ? 'is-forward' : 'is-back')}
        role="listbox"
        aria-label={t('addPanel.title')}
      >
        {searching && (
          <>
            {matches.length === 0 && <div className="wfb-palette-empty">{t('palette.noMatch', { query: query.trim() })}</div>}
            {matches.map(item)}
          </>
        )}

        {!searching && !current && (
          <>
            {favoriteTypes.length > 0 && (
              <div className="wfb-add-favs">
                <div className="wfb-palette-category">{t('addPanel.favorites')}</div>
                {favoriteTypes.map(type => (
                  <div
                    key={type.id}
                    role="option"
                    aria-selected="false"
                    tabIndex={0}
                    draggable
                    className="wfb-add-fav"
                    data-tour={`palette.recent.${type.id}`}
                    onDragStart={event => onDragStart(event, type)}
                    onClick={() => onPick(type)}
                    onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); event.stopPropagation(); onPick(type) } }}
                    title={`${type.description}\n${t('addPanel.hint')}`}
                  >
                    <span className="wfb-add-fav-icon">{type.app ? <AppLogo type={type} size={16} /> : <Icon name={type.icon} size={16} />}</span>
                    <span className="wfb-add-fav-label">{type.label}</span>
                    {star(type)}
                    <Icon name="drag_indicator" size={14} className="wfb-add-grip" />
                  </div>
                ))}
              </div>
            )}

            {SECTIONS.map(s => (
              <button key={s.key} type="button" className="wfb-add-section" data-tour={`palette.section.${s.key}`} onClick={() => setSection(s.key)}>
                <span className="wfb-add-section-icon"><Icon name={s.icon} size={20} /></span>
                <span className="wfb-add-item-text">
                  <span className="wfb-add-item-label">{t(`addPanel.sections.${s.key}.label`)}</span>
                  <span className="wfb-add-item-desc">{t(`addPanel.sections.${s.key}.description`)}</span>
                </span>
                <Icon name="chevron_right" size={18} className="wfb-add-chevron" />
              </button>
            ))}

            {onAddTrigger && (
              <>
                <div className="wfb-add-divider" />
                <button type="button" className="wfb-add-section" data-tour="palette.add-trigger" onClick={onAddTrigger}>
                  <span className="wfb-add-section-icon"><Icon name="bolt" size={20} /></span>
                  <span className="wfb-add-item-text">
                    <span className="wfb-add-item-label">{t('addPanel.trigger.label')}</span>
                    <span className="wfb-add-item-desc">{t('addPanel.trigger.description')}</span>
                  </span>
                  <Icon name="chevron_right" size={18} className="wfb-add-chevron" />
                </button>
              </>
            )}

            {favoriteTypes.length === 0 && <p className="wfb-add-tip"><Icon name="star" size={14} /> {t('addPanel.favoritesHint')}</p>}
          </>
        )}

        {!searching && current && (
          current.apps ? (
            <div className="wfb-add-apps">
              {inSection.length === 0 && <div className="wfb-palette-empty">{t('addPanel.noApps')}</div>}
              {inSection.map(type => (
                <div
                  key={type.id}
                  role="option"
                  aria-selected="false"
                  tabIndex={0}
                  draggable
                  className="wfb-add-app"
                  data-tour={`palette.app.${type.id}`}
                  onDragStart={event => onDragStart(event, type)}
                  onClick={() => onPick(type)}
                  onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); event.stopPropagation(); onPick(type) } }}
                  title={`${type.description}\n${t('addPanel.hint')}`}
                >
                  <AppLogo type={type} size={28} />
                  <span className="wfb-add-app-name">{type.label}</span>
                  {star(type)}
                </div>
              ))}
            </div>
          ) : inSection.map(item)
        )}
      </div>

      <div className="wfb-addpanel-foot">{t('addPanel.hint')}</div>
    </aside>
  )
}

NodePalette.propTypes = {
  onPick: PropTypes.func.isRequired,
  onClose: PropTypes.func.isRequired,
  leaving: PropTypes.bool,
  onExited: PropTypes.func,
  onAddTrigger: PropTypes.func,
}

export default NodePalette

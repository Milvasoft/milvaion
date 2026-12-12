import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import PropTypes from 'prop-types'
import Icon from '../Icon'
import { NAV_ITEMS } from '../navItems'
import searchService from '../../services/searchService'
import { currentProjectSlug, shouldShowSwitcher } from '../../services/projectState'
import { basePath } from '../../services/runtimeConfig'
import { useProjects } from '../../contexts/ProjectContext'
import { useTheme } from '../../contexts/ThemeContext'
import { userCan } from '../../utils/permissions'
import { visibleSettingsGroups } from '../../pages/Settings/settingsSections'
import { readRecent, recordRecent } from '../../utils/recentItems'
import { COMMANDS, hasCommand, runCommand } from '../../utils/appCommands'
import { formatShortcut, hasModifier, isMacPlatform, moveIndex } from '../../utils/shortcuts'
import {
  RECORD_TYPES,
  SEARCH_DEBOUNCE_MS,
  buildSections,
  flattenSections,
  isSearchable,
  pageItems,
  recordItem,
  recordsFromResponse,
} from './paletteModel'
import './CommandPalette.css'

/** Pages outside the menu that every signed-in user can open. */
const EXTRA_PAGES = [{ to: '/profile', icon: 'account_circle', labelKey: 'layout:profile' }]

const MAC = isMacPlatform()

/**
 * The command palette (Ctrl+K, ⌘K on a Mac): one search box over the records of the project, the
 * pages of the panel and a few actions. Records are searched on the server; pages and actions are
 * matched here, on their translated names.
 */
function CommandPalette({ onClose, onShowShortcuts, showSettings = false }) {
  const { t, i18n } = useTranslation('shortcuts')
  const navigate = useNavigate()
  const projects = useProjects()
  const { toggleTheme, isDark } = useTheme()
  const baseId = useId()
  const listId = `${baseId}-list`
  const titleId = `${baseId}-title`

  const [query, setQuery] = useState('')
  const [records, setRecords] = useState([])
  const [searching, setSearching] = useState(false)
  const [searchedTerm, setSearchedTerm] = useState('')
  const [active, setActive] = useState(0)
  const [recent] = useState(() => readRecent(currentProjectSlug()))

  const inputRef = useRef(null)
  const listRef = useRef(null)
  const requestRef = useRef(0)
  const returnFocusRef = useRef(null)

  // Focus goes into the box, and back to where it was when the palette closes.
  useLayoutEffect(() => {
    returnFocusRef.current = document.activeElement
    inputRef.current?.focus()

    const previousOverflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'

    return () => {
      document.body.style.overflow = previousOverflow
      const back = returnFocusRef.current
      if (back && back.isConnected && typeof back.focus === 'function') back.focus({ preventScroll: true })
    }
  }, [])

  // The records: searched once typing pauses; an answer to an older text is dropped.
  useEffect(() => {
    const term = query.trim()
    const request = ++requestRef.current

    if (!isSearchable(term)) {
      setRecords([])
      setSearching(false)
      setSearchedTerm('')
      return undefined
    }

    setSearching(true)
    const controller = new AbortController()

    const timer = setTimeout(async () => {
      let found = []
      try {
        found = recordsFromResponse(await searchService.search(term, { limit: 5, signal: controller.signal }))
      } catch {
        // A failed search shows no records; pages and actions still work.
        found = []
      }
      if (requestRef.current !== request) return
      setRecords(found)
      setSearching(false)
      setSearchedTerm(term)
    }, SEARCH_DEBOUNCE_MS)

    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [query])

  const typeLabel = (type) => t(RECORD_TYPES[type]?.labelKey ?? 'types.record')

  // t changes with the language, so the labels are translated again.
  const pages = useMemo(() => pageItems({
    navItems: NAV_ITEMS,
    settingsGroups: showSettings ? visibleSettingsGroups(userCan) : [],
    showSettings,
    translate: (key) => i18n.t(key.includes(':') ? key : `layout:${key}`),
    extraPages: EXTRA_PAGES,
  }).map(item => ({ ...item, typeLabel: t('kinds.page') })), [showSettings, i18n, t])

  // Built when the palette opens: a command is there while the component that offers it is on screen.
  const actions = useMemo(() => {
    const list = []
    const add = (id, icon, extra) => list.push({ key: `action:${id}`, kind: 'action', icon, label: t(`actions.${id}`), typeLabel: t('kinds.action'), ...extra })

    if (hasCommand(COMMANDS.addWorkflowStep)) add('addStep', 'add_circle', { run: () => runCommand(COMMANDS.addWorkflowStep) })
    if (userCan('JobManagement.Create')) add('newJob', 'add', { url: '/jobs/new' })
    if (userCan('WorkflowManagement.Create')) add('newWorkflow', 'add', { url: '/workflows/new' })
    if (shouldShowSwitcher(projects) && hasCommand(COMMANDS.switchProject)) add('switchProject', 'swap_horiz', { run: () => runCommand(COMMANDS.switchProject) })
    add(isDark ? 'lightTheme' : 'darkTheme', isDark ? 'light_mode' : 'dark_mode', { run: () => toggleTheme() })
    if (hasCommand(COMMANDS.openAssistant)) add('openAssistant', 'smart_toy', { run: () => runCommand(COMMANDS.openAssistant) })

    return list
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the commands are read once per opening
  }, [t, isDark])

  const sections = useMemo(() => buildSections({
    query,
    recent: recent.map(record => recordItem(record, 'recent', typeLabel(record.type))),
    records: records.map(record => recordItem(record, 'records', typeLabel(record.type))),
    pages,
    actions,
  // eslint-disable-next-line react-hooks/exhaustive-deps -- typeLabel only reads t
  }), [query, recent, records, pages, actions, t])

  const items = useMemo(() => flattenSections(sections), [sections])
  const optionId = (index) => `${baseId}-option-${index}`

  // A new text starts at the top of the list; new records keep the selection inside the list.
  useEffect(() => { setActive(0) }, [query])
  useEffect(() => { setActive(index => (index < items.length ? index : 0)) }, [items.length])

  useEffect(() => {
    listRef.current?.querySelector(`[data-index="${active}"]`)?.scrollIntoView?.({ block: 'nearest' })
  }, [active])

  const choose = (item, newTab = false) => {
    if (!item) return

    if (item.kind === 'record') recordRecent(currentProjectSlug(), item.record)

    if (item.run) {
      onClose()
      // After the palette has gone, so that whatever the action opens keeps the focus.
      setTimeout(item.run, 0)
      return
    }

    if (newTab && item.url) {
      window.open(`${basePath()}${item.url}`, '_blank', 'noopener')
      onClose()
      return
    }

    onClose()
    navigate(item.url)
  }

  const onKeyDown = (event) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      setActive(index => moveIndex(index, event.key === 'ArrowDown' ? 1 : -1, items.length))
    } else if (event.key === 'Home' && event.ctrlKey) {
      event.preventDefault()
      setActive(0)
    } else if (event.key === 'End' && event.ctrlKey) {
      event.preventDefault()
      setActive(Math.max(0, items.length - 1))
    } else if (event.key === 'Enter') {
      event.preventDefault()
      choose(items[active], hasModifier(event, MAC))
    } else if (event.key === 'Escape') {
      event.preventDefault()
      onClose()
    } else if (event.key === 'Tab') {
      // The box is the only stop: Tab stays in the palette.
      event.preventDefault()
      inputRef.current?.focus()
    }
  }

  const typing = query.trim().length > 0
  const waitingForRecords = searching || (isSearchable(query) && searchedTerm !== query.trim())
  const nothingFound = typing && items.length === 0 && !waitingForRecords
  const activeItem = items[active]

  let index = -1

  return createPortal(
    <div className="modal-overlay cmdk-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="cmdk" role="dialog" aria-modal="true" aria-labelledby={titleId} onKeyDown={onKeyDown}>
        <h2 id={titleId} className="cmdk-sr-only">{t('palette.label')}</h2>

        <div className="cmdk-search">
          <Icon name="search" size={20} />
          <input
            ref={inputRef}
            type="text"
            className="cmdk-input"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder={t('palette.placeholder')}
            role="combobox"
            aria-expanded={items.length > 0}
            aria-controls={listId}
            aria-autocomplete="list"
            aria-activedescendant={activeItem ? optionId(active) : undefined}
            aria-label={t('palette.label')}
            autoComplete="off"
            autoCorrect="off"
            spellCheck={false}
            maxLength={200}
          />
          {waitingForRecords && <span className="cmdk-spinner" aria-hidden="true" />}
          <kbd className="cmdk-kbd cmdk-esc">Esc</kbd>
        </div>

        <div className="cmdk-list" id={listId} role="listbox" aria-label={t('palette.results')} ref={listRef}>
          {sections.map(section => {
            const headingId = `${baseId}-group-${section.id}`

            return (
              <div key={section.id} role="group" aria-labelledby={headingId} className="cmdk-group">
                <div id={headingId} className="cmdk-group-heading" role="presentation">{t(`sections.${section.id}`)}</div>
                {section.items.map(item => {
                  index += 1
                  const at = index
                  const selected = at === active

                  return (
                    <div
                      key={item.key}
                      id={optionId(at)}
                      data-index={at}
                      role="option"
                      aria-selected={selected}
                      className={`cmdk-option${selected ? ' is-active' : ''}`}
                      onMouseMove={() => { if (!selected) setActive(at) }}
                      onMouseDown={(e) => e.preventDefault()}
                      onClick={(e) => choose(item, hasModifier(e, MAC))}
                    >
                      <span className={`cmdk-option-icon cmdk-option-icon--${item.kind}`}><Icon name={item.icon} size={18} /></span>
                      <span className="cmdk-option-text">
                        <span className="cmdk-option-label">{item.label}</span>
                        {item.subtitle && <span className="cmdk-option-subtitle">{item.subtitle}</span>}
                      </span>
                      {item.typeLabel && <span className="cmdk-option-type">{item.typeLabel}</span>}
                      {selected && <Icon name="keyboard_return" size={16} className="cmdk-option-enter" />}
                    </div>
                  )
                })}
              </div>
            )
          })}

          {waitingForRecords && items.length === 0 && <div className="cmdk-status">{t('palette.searching')}</div>}
          {nothingFound && (
            <div className="cmdk-status cmdk-empty">
              <Icon name="search_off" size={28} />
              <span>{t('palette.noResults', { query: query.trim() })}</span>
            </div>
          )}
        </div>

        <div className="cmdk-sr-only" aria-live="polite">
          {waitingForRecords ? t('palette.searching') : typing ? t('palette.resultCount', { count: items.length }) : ''}
        </div>

        <div className="cmdk-footer">
          <span><kbd className="cmdk-kbd">↑</kbd><kbd className="cmdk-kbd">↓</kbd> {t('palette.hintMove')}</span>
          <span><kbd className="cmdk-kbd">↵</kbd> {t('palette.hintOpen')}</span>
          <span className="cmdk-footer-wide"><kbd className="cmdk-kbd">{formatShortcut(['mod', '↵'], MAC)}</kbd> {t('palette.hintNewTab')}</span>
          <button type="button" className="cmdk-footer-help" onMouseDown={(e) => e.preventDefault()} onClick={onShowShortcuts} tabIndex={-1}>
            <kbd className="cmdk-kbd">?</kbd> {t('palette.allShortcuts')}
          </button>
        </div>
      </div>
    </div>,
    document.body,
  )
}

CommandPalette.propTypes = {
  onClose: PropTypes.func.isRequired,
  onShowShortcuts: PropTypes.func.isRequired,
  showSettings: PropTypes.bool,
}

export default CommandPalette

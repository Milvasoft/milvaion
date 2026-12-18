import { useContext, useEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import { allowFieldDrop, dropPosition, fieldLabel, readFieldDrop } from './expressions'
import { FieldsContext } from './stepFields'

const WIDTH = 340

/** Searchable list of the fields of the steps before this one. */
function FieldPicker({ anchor, onPick, onClose }) {
  const { t } = useTranslation('builder')
  const sources = useContext(FieldsContext)
  const [query, setQuery] = useState('')
  const [highlight, setHighlight] = useState(0)
  const panelRef = useRef(null)
  const listRef = useRef(null)
  const closeRef = useRef(onClose)

  useEffect(() => {
    closeRef.current = onClose
  })

  const matches = useMemo(() => {
    const words = query.trim().toLowerCase().split(/\s+/).filter(Boolean)

    const all = sources.flatMap(source => source.isItem ? [
      { key: '', stepName: source.stepName, root: 'item', path: [], type: 'item' },
      ...source.fields.map(field => ({ key: '', stepName: source.stepName, root: 'item', path: field.path, type: field.format || field.type })),
      { key: '', stepName: source.stepName, root: 'index', path: [], type: 'number' },
    ] : source.isInput ? [
      { key: '', stepName: source.stepName, root: 'input', path: [], type: 'object' },
      ...source.fields.map(field => ({ key: '', stepName: source.stepName, root: 'input', path: field.path, type: field.format || field.type })),
    ] : [
      { key: source.key, stepName: source.stepName, root: 'result', path: [], type: 'result' },
      ...source.fields.map(field => ({ key: source.key, stepName: source.stepName, root: 'result', path: field.path, type: field.format || field.type })),
      { key: source.key, stepName: source.stepName, root: 'status', path: [], type: 'string' },
      { key: source.key, stepName: source.stepName, root: 'error', path: [], type: 'string' },
    ])

    return all.filter(field => {
      const text = `${field.stepName} ${field.key} ${fieldLabel(field)}`.toLowerCase()

      return words.every(word => text.includes(word))
    })
  }, [sources, query])

  useEffect(() => {
    const onMouseDown = (event) => {
      if (!panelRef.current?.contains(event.target)) closeRef.current()
    }

    document.addEventListener('mousedown', onMouseDown, true)

    return () => document.removeEventListener('mousedown', onMouseDown, true)
  }, [])

  useEffect(() => {
    listRef.current?.querySelector('.is-highlighted')?.scrollIntoView({ block: 'nearest' })
  }, [highlight])

  const onKeyDown = (event) => {
    if (event.key === 'ArrowDown') setHighlight(h => Math.min(h + 1, matches.length - 1))
    else if (event.key === 'ArrowUp') setHighlight(h => Math.max(h - 1, 0))
    else if (event.key === 'Enter' && matches[highlight]) onPick(matches[highlight])
    else if (event.key === 'Escape' || event.key === 'Tab') onClose()
    else return

    event.preventDefault()
    event.stopPropagation()
  }

  const left = Math.max(8, Math.min(anchor.left, window.innerWidth - WIDTH - 8))
  const top = Math.max(8, Math.min(anchor.bottom + 4, window.innerHeight - 340))

  return createPortal(
    <div ref={panelRef} className="wfb-palette wfb-field-picker" style={{ left, top, width: WIDTH }} role="dialog" aria-label={t('picker.title')} onKeyDown={onKeyDown}>
      <div className="wfb-palette-search">
        <Icon name="search" size={16} />
        <input
          data-tour="fields.search"
          autoFocus
          type="text"
          value={query}
          onChange={e => { setQuery(e.target.value); setHighlight(0) }}
          placeholder={t('picker.searchPlaceholder')}
          aria-label={t('picker.search')}
        />
      </div>

      <div className="wfb-palette-list" role="listbox" ref={listRef}>
        {sources.length === 0 && <div className="wfb-palette-empty">{t('data.noUpstream')}</div>}
        {sources.length > 0 && matches.length === 0 && <div className="wfb-palette-empty">{t('picker.noMatch', { query: query.trim() })}</div>}

        {matches.map((field, index) => (
          <div key={`${field.key}.${fieldLabel(field)}`}>
            {(field.key !== matches[index - 1]?.key || field.stepName !== matches[index - 1]?.stepName) && <div className="wfb-palette-category">{field.stepName}</div>}
            <button
              type="button"
              role="option"
              data-tour="fields.option"
              aria-selected={index === highlight}
              className={`wfb-palette-item${index === highlight ? ' is-highlighted' : ''}`}
              onMouseEnter={() => setHighlight(index)}
              onClick={() => onPick(field)}
            >
              <code>{fieldLabel(field)}</code>
              <em className={`wfb-schema-field-type wfb-schema-type--${field.type}`}>{field.type}</em>
            </button>
          </div>
        ))}
      </div>
    </div>,
    document.body
  )
}

/**
 * A text area fields can be put into: dropped from the input column, or picked from a list with
 * Ctrl+Space or the button.
 *
 * @param {(text: string, position: number, field: object) => string} insert The text with a
 *   field put in at a position.
 */
function FieldTextarea({ value, onChange, insert, className = 'wfb-textarea', ...rest }) {
  const { t } = useTranslation('builder')
  const areaRef = useRef(null)
  const [picker, setPicker] = useState(null)

  const open = () => {
    const rect = areaRef.current.getBoundingClientRect()

    setPicker({ anchor: { left: rect.left, bottom: rect.bottom }, position: areaRef.current.selectionEnd ?? value.length })
  }

  const put = (position, field) => {
    const next = insert(value, position, field)

    onChange(next)

    // Behind what was inserted, so that typing goes on from there.
    const caret = Math.max(0, position + next.length - value.length)

    requestAnimationFrame(() => {
      areaRef.current?.focus()
      areaRef.current?.setSelectionRange(caret, caret)
    })
  }

  const close = () => {
    setPicker(null)
    areaRef.current?.focus()
  }

  return (
    <span className="wfb-field-area">
      <textarea
        {...rest}
        ref={areaRef}
        className={className}
        value={value}
        onChange={e => onChange(e.target.value)}
        onDragOver={allowFieldDrop}
        onDrop={event => {
          const position = dropPosition(event)
          const field = readFieldDrop(event)

          if (field) put(position, field)
        }}
        onKeyDown={event => {
          if (event.code !== 'Space' || !event.ctrlKey) return

          event.preventDefault()
          open()
        }}
        spellCheck={false}
      />
      <button data-tour="fields.insert" type="button" className="wfb-field-insert" onClick={open} title={t('picker.insertShortcut')} aria-label={rest['aria-label'] ? t('picker.insertInto', { field: rest['aria-label'] }) : t('picker.insertIntoText')}>
        <Icon name="data_object" size={14} />
      </button>

      {picker && (
        <FieldPicker
          anchor={picker.anchor}
          onPick={field => {
            setPicker(null)
            put(picker.position, field)
          }}
          onClose={close}
        />
      )}
    </span>
  )
}

export default FieldTextarea

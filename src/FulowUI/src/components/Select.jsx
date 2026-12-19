import { Children, Fragment, isValidElement, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './Select.css'

const SEARCH_THRESHOLD = 9

/** Flattens <option> children, including ones inside fragments and arrays. */
function readOptions(children) {
  const options = []

  const visit = (nodes) => {
    Children.forEach(nodes, (child) => {
      if (!isValidElement(child)) return

      if (child.type === Fragment) {
        visit(child.props.children)
        return
      }

      if (child.type === 'option') {
        const label = Children.toArray(child.props.children).join('')
        const value = child.props.value !== undefined ? String(child.props.value) : label

        // data-icon (a Material icon) and data-description are optional: a richer list, such as the step types.
        options.push({ value, label, disabled: !!child.props.disabled, icon: child.props['data-icon'], description: child.props['data-description'] })
      }
    })
  }

  visit(children)

  return options
}

/**
 * Drop-in replacement for a native <select>: takes the same <option> children, `value`, `onChange`, `name`, `id`
 * and `disabled`, and calls onChange with an event-like object whose `target.value` is a string, as the browser
 * does. The list opens in a layer on top of the page, so it is not clipped by scrolling tables or modals.
 */
function Select({ id, name, value, onChange, disabled = false, className = '', style, title, placeholder, children, 'aria-label': ariaLabel, 'data-tour': dataTour, 'aria-invalid': ariaInvalid, onClick, menuWidth = 180 }) {
  const { t } = useTranslation('components')
  const options = useMemo(() => readOptions(children), [children])
  const [open, setOpen] = useState(false)
  const [query, setQuery] = useState('')
  const [highlight, setHighlight] = useState(0)
  const [position, setPosition] = useState(null)
  const controlRef = useRef(null)
  const panelRef = useRef(null)
  const searchRef = useRef(null)
  const listRef = useRef(null)

  const current = value === undefined || value === null ? '' : String(value)
  const selected = options.find(o => o.value === current)
  const searchable = options.length >= SEARCH_THRESHOLD

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase()
    return q ? options.filter(o => o.label.toLowerCase().includes(q)) : options
  }, [options, query])

  const place = useCallback(() => {
    const rect = controlRef.current?.getBoundingClientRect()
    if (!rect) return

    const listHeight = Math.min(320, (searchable ? 44 : 0) + options.length * 34 + 8)
    const below = window.innerHeight - rect.bottom
    const openUp = below < listHeight + 12 && rect.top > below

    setPosition({
      left: Math.max(8, Math.min(rect.left, window.innerWidth - Math.max(rect.width, menuWidth) - 8)),
      width: Math.max(rect.width, menuWidth),
      top: openUp ? undefined : rect.bottom + 4,
      bottom: openUp ? window.innerHeight - rect.top + 4 : undefined
    })
  }, [options.length, searchable, menuWidth])

  useLayoutEffect(() => {
    if (open) place()
  }, [open, place])

  useEffect(() => {
    if (!open) return

    const close = (event) => {
      if (controlRef.current?.contains(event.target) || panelRef.current?.contains(event.target)) return
      setOpen(false)
    }

    // A scroll inside the list itself must not close it.
    const onScroll = (event) => {
      if (panelRef.current?.contains(event.target)) return
      place()
    }

    document.addEventListener('mousedown', close)
    window.addEventListener('resize', place)
    window.addEventListener('scroll', onScroll, true)

    const index = Math.max(0, filtered.findIndex(o => o.value === current))
    setHighlight(index)
    setTimeout(() => (searchable ? searchRef.current : listRef.current)?.focus(), 0)

    return () => {
      document.removeEventListener('mousedown', close)
      window.removeEventListener('resize', place)
      window.removeEventListener('scroll', onScroll, true)
    }
    // Only when the list opens or closes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open])

  useEffect(() => {
    if (!open || !listRef.current) return
    // Scroll only the list: scrollIntoView would also scroll the page under the fixed panel.
    const list = listRef.current
    const item = list.querySelector(`[data-index="${highlight}"]`)
    if (!item) return
    if (item.offsetTop < list.scrollTop) list.scrollTop = item.offsetTop
    else if (item.offsetTop + item.offsetHeight > list.scrollTop + list.clientHeight) list.scrollTop = item.offsetTop + item.offsetHeight - list.clientHeight
  }, [highlight, open])

  const choose = (option) => {
    if (!option || option.disabled) return

    setOpen(false)
    setQuery('')
    controlRef.current?.focus()

    if (option.value === current) return

    const target = { name, id, value: option.value }
    onChange?.({ target, currentTarget: target, preventDefault() {}, stopPropagation() {} })
  }

  const move = (step) => {
    setHighlight(h => {
      let next = h
      for (let i = 0; i < filtered.length; i++) {
        next = (next + step + filtered.length) % filtered.length
        if (!filtered[next]?.disabled) return next
      }
      return h
    })
  }

  const onPanelKeyDown = (event) => {
    if (event.key === 'ArrowDown') { event.preventDefault(); move(1) }
    else if (event.key === 'ArrowUp') { event.preventDefault(); move(-1) }
    else if (event.key === 'Home') { event.preventDefault(); setHighlight(0) }
    else if (event.key === 'End') { event.preventDefault(); setHighlight(filtered.length - 1) }
    else if (event.key === 'Enter') { event.preventDefault(); choose(filtered[highlight]) }
    else if (event.key === 'Escape' || event.key === 'Tab') { setOpen(false); controlRef.current?.focus() }
  }

  const onControlKeyDown = (event) => {
    if (['ArrowDown', 'ArrowUp', 'Enter', ' '].includes(event.key)) {
      event.preventDefault()
      setOpen(true)
    }
  }

  return (
    // The wrapper uses display: contents, so the button takes the select's place in the layout and the page's
    // class (width, padding) styles it just as it styled the native control.
    <div className="mv-select" onClick={onClick}>
      <button
        ref={controlRef}
        id={id}
        name={name}
        type="button"
        className={`mv-select-control ${className}`.trim() + (open ? ' is-open' : '') + (selected ? '' : ' is-empty')}
        style={style}
        onClick={() => setOpen(o => !o)}
        onKeyDown={onControlKeyDown}
        disabled={disabled}
        title={title}
        aria-label={ariaLabel}
        data-tour={dataTour}
        aria-invalid={ariaInvalid}
        aria-haspopup="listbox"
        aria-expanded={open}
      >
        {selected?.icon && <Icon name={selected.icon} size={16} className="mv-select-icon" />}
        <span className="mv-select-label">{selected ? selected.label : (current || placeholder || ' ')}</span>
        <Icon name="expand_more" size={18} className="mv-select-chevron" />
      </button>

      {open && position && createPortal(
        <div
          ref={panelRef}
          className="mv-select-panel"
          style={{ left: position.left, width: position.width, top: position.top, bottom: position.bottom }}
          onKeyDown={onPanelKeyDown}
        >
          {searchable && (
            <div className="mv-select-search">
              <Icon name="search" size={16} />
              <input
                ref={searchRef}
                type="text"
                value={query}
                onChange={(e) => { setQuery(e.target.value); setHighlight(0) }}
                placeholder={t('select.search')}
                aria-label={t('select.searchOptions')}
              />
            </div>
          )}
          <ul ref={listRef} className="mv-select-list" role="listbox" tabIndex={-1} aria-activedescendant={undefined}>
            {filtered.length === 0 && <li className="mv-select-empty">{t('select.noMatch')}</li>}
            {filtered.map((option, index) => (
              <li
                key={`${option.value}-${index}`}
                data-index={index}
                role="option"
                data-tour={dataTour ? `${dataTour}.option` : undefined}
                aria-selected={option.value === current}
                aria-disabled={option.disabled}
                className={'mv-select-option'
                  + (index === highlight ? ' is-highlighted' : '')
                  + (option.value === current ? ' is-selected' : '')
                  + (option.disabled ? ' is-disabled' : '')}
                onMouseEnter={() => !option.disabled && setHighlight(index)}
                onMouseDown={(e) => { e.preventDefault(); choose(option) }}
              >
                {option.icon && <Icon name={option.icon} size={16} className="mv-select-icon" />}
                {option.description
                  ? <span className="mv-select-option-text"><span className="mv-select-option-label">{option.label || ' '}</span><span className="mv-select-option-desc">{option.description}</span></span>
                  : <span className="mv-select-option-label">{option.label || ' '}</span>}
                {option.value === current && <Icon name="check" size={16} />}
              </li>
            ))}
          </ul>
        </div>,
        document.body
      )}
    </div>
  )
}

Select.propTypes = {
  id: PropTypes.string,
  name: PropTypes.string,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number, PropTypes.bool]),
  onChange: PropTypes.func,
  disabled: PropTypes.bool,
  className: PropTypes.string,
  style: PropTypes.object,
  title: PropTypes.string,
  /** The least width of the open list, in pixels. */
  menuWidth: PropTypes.number,
  /** The element's name for the guided tour. */
  'data-tour': PropTypes.string,
  placeholder: PropTypes.string,
  children: PropTypes.node,
  'aria-label': PropTypes.string,
  'aria-invalid': PropTypes.bool,
  onClick: PropTypes.func
}

export default Select

import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import './Select.css'

const MAX_SHOWN = 50

/**
 * A text input that suggests values while typing, in place of a native <datalist>. Anything may be typed; `options` are
 * { value, note } and the rest of the props go to the input. onChange gets an event-like object with `target.value`.
 */
function SuggestInput({ value = '', onChange, options = [], onKeyDown, disabled, ...rest }) {
  const listId = useId()
  const [open, setOpen] = useState(false)
  const [highlight, setHighlight] = useState(-1)
  const [position, setPosition] = useState(null)
  const inputRef = useRef(null)
  const listRef = useRef(null)

  const query = String(value ?? '').trim().toLowerCase()
  // A value that is already one of the suggestions shows all of them, so another can be picked.
  const exact = options.some(o => o.value.toLowerCase() === query)
  const shown = (exact || !query ? options : options.filter(o => o.value.toLowerCase().includes(query) || String(o.note ?? '').toLowerCase().includes(query))).slice(0, MAX_SHOWN)
  const visible = open && !disabled && shown.length > 0

  const place = useCallback(() => {
    const rect = inputRef.current?.getBoundingClientRect()
    if (!rect) return

    const height = Math.min(260, shown.length * 34 + 10)
    const below = window.innerHeight - rect.bottom
    const up = below < height + 12 && rect.top > below
    setPosition({ left: rect.left, width: Math.max(rect.width, 180), top: up ? undefined : rect.bottom + 4, bottom: up ? window.innerHeight - rect.top + 4 : undefined })
  }, [shown.length])

  useLayoutEffect(() => {
    if (visible) place()
  }, [visible, place])

  useEffect(() => {
    if (!visible) return undefined

    const onScroll = (event) => { if (!listRef.current?.contains(event.target)) place() }
    window.addEventListener('resize', place)
    window.addEventListener('scroll', onScroll, true)

    return () => {
      window.removeEventListener('resize', place)
      window.removeEventListener('scroll', onScroll, true)
    }
  }, [visible, place])

  useEffect(() => {
    listRef.current?.querySelector(`[data-index="${highlight}"]`)?.scrollIntoView({ block: 'nearest' })
  }, [highlight])

  const close = () => {
    setOpen(false)
    setHighlight(-1)
  }

  const choose = (option) => {
    const target = { id: rest.id, name: rest.name, value: option.value }
    onChange?.({ target, currentTarget: target, preventDefault() {}, stopPropagation() {} })
    close()
    inputRef.current?.focus()
  }

  const handleKeyDown = (event) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      if (!shown.length) return
      event.preventDefault()
      setOpen(true)
      setHighlight(h => (event.key === 'ArrowDown' ? (h + 1) % shown.length : (h <= 0 ? shown.length : h) - 1))
      return
    }
    if (visible && event.key === 'Enter' && shown[highlight]) {
      event.preventDefault()
      choose(shown[highlight])
      return
    }
    if (visible && event.key === 'Escape') {
      event.preventDefault()
      event.stopPropagation()
      event.nativeEvent.stopImmediatePropagation()
      close()
      return
    }
    onKeyDown?.(event)
  }

  return (
    <>
      <input
        type="text"
        autoComplete="off"
        spellCheck={false}
        {...rest}
        ref={inputRef}
        value={value}
        disabled={disabled}
        role="combobox"
        aria-expanded={visible}
        aria-controls={visible ? listId : undefined}
        aria-autocomplete="list"
        aria-activedescendant={visible && highlight >= 0 ? `${listId}-${highlight}` : undefined}
        onChange={(event) => { onChange?.(event); setOpen(true); setHighlight(-1) }}
        onFocus={() => setOpen(true)}
        onClick={() => setOpen(true)}
        onBlur={close}
        onKeyDown={handleKeyDown}
      />
      {visible && position && createPortal(
        <div className="mv-select-panel" style={{ left: position.left, width: position.width, top: position.top, bottom: position.bottom, maxHeight: 260 }}>
          <ul ref={listRef} id={listId} className="mv-select-list" role="listbox">
            {shown.map((option, index) => (
              <li
                key={option.value}
                id={`${listId}-${index}`}
                data-index={index}
                role="option"
                aria-selected={option.value === value}
                className={'mv-select-option' + (index === highlight ? ' is-highlighted' : '') + (option.value === value ? ' is-selected' : '')}
                onMouseEnter={() => setHighlight(index)}
                onMouseDown={(event) => { event.preventDefault(); choose(option) }}
              >
                <span className="mv-select-option-label">{option.value}</span>
                {option.note && <span className="mv-select-option-note">{option.note}</span>}
              </li>
            ))}
          </ul>
        </div>,
        document.body
      )}
    </>
  )
}

SuggestInput.propTypes = {
  id: PropTypes.string,
  name: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func,
  onKeyDown: PropTypes.func,
  disabled: PropTypes.bool,
  options: PropTypes.arrayOf(PropTypes.shape({ value: PropTypes.string.isRequired, note: PropTypes.node }))
}

export default SuggestInput

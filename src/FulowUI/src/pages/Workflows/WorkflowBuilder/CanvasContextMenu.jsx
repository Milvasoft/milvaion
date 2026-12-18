import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import Icon from '../../../components/Icon'

const WIDTH = 256

// Names for guided tours (data-tour; see klavoz.map.json), by the key of an item.
const TOURS = {
  edit: 'canvas-menu.edit',
  addNext: 'canvas-menu.add-next',
  duplicate: 'canvas-menu.duplicate',
  copy: 'canvas-menu.copy',
  copyReference: 'canvas-menu.copy-reference',
  toggleDisabled: 'canvas-menu.turn-off',
  promote: 'canvas-menu.promote-job',
  inline: 'canvas-menu.make-inline',
  wrap: 'canvas-menu.wrap-try',
  moveOut: 'canvas-menu.move-out',
  unpin: 'canvas-menu.unpin',
  delete: 'canvas-menu.delete',
  addStep: 'canvas-menu.add-step',
  paste: 'canvas-menu.paste',
  note: 'canvas-menu.add-note',
  arrange: 'canvas-menu.auto-layout',
  fit: 'canvas-menu.fit-view',
  selectAll: 'canvas-menu.select-all',
}

/**
 * The menu a right click opens on the canvas, on a step or on a connection.
 *
 * @param {{left: number, top: number}} anchor Where to open, in window coordinates.
 * @param {string} [title] Shown above the items, for the step or note the menu is about.
 * @param {Array<'separator' | {key: string, icon: string, label: string, shortcut?: string, danger?: boolean, disabled?: boolean, onSelect: () => void}>} items
 * @param {() => void} onClose
 */
function CanvasContextMenu({ anchor, title, items, onClose }) {
  const menuRef = useRef(null)
  const closeRef = useRef(onClose)
  const [position, setPosition] = useState(anchor)
  const actions = items.filter(item => item !== 'separator' && !item.disabled)
  const [active, setActive] = useState(-1)

  useEffect(() => {
    closeRef.current = onClose
  })

  // Never past the edge of the window.
  useLayoutEffect(() => {
    const height = menuRef.current?.offsetHeight ?? 0

    setPosition({
      left: Math.max(8, Math.min(anchor.left, window.innerWidth - WIDTH - 8)),
      top: Math.max(8, Math.min(anchor.top, window.innerHeight - height - 8)),
    })
  }, [anchor])

  useEffect(() => {
    menuRef.current?.focus()

    const close = () => closeRef.current()
    const onPointerDown = (e) => { if (!menuRef.current?.contains(e.target)) close() }

    document.addEventListener('pointerdown', onPointerDown, true)
    window.addEventListener('blur', close)
    window.addEventListener('resize', close)
    window.addEventListener('wheel', close, { passive: true })

    return () => {
      document.removeEventListener('pointerdown', onPointerDown, true)
      window.removeEventListener('blur', close)
      window.removeEventListener('resize', close)
      window.removeEventListener('wheel', close)
    }
  }, [])

  const choose = (item) => {
    onClose()
    item.onSelect()
  }

  const onKeyDown = (e) => {
    if (e.key === 'Escape') {
      e.preventDefault()
      onClose()
    } else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault()
      const step = e.key === 'ArrowDown' ? 1 : -1

      setActive(current => (current + step + actions.length) % actions.length)
    } else if (e.key === 'Enter' && actions[active]) {
      e.preventDefault()
      choose(actions[active])
    }

    // The editor's own shortcuts must not act on what is behind the menu.
    e.stopPropagation()
  }

  return createPortal(
    <div
      ref={menuRef}
      className="wfb-context-menu"
      role="menu"
      tabIndex={-1}
      style={{ left: position.left, top: position.top, width: WIDTH }}
      onKeyDown={onKeyDown}
      onContextMenu={e => e.preventDefault()}
    >
      {title && <div className="wfb-context-menu-title">{title}</div>}
      {items.map((item, index) => item === 'separator'
        ? <div key={`separator-${index}`} className="wfb-context-menu-separator" role="separator" />
        : (
          <button
            key={item.key}
            type="button"
            role="menuitem"
            data-tour={TOURS[item.key]}
            disabled={item.disabled}
            className={`wfb-context-menu-item${item.danger ? ' wfb-context-menu-item--danger' : ''}${actions[active] === item ? ' is-active' : ''}`}
            onMouseEnter={() => setActive(actions.indexOf(item))}
            onClick={() => choose(item)}
          >
            <Icon name={item.icon} size={16} />
            <span>{item.label}</span>
            {item.shortcut && <kbd>{item.shortcut}</kbd>}
          </button>
        ))}
    </div>,
    document.body
  )
}

export default CanvasContextMenu

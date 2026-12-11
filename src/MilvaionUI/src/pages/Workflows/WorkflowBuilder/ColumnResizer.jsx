import { useRef } from 'react'

const MIN = 160
const MAX = 720

/**
 * A grip on the edge of the parameters column. Dragging it sideways widens or narrows the input (left edge) or
 * output (right edge) column, as in n8n; a double click goes back to the default width.
 */
export default function ColumnResizer({ side, columnSelector, width, onWidth, label }) {
  const dragRef = useRef(null)

  const onPointerDown = (e) => {
    if (e.button !== 0) return

    const column = e.currentTarget.closest('.wfb-config-panel--node')?.querySelector(columnSelector)

    if (!column) return

    e.preventDefault()
    e.currentTarget.setPointerCapture(e.pointerId)
    dragRef.current = { x: e.clientX, start: column.getBoundingClientRect().width }
    document.body.classList.add('wfb-resizing')
  }

  const onPointerMove = (e) => {
    const drag = dragRef.current

    if (!drag) return

    const dx = e.clientX - drag.x
    const next = side === 'input' ? drag.start + dx : drag.start - dx

    onWidth(Math.round(Math.min(MAX, Math.max(MIN, next))))
  }

  const end = (e) => {
    if (!dragRef.current) return

    dragRef.current = null
    document.body.classList.remove('wfb-resizing')
    e.currentTarget.releasePointerCapture?.(e.pointerId)
  }

  const onKeyDown = (e) => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return

    e.preventDefault()
    const step = (e.key === 'ArrowRight') === (side === 'input') ? 16 : -16

    onWidth(Math.min(MAX, Math.max(MIN, (width ?? 272) + step)))
  }

  return (
    <div
      className={`wfb-col-resizer wfb-col-resizer--${side}`}
      role="separator"
      aria-orientation="vertical"
      aria-label={label}
      title={label}
      tabIndex={0}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={end}
      onPointerCancel={end}
      onDoubleClick={() => onWidth(null)}
      onKeyDown={onKeyDown}
    >
      <span className="wfb-col-resizer-grip" aria-hidden="true" />
    </div>
  )
}

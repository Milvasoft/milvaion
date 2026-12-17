import { useCallback, useId, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import Icon from './Icon'
import './InfoTip.css'

const GAP = 8
const MARGIN = 12

/**
 * An "i" before a field's name whose explanation shows in a box on hover or keyboard focus, in place of a line of
 * text under the field. The box is drawn on the page itself, so panels that clip their content do not cut it.
 *
 * Use it for what a field means or how it behaves. Text that tells the user about the current state (a warning,
 * "nothing found", a value to copy) stays visible under the field.
 */
function InfoTip({ text, size = 15, className = '' }) {
  const id = useId()
  const anchor = useRef(null)
  const box = useRef(null)
  const [open, setOpen] = useState(false)
  const [place, setPlace] = useState(null)

  const show = useCallback(() => setOpen(true), [])
  const hide = useCallback(() => { setOpen(false); setPlace(null) }, [])

  // Above the icon when there is room, below it otherwise; kept inside the window.
  useLayoutEffect(() => {
    if (!open || !anchor.current || !box.current) return

    const a = anchor.current.getBoundingClientRect()
    const b = box.current.getBoundingClientRect()
    const above = a.top - GAP - b.height >= MARGIN
    const top = above ? a.top - GAP - b.height : a.bottom + GAP
    const left = Math.min(Math.max(MARGIN, a.left + a.width / 2 - b.width / 2), window.innerWidth - b.width - MARGIN)

    setPlace({ top, left, above })
  }, [open, text])

  if (!text) return null

  return (
    <>
      <span
        ref={anchor}
        className={`info-tip ${className}`}
        tabIndex={0}
        role="button"
        aria-describedby={open ? id : undefined}
        aria-label={typeof text === 'string' ? text : undefined}
        onMouseEnter={show}
        onMouseLeave={hide}
        onFocus={show}
        onBlur={hide}
        onClick={e => { e.preventDefault(); e.stopPropagation() }}
        onKeyDown={e => { if (e.key === 'Escape') hide() }}
      >
        <Icon name="info" size={size} />
      </span>
      {open && createPortal(
        <div
          ref={box}
          id={id}
          role="tooltip"
          className={`info-tip-box${place ? (place.above ? ' is-above' : ' is-below') : ''}`}
          style={place ? { top: place.top, left: place.left } : { top: -9999, left: -9999 }}
        >
          {text}
        </div>,
        document.body,
      )}
    </>
  )
}

InfoTip.propTypes = {
  text: PropTypes.node,
  size: PropTypes.number,
  className: PropTypes.string,
}

export default InfoTip

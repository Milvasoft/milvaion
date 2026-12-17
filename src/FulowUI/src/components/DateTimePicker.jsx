import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import { formatDateTimeIntl } from '../i18n/format'
import './DateTimePicker.css'

// Short weekday names, Monday first, in the chosen language (2024-01-01 was a Monday).
const weekdayLabels = () => Array.from({ length: 7 }, (_, i) => formatDateTimeIntl(new Date(2024, 0, 1 + i), { weekday: 'short' }))
const pad = (n) => String(n).padStart(2, '0')

/** Parses the native input formats: "YYYY-MM-DD", "HH:mm" and "YYYY-MM-DDTHH:mm". All are wall clock values. */
function parse(value, mode) {
  const result = { date: null, hour: null, minute: null }
  if (!value) return result

  const [datePart, timePart] = mode === 'time' ? [null, value] : value.split('T')

  if (datePart) {
    const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(datePart)
    if (m) result.date = { year: +m[1], month: +m[2] - 1, day: +m[3] }
  }

  if (timePart) {
    const m = /^(\d{2}):(\d{2})/.exec(timePart)
    if (m) { result.hour = +m[1]; result.minute = +m[2] }
  }

  return result
}

function format(date, hour, minute, mode) {
  const d = date ? `${date.year}-${pad(date.month + 1)}-${pad(date.day)}` : ''
  const t = hour !== null && minute !== null ? `${pad(hour)}:${pad(minute)}` : ''

  if (mode === 'date') return d
  if (mode === 'time') return t
  return d ? `${d}T${t || '00:00'}` : ''
}

function display(parsed, mode) {
  const { date, hour, minute } = parsed
  const t = hour !== null ? `${pad(hour)}:${pad(minute ?? 0)}` : ''
  const d = date ? formatDateTimeIntl(new Date(date.year, date.month, date.day), { day: '2-digit', month: 'short', year: 'numeric' }, '') : ''

  if (mode === 'date') return d
  if (mode === 'time') return t
  return date ? `${d}  ${t || '00:00'}` : ''
}

/**
 * Date, time or date-and-time picker with the same value format and change event as the native inputs
 * (`type="date"`, `"time"` and `"datetime-local"`): the value is a wall clock string, and onChange receives an
 * event-like object whose `target.value` is that string. It does no time zone conversion of its own.
 */
function DateTimePicker({ id, name, value, onChange, mode = 'datetime', disabled = false, placeholder, min, className = '', clearable = true, minuteStep = 1, 'aria-label': ariaLabel }) {
  const { t } = useTranslation('components')
  const parsed = useMemo(() => parse(value, mode), [value, mode])
  const today = new Date()
  const [open, setOpen] = useState(false)
  const [view, setView] = useState({ year: today.getFullYear(), month: today.getMonth() })
  const [position, setPosition] = useState(null)
  const controlRef = useRef(null)
  const panelRef = useRef(null)
  const hoursRef = useRef(null)
  const minutesRef = useRef(null)

  const showDate = mode !== 'time'
  const showTime = mode !== 'date'
  const minDate = min ? parse(min, mode === 'time' ? 'datetime' : mode).date : null

  const emit = useCallback((next) => {
    const target = { name, id, value: next }
    onChange?.({ target, currentTarget: target, preventDefault() {}, stopPropagation() {} })
  }, [name, id, onChange])

  const place = useCallback(() => {
    const rect = controlRef.current?.getBoundingClientRect()
    if (!rect) return

    const width = (showDate ? 272 : 0) + (showTime ? 124 : 0) + 2
    const height = panelRef.current?.offsetHeight || (showDate ? 340 : 330)
    const below = window.innerHeight - rect.bottom
    const openUp = below < height + 12 && rect.top > below
    // Never past the top or bottom edge of the window.
    const top = openUp ? Math.max(8, rect.top - 4 - height) : Math.min(rect.bottom + 4, Math.max(8, window.innerHeight - height - 8))

    setPosition({ left: Math.max(8, Math.min(rect.left, window.innerWidth - width - 8)), top })
  }, [showDate, showTime])

  useLayoutEffect(() => {
    if (open) place()
  }, [open, place])

  // The first placement uses an estimate; place again once the panel's real height is known.
  useLayoutEffect(() => {
    if (open && position && panelRef.current) place()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, position === null])

  useEffect(() => {
    if (!open) return

    if (parsed.date) setView({ year: parsed.date.year, month: parsed.date.month })

    const close = (event) => {
      if (controlRef.current?.contains(event.target) || panelRef.current?.contains(event.target)) return
      setOpen(false)
    }
    const onKey = (event) => { if (event.key === 'Escape') { setOpen(false); controlRef.current?.focus() } }
    const onScroll = (event) => { if (!panelRef.current?.contains(event.target)) place() }

    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', onKey)
    window.addEventListener('resize', place)
    window.addEventListener('scroll', onScroll, true)

    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', onKey)
      window.removeEventListener('resize', place)
      window.removeEventListener('scroll', onScroll, true)
    }
    // Only when the panel opens or closes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open])

  // Keep the selected hour and minute in view.
  useEffect(() => {
    if (!open) return
    const timer = setTimeout(() => {
      // Scroll only the columns: scrollIntoView would also scroll the page under the fixed panel.
      for (const column of [hoursRef.current, minutesRef.current]) {
        const cell = column?.querySelector('.is-selected')
        if (cell) column.scrollTop = cell.offsetTop - column.offsetTop - column.clientHeight / 2 + cell.clientHeight / 2
      }
    }, 0)
    return () => clearTimeout(timer)
  }, [open, parsed.hour, parsed.minute])

  const days = useMemo(() => {
    const first = new Date(view.year, view.month, 1)
    const offset = (first.getDay() + 6) % 7 // Monday first
    const start = new Date(view.year, view.month, 1 - offset)

    return Array.from({ length: 42 }, (_, i) => {
      const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i)
      return { year: d.getFullYear(), month: d.getMonth(), day: d.getDate() }
    })
  }, [view])

  const sameDay = (a, b) => a && b && a.year === b.year && a.month === b.month && a.day === b.day
  const before = (a, b) => a && b && (a.year * 10000 + a.month * 100 + a.day) < (b.year * 10000 + b.month * 100 + b.day)
  const todayValue = { year: today.getFullYear(), month: today.getMonth(), day: today.getDate() }

  const pickDay = (day) => {
    if (before(day, minDate)) return
    emit(format(day, parsed.hour ?? (mode === 'datetime' ? today.getHours() : null), parsed.minute ?? (mode === 'datetime' ? 0 : null), mode))
    if (mode === 'date') setOpen(false)
  }

  const pickTime = (hour, minute) => {
    const date = parsed.date ?? (mode === 'datetime' ? todayValue : null)
    emit(format(date, hour, minute, mode))
  }

  const setNow = () => {
    const now = new Date()
    const minute = Math.floor(now.getMinutes() / minuteStep) * minuteStep
    emit(format(todayValue, now.getHours(), minute, mode))
    if (mode === 'date') setOpen(false)
  }

  const shiftMonth = (step) => setView(v => {
    const d = new Date(v.year, v.month + step, 1)
    return { year: d.getFullYear(), month: d.getMonth() }
  })

  const minutes = useMemo(() => Array.from({ length: Math.ceil(60 / minuteStep) }, (_, i) => i * minuteStep), [minuteStep])
  const label = display(parsed, mode)

  return (
    <div className="mv-dtp">
      <button
        ref={controlRef}
        id={id}
        name={name}
        type="button"
        className={`mv-dtp-control ${className}`.trim() + (open ? ' is-open' : '') + (label ? '' : ' is-empty')}
        onClick={() => setOpen(o => !o)}
        disabled={disabled}
        aria-label={ariaLabel}
        aria-haspopup="dialog"
        aria-expanded={open}
      >
        <Icon name={mode === 'time' ? 'schedule' : 'calendar_month'} size={17} />
        <span className="mv-dtp-label">{label || placeholder || (mode === 'time' ? t('dateTime.selectTime') : mode === 'date' ? t('dateTime.selectDate') : t('dateTime.selectDateTime'))}</span>
        {clearable && label && !disabled && (
          <span
            role="button"
            tabIndex={-1}
            className="mv-dtp-clear"
            title={t('common:actions.clear')}
            onClick={(e) => { e.stopPropagation(); emit('') }}
          >
            <Icon name="close" size={15} />
          </span>
        )}
      </button>

      {open && position && createPortal(
        <div ref={panelRef} className="mv-dtp-panel" style={{ left: position.left, top: position.top }} role="dialog">
          <div className="mv-dtp-body">
            {showDate && (
              <div className="mv-dtp-calendar">
                <div className="mv-dtp-nav">
                  <button type="button" onClick={() => shiftMonth(-1)} aria-label={t('dateTime.previousMonth')}><Icon name="chevron_left" size={18} /></button>
                  <span>{formatDateTimeIntl(new Date(view.year, view.month, 1), { month: 'long', year: 'numeric' })}</span>
                  <button type="button" onClick={() => shiftMonth(1)} aria-label={t('dateTime.nextMonth')}><Icon name="chevron_right" size={18} /></button>
                </div>
                <div className="mv-dtp-grid">
                  {weekdayLabels().map((w, i) => <span key={i} className="mv-dtp-weekday">{w}</span>)}
                  {days.map(day => {
                    const outside = day.month !== view.month
                    const disabledDay = before(day, minDate)
                    return (
                      <button
                        key={`${day.year}-${day.month}-${day.day}`}
                        type="button"
                        className={'mv-dtp-day'
                          + (outside ? ' is-outside' : '')
                          + (sameDay(day, todayValue) ? ' is-today' : '')
                          + (sameDay(day, parsed.date) ? ' is-selected' : '')}
                        disabled={disabledDay}
                        onClick={() => pickDay(day)}
                      >
                        {day.day}
                      </button>
                    )
                  })}
                </div>
              </div>
            )}

            {showTime && (
              <div className="mv-dtp-time">
                <div className="mv-dtp-time-head">{t('dateTime.time')}</div>
                <div className="mv-dtp-columns">
                  <div className="mv-dtp-column" ref={hoursRef}>
                    {Array.from({ length: 24 }, (_, h) => (
                      <button key={h} type="button" className={'mv-dtp-cell' + (parsed.hour === h ? ' is-selected' : '')} onClick={() => pickTime(h, parsed.minute ?? 0)}>
                        {pad(h)}
                      </button>
                    ))}
                  </div>
                  <div className="mv-dtp-column" ref={minutesRef}>
                    {minutes.map(m => (
                      <button key={m} type="button" className={'mv-dtp-cell' + (parsed.minute === m ? ' is-selected' : '')} onClick={() => pickTime(parsed.hour ?? 0, m)}>
                        {pad(m)}
                      </button>
                    ))}
                  </div>
                </div>
              </div>
            )}
          </div>

          <div className="mv-dtp-footer">
            <button type="button" className="mv-dtp-link" onClick={setNow}>{mode === 'date' ? t('dateTime.today') : t('dateTime.now')}</button>
            <button type="button" className="mv-dtp-done" onClick={() => { setOpen(false); controlRef.current?.focus() }}>{t('common:actions.done')}</button>
          </div>
        </div>,
        document.body
      )}
    </div>
  )
}

DateTimePicker.propTypes = {
  id: PropTypes.string,
  name: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func,
  mode: PropTypes.oneOf(['datetime', 'date', 'time']),
  disabled: PropTypes.bool,
  placeholder: PropTypes.string,
  min: PropTypes.string,
  className: PropTypes.string,
  clearable: PropTypes.bool,
  minuteStep: PropTypes.number,
  'aria-label': PropTypes.string
}

export default DateTimePicker

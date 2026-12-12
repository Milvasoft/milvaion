import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import './ListPage.css'

/*
 * The header and toolbar every list page shares, in the layout the workflow list started:
 *
 *   [icon] Title                                         [secondary] [primary]
 *          12 items · 2 failing
 *   [search…] [All | Active | Inactive] [Filters ²] [tag ×] [Clear]      [Table | Cards]
 *
 * The search, the one status switch people reach for most, and the view toggle stay on the
 * toolbar; every other filter goes into the panel under "Filters", so a page with seven
 * filters looks like a page with one.
 */

/** Page title row. `meta` is a list of short facts under the title; `actions` sit on the right. */
export function ListHeader({ icon, title, meta, actions, back }) {
  return (
    <div className="lp-header">
      {back}
      {icon && <div className="lp-ico"><Icon name={icon} size={22} /></div>}
      <div className="lp-title">
        <h1>{title}</h1>
        {meta && <div className="lp-meta">{meta}</div>}
      </div>
      {actions && <div className="lp-actions">{actions}</div>}
    </div>
  )
}

/** The toolbar row. Put `<ToolbarEnd>` last for controls that belong on the right. */
export function ListToolbar({ children, className = '' }) {
  return <div className={'lp-toolbar ' + className}>{children}</div>
}

export function ToolbarEnd({ children }) {
  return <div className="lp-toolbar-end">{children}</div>
}

/** The search box. `onChange` gets the text. */
export function ListSearch({ value, onChange, placeholder, maxLength = 200, autoFocus = false }) {
  const { t } = useTranslation('components')

  return (
    <label className={'lp-search' + (value ? ' has-value' : '')}>
      <Icon name="search" size={16} />
      <input
        type="search"
        data-page-search=""
        value={value ?? ''}
        onChange={e => onChange(e.target.value)}
        placeholder={placeholder}
        aria-label={placeholder}
        maxLength={maxLength}
        autoFocus={autoFocus}
      />
      {value && (
        <button type="button" className="lp-search-clear" onClick={() => onChange('')} title={t('listPage.clearSearch')} aria-label={t('listPage.clearSearch')}>
          <Icon name="close" size={14} />
        </button>
      )}
    </label>
  )
}

/**
 * A row of mutually exclusive choices (All / Active / Inactive). `options` are
 * `{ value, label, count? }`; values are compared with ===, so null works for "all".
 */
export function SegmentedFilter({ options, value, onChange, label, title }) {
  return (
    <div className="lp-seg" role="group" aria-label={label} title={title}>
      {options.map(option => (
        <button
          key={String(option.value)}
          type="button"
          className={value === option.value ? 'on' : ''}
          aria-pressed={value === option.value}
          onClick={() => onChange(option.value)}
        >
          {option.icon && <Icon name={option.icon} size={14} />}
          {option.label}
          {option.count != null && <span className="lp-seg-n">{option.count}</span>}
        </button>
      ))}
    </div>
  )
}

/**
 * The "Filters" button and the panel it opens. Children are `<FilterField>`s (or anything).
 * `count` is how many of the panel's filters are set; it shows on the button.
 */
export function FilterPanel({ count = 0, children, onClear, width = 460, label }) {
  const { t } = useTranslation('components')
  const [open, setOpen] = useState(false)
  const [alignEnd, setAlignEnd] = useState(false)
  const ref = useRef(null)

  useEffect(() => {
    if (!open) return undefined

    const close = (e) => {
      // Drop-downs and date pickers open their list in a layer outside the panel; a click
      // there is a choice inside the panel, not a click outside it.
      if (ref.current?.contains(e.target) || e.target.closest?.('.mv-select-panel, .mv-dtp-pop, .mv-dtp-panel, .mv-jobselect-menu, [data-floating-layer]')) return
      setOpen(false)
    }
    const onKey = (e) => { if (e.key === 'Escape') setOpen(false) }

    document.addEventListener('mousedown', close)
    document.addEventListener('keydown', onKey)

    return () => {
      document.removeEventListener('mousedown', close)
      document.removeEventListener('keydown', onKey)
    }
  }, [open])

  return (
    <div className="lp-filters" ref={ref}>
      <button
        type="button"
        className={'lp-btn' + (open ? ' is-open' : '') + (count > 0 ? ' has-value' : '')}
        onClick={() => {
          // Opens to the right of the button, or ends at its right edge when there is no room for that.
          const box = ref.current?.getBoundingClientRect()
          setAlignEnd(Boolean(box) && box.left + width + 16 > window.innerWidth)
          setOpen(o => !o)
        }}
        aria-expanded={open}
      >
        <Icon name="tune" size={16} />
        {label ?? t('listPage.filters')}
        {count > 0 && <span className="lp-btn-n">{count}</span>}
      </button>

      {open && (
        <div className="lp-filters-pop" role="dialog" aria-label={label ?? t('listPage.filters')} style={alignEnd ? { width, left: 'auto', right: 0 } : { width }}>
          <div className="lp-filters-grid">{children}</div>
          {onClear && count > 0 && (
            <div className="lp-filters-foot">
              <button type="button" className="lp-clear" onClick={onClear}>
                <Icon name="filter_alt_off" size={15} />
                {t('listPage.clearPanel')}
              </button>
            </div>
          )}
        </div>
      )}
    </div>
  )
}

/** One labelled field inside the filter panel. `wide` spans both columns. */
export function FilterField({ label, htmlFor, wide = false, children }) {
  return (
    <div className={'lp-field' + (wide ? ' is-wide' : '')}>
      {label && <label htmlFor={htmlFor}>{label}</label>}
      {children}
    </div>
  )
}

/** A set filter shown on the toolbar as a removable chip (a tag, a job picked elsewhere). */
export function ActiveFilterChip({ icon = 'filter_alt', children, onRemove, removeLabel }) {
  const { t } = useTranslation('components')

  return (
    <span className="lp-chip">
      <Icon name={icon} size={13} />
      <span className="lp-chip-text">{children}</span>
      {onRemove && (
        <button type="button" onClick={onRemove} title={removeLabel ?? t('listPage.remove')} aria-label={removeLabel ?? t('listPage.remove')}>
          <Icon name="close" size={13} />
        </button>
      )}
    </span>
  )
}

/** "Clear N filters", shown only when something is set. */
export function ClearFilters({ count, onClear }) {
  const { t } = useTranslation('components')

  if (!count) return null

  return (
    <button type="button" className="lp-clear" onClick={onClear}>
      <Icon name="filter_alt_off" size={15} />
      {t('listPage.clearCount', { count })}
    </button>
  )
}

import { useContext, useEffect, useId, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import Select from '../Select'
import DateTimePicker from '../DateTimePicker'
import LazyCodeEditor from '../CodeEditor'
import { CodeRunContext } from '../CodeEditor/CodeRunContext'
import { parseLoose } from './jobDataModel'

/*
 * Building blocks of the job data forms. Every input takes a value and an onChange that receives the new value itself (not
 * an event), and an empty input reports undefined so the key leaves the job data.
 */

/** Label, hint and the input under it. `span` makes it take the whole row of a FieldGrid. */
export function Field({ label, required = false, hint, htmlFor, span = false, aside, children }) {
  return (
    <div className={`jdf-field${span ? ' is-span' : ''}`}>
      {(label || aside) && (
        <div className="jdf-field-head">
          {label && (
            <label className="jdf-label" htmlFor={htmlFor}>
              {label}{required && <span className="required"> *</span>}
            </label>
          )}
          {aside && <span className="jdf-field-aside">{aside}</span>}
        </div>
      )}
      {children}
      {hint && <small className="jdf-hint">{hint}</small>}
    </div>
  )
}

Field.propTypes = {
  label: PropTypes.node,
  required: PropTypes.bool,
  hint: PropTypes.node,
  htmlFor: PropTypes.string,
  span: PropTypes.bool,
  aside: PropTypes.node,
  children: PropTypes.node,
}

/** Two columns on wide screens, one on narrow ones. */
export function FieldGrid({ children, columns = 2 }) {
  return <div className={`jdf-grid cols-${columns}`}>{children}</div>
}

FieldGrid.propTypes = { children: PropTypes.node, columns: PropTypes.number }

export function TextInput({ id, value, onChange, placeholder, disabled = false, mono = false, type = 'text', autoComplete = 'off' }) {
  return (
    <input
      id={id}
      type={type}
      className={`jdf-input${mono ? ' is-mono' : ''}`}
      value={value ?? ''}
      placeholder={placeholder}
      disabled={disabled}
      autoComplete={autoComplete}
      spellCheck={false}
      onChange={(e) => onChange(e.target.value === '' ? undefined : e.target.value)}
    />
  )
}

TextInput.propTypes = {
  id: PropTypes.string,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  disabled: PropTypes.bool,
  mono: PropTypes.bool,
  type: PropTypes.string,
  autoComplete: PropTypes.string,
}

export function TextArea({ id, value, onChange, placeholder, disabled = false, rows = 3 }) {
  return (
    <textarea
      id={id}
      className="jdf-input jdf-textarea"
      value={value ?? ''}
      rows={rows}
      placeholder={placeholder}
      disabled={disabled}
      onChange={(e) => onChange(e.target.value === '' ? undefined : e.target.value)}
    />
  )
}

TextArea.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  disabled: PropTypes.bool,
  rows: PropTypes.number,
}

/**
 * Number input that keeps what is typed until it is a number, so "1." or "-" can be typed. `integer` drops fractions.
 * `suffix` is a short unit shown inside the box (s, ms, rows).
 */
export function NumberInput({ id, value, onChange, placeholder, disabled = false, min, max, step, integer = false, suffix }) {
  const [text, setText] = useState(value === undefined || value === null ? '' : String(value))

  useEffect(() => {
    const current = text.trim() === '' ? undefined : Number(text)
    if (current !== value && !(Number.isNaN(current) && value === undefined))
      setText(value === undefined || value === null ? '' : String(value))
    // Only an outside change of value resets the text.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value])

  const commit = (raw) => {
    setText(raw)
    const trimmed = raw.trim()
    if (trimmed === '') return onChange(undefined)

    const n = integer ? parseInt(trimmed, 10) : Number(trimmed)
    if (!Number.isNaN(n) && /^-?\d*\.?\d*(e-?\d+)?$/i.test(trimmed)) onChange(n)
  }

  return (
    <div className={`jdf-number${suffix ? ' has-suffix' : ''}`}>
      <input
        id={id}
        className="jdf-input"
        inputMode={integer ? 'numeric' : 'decimal'}
        value={text}
        placeholder={placeholder}
        disabled={disabled}
        min={min}
        max={max}
        step={step}
        onChange={(e) => commit(e.target.value)}
      />
      {suffix && <span className="jdf-suffix">{suffix}</span>}
    </div>
  )
}

NumberInput.propTypes = {
  id: PropTypes.string,
  value: PropTypes.number,
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  disabled: PropTypes.bool,
  min: PropTypes.number,
  max: PropTypes.number,
  step: PropTypes.number,
  integer: PropTypes.bool,
  suffix: PropTypes.string,
}

/** On/off switch with its label beside it. Reports false explicitly, because false often differs from the default. */
export function Switch({ id, checked, onChange, label, hint, disabled = false }) {
  const autoId = useId()
  const inputId = id ?? autoId

  return (
    <label className={`jdf-switch-row${disabled ? ' is-disabled' : ''}`} htmlFor={inputId}>
      <span className="jdf-switch-text">
        <span className="jdf-switch-label">{label}</span>
        {hint && <small className="jdf-hint">{hint}</small>}
      </span>
      <input
        id={inputId}
        type="checkbox"
        role="switch"
        className="jdf-switch-input"
        checked={!!checked}
        disabled={disabled}
        onChange={(e) => onChange(e.target.checked)}
      />
      <span className="jdf-switch" aria-hidden="true"><span className="jdf-switch-knob" /></span>
    </label>
  )
}

Switch.propTypes = {
  id: PropTypes.string,
  checked: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
  label: PropTypes.node,
  hint: PropTypes.node,
  disabled: PropTypes.bool,
}

/**
 * Drop-down over a list of values. options: strings, or { value, label }. A current value that is not in the list stays
 * selectable, so job data written by hand is not lost. `placeholder` is the "not set" entry.
 */
export function ChoiceSelect({ id, value, onChange, options, placeholder, disabled = false, ariaLabel }) {
  const { t } = useTranslation('jobDataForm')
  const list = options.map(o => (typeof o === 'object' ? o : { value: o, label: o }))
  const current = value === undefined || value === null ? '' : String(value)
  const unknown = current !== '' && !list.some(o => String(o.value) === current)

  return (
    <Select
      id={id}
      value={current}
      disabled={disabled}
      aria-label={ariaLabel}
      onChange={(e) => {
        const picked = e.target.value
        if (picked === '') return onChange(undefined)
        const match = list.find(o => String(o.value) === picked)
        onChange(match ? match.value : picked)
      }}
    >
      {placeholder !== false && <option value="">{placeholder ?? t('notSet')}</option>}
      {unknown && <option value={current}>{current}</option>}
      {list.map(o => <option key={String(o.value)} value={String(o.value)}>{o.label}</option>)}
    </Select>
  )
}

ChoiceSelect.propTypes = {
  id: PropTypes.string,
  value: PropTypes.oneOfType([PropTypes.string, PropTypes.number, PropTypes.bool]),
  onChange: PropTypes.func.isRequired,
  options: PropTypes.array.isRequired,
  placeholder: PropTypes.oneOfType([PropTypes.string, PropTypes.bool]),
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
}

/** A row of buttons for a short list of choices (body type, query type...). */
export function Segmented({ value, onChange, options, disabled = false, ariaLabel, size = 'md' }) {
  const list = options.map(o => (typeof o === 'object' ? o : { value: o, label: o }))

  return (
    <div className={`jdf-seg is-${size}`} role="radiogroup" aria-label={ariaLabel}>
      {list.map(o => {
        const active = String(o.value) === String(value)
        return (
          <button
            type="button"
            key={String(o.value)}
            role="radio"
            aria-checked={active}
            className={active ? 'is-on' : ''}
            disabled={disabled}
            title={o.title}
            onClick={() => onChange(o.value)}
          >
            {o.icon && <Icon name={o.icon} size={15} />}
            {o.label}
          </button>
        )
      })}
    </div>
  )
}

Segmented.propTypes = {
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  options: PropTypes.array.isRequired,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  size: PropTypes.oneOf(['sm', 'md']),
}

/** Tabs over the parts of a form. tabs: [{ id, label, icon, count }]. */
export function FormTabs({ tabs, active, onChange, children }) {
  return (
    <div className="jdf-tabs-wrap">
      <div className="jdf-tabs" role="tablist">
        {tabs.map(tab => (
          <button
            type="button"
            key={tab.id}
            role="tab"
            aria-selected={tab.id === active}
            className={tab.id === active ? 'is-on' : ''}
            onClick={() => onChange(tab.id)}
          >
            {tab.icon && <Icon name={tab.icon} size={15} />}
            {tab.label}
            {tab.count > 0 && <span className="jdf-tab-count">{tab.count}</span>}
            {tab.dot && <span className="jdf-tab-dot" />}
          </button>
        ))}
      </div>
      <div className="jdf-tab-body" role="tabpanel">{children}</div>
    </div>
  )
}

FormTabs.propTypes = {
  tabs: PropTypes.array.isRequired,
  active: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  children: PropTypes.node,
}

/** A titled group that can fold away. Opens by itself when it holds a value. */
export function Section({ title, icon, hint, defaultOpen = true, children, badge }) {
  const [open, setOpen] = useState(defaultOpen)

  return (
    <section className={`jdf-section${open ? ' is-open' : ''}`}>
      <button type="button" className="jdf-section-head" onClick={() => setOpen(v => !v)} aria-expanded={open}>
        <Icon name={open ? 'expand_more' : 'chevron_right'} size={18} />
        {icon && <Icon name={icon} size={16} />}
        <span className="jdf-section-title">{title}</span>
        {badge}
        {hint && !open && <span className="jdf-section-hint">{hint}</span>}
      </button>
      {open && <div className="jdf-section-body">{children}</div>}
    </section>
  )
}

Section.propTypes = {
  title: PropTypes.node,
  icon: PropTypes.string,
  hint: PropTypes.node,
  defaultOpen: PropTypes.bool,
  children: PropTypes.node,
  badge: PropTypes.node,
}

/** Ref callback that focuses a new input once, with the caret after what was already typed. */
const focusAtEnd = (el) => {
  if (!el || el.dataset.focused) return
  el.dataset.focused = '1'
  el.focus()
  const end = el.value.length
  try { el.setSelectionRange(end, end) } catch { /* not a text input */ }
}

let rowSeq = 0
const nextRowId = () => `r${++rowSeq}`

const rowsFrom = (obj) => Object.entries(obj ?? {}).map(([key, val]) => ({
  id: nextRowId(),
  key,
  value: val === null || val === undefined ? '' : (typeof val === 'object' ? JSON.stringify(val) : String(val)),
  raw: val,
}))

/** Rows back to an object. Rows without a key are dropped; a later duplicate key wins. */
function objectFrom(rows, valueType) {
  const out = {}

  for (const row of rows) {
    const key = row.key.trim()
    if (!key) continue

    let v = row.value
    if (valueType === 'number' || valueType === 'integer') {
      const n = Number(v)
      v = v.trim() !== '' && !Number.isNaN(n) ? n : v
    } else if (valueType === 'any') {
      v = parseLoose(v)
    }

    out[key] = v
  }

  return out
}

/**
 * Key/value table, the way API tools edit headers and query parameters: a blank row at the bottom becomes a new entry as
 * soon as something is typed in it. `suggestions` offers keys to pick from (common headers).
 */
export function KeyValueEditor({ value, onChange, keyPlaceholder, valuePlaceholder, valueType = 'string', disabled = false, suggestions, mono = true, secretKeys }) {
  const { t } = useTranslation('jobDataForm')
  const [rows, setRows] = useState(() => rowsFrom(value))
  const lastSent = useRef(JSON.stringify(value ?? {}))

  // An outside change (JSON edited, example generated) replaces the rows; our own echo does not.
  useEffect(() => {
    const incoming = JSON.stringify(value ?? {})
    if (incoming !== lastSent.current) {
      lastSent.current = incoming
      setRows(rowsFrom(value))
    }
  }, [value])

  const emit = (nextRows) => {
    setRows(nextRows)
    const obj = objectFrom(nextRows, valueType)
    lastSent.current = JSON.stringify(obj)
    onChange(Object.keys(obj).length > 0 ? obj : undefined)
  }

  const update = (id, part, text) => emit(rows.map(r => (r.id === id ? { ...r, [part]: text } : r)))
  const remove = (id) => emit(rows.filter(r => r.id !== id))
  const [focusTarget, setFocusTarget] = useState(null)
  const addFromBlank = (part, text) => {
    if (text === '') return
    const id = nextRowId()
    setFocusTarget({ id, part })
    emit([...rows, { id, key: part === 'key' ? text : '', value: part === 'value' ? text : '' }])
  }
  const refFor = (row, part) => (focusTarget && focusTarget.id === row.id && focusTarget.part === part ? focusAtEnd : undefined)

  const isSecret = (key) => secretKeys?.some(s => s.toLowerCase() === key.trim().toLowerCase())

  return (
    <div className={`jdf-kv${mono ? ' is-mono' : ''}`}>
      <div className="jdf-kv-head" aria-hidden="true">
        <span>{keyPlaceholder ?? t('kv.key')}</span>
        <span>{valuePlaceholder ?? t('kv.value')}</span>
        <span />
      </div>
      {rows.map(row => (
        <div className="jdf-kv-row" key={row.id}>
          <SuggestInput
            value={row.key}
            inputRef={refFor(row, 'key')}
            placeholder={keyPlaceholder ?? t('kv.key')}
            suggestions={suggestions}
            disabled={disabled}
            onChange={(text) => update(row.id, 'key', text)}
            ariaLabel={t('kv.key')}
          />
          <input
            className="jdf-input"
            ref={refFor(row, 'value')}
            value={row.value}
            type={isSecret(row.key) ? 'password' : 'text'}
            placeholder={valuePlaceholder ?? t('kv.value')}
            disabled={disabled}
            spellCheck={false}
            onChange={(e) => update(row.id, 'value', e.target.value)}
            aria-label={t('kv.value')}
          />
          <button type="button" className="jdf-icon-btn" onClick={() => remove(row.id)} disabled={disabled} title={t('kv.remove')} aria-label={t('kv.remove')}>
            <Icon name="close" size={16} />
          </button>
        </div>
      ))}
      {!disabled && (
        <div className="jdf-kv-row is-blank" key={`blank-${rows.length}`}>
          <SuggestInput
            value=""
            placeholder={keyPlaceholder ?? t('kv.key')}
            suggestions={suggestions}
            onChange={(text) => addFromBlank('key', text)}
            ariaLabel={t('kv.newKey')}
          />
          <input
            className="jdf-input"
            value=""
            placeholder={valuePlaceholder ?? t('kv.value')}
            spellCheck={false}
            onChange={(e) => addFromBlank('value', e.target.value)}
            aria-label={t('kv.newValue')}
          />
          <span />
        </div>
      )}
    </div>
  )
}

KeyValueEditor.propTypes = {
  value: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  keyPlaceholder: PropTypes.string,
  valuePlaceholder: PropTypes.string,
  valueType: PropTypes.oneOf(['string', 'number', 'integer', 'any']),
  disabled: PropTypes.bool,
  suggestions: PropTypes.arrayOf(PropTypes.string),
  mono: PropTypes.bool,
  secretKeys: PropTypes.arrayOf(PropTypes.string),
}

/**
 * A list of short values as chips (recipients, status codes, scopes). Enter, comma or Tab adds what is typed; Backspace
 * in the empty box removes the last chip. `validate` returns an error message for a value that should not be added.
 */
export function ChipInput({ id, value, onChange, placeholder, itemType = 'string', disabled = false, validate, suggestions }) {
  const { t } = useTranslation('jobDataForm')
  const [text, setText] = useState('')
  const [error, setError] = useState(null)
  const items = Array.isArray(value) ? value : []
  const [focused, setFocused] = useState(false)
  const open = focused && suggestions?.length > 0
  const matches = open ? suggestions.filter(s => !items.includes(s) && s.toLowerCase().includes(text.trim().toLowerCase())).slice(0, 8) : []

  const add = (raw) => {
    const parts = String(raw).split(/[,\n;]/).map(s => s.trim()).filter(Boolean)
    if (parts.length === 0) return

    const next = [...items]
    for (const part of parts) {
      let v = part
      if (itemType === 'integer' || itemType === 'number') {
        const n = itemType === 'integer' ? parseInt(part, 10) : Number(part)
        if (Number.isNaN(n) || !/^-?\d+(\.\d+)?$/.test(part)) { setError(t('chips.notNumber', { value: part })); return }
        v = n
      }
      const problem = validate?.(v)
      if (problem) { setError(problem); return }
      if (!next.includes(v)) next.push(v)
    }

    setError(null)
    setText('')
    onChange(next)
  }

  const removeAt = (index) => {
    const next = items.filter((_, i) => i !== index)
    onChange(next.length > 0 ? next : undefined)
  }

  return (
    <div className="jdf-chips-wrap">
      <div className={`jdf-chips${disabled ? ' is-disabled' : ''}${error ? ' has-error' : ''}`} onClick={(e) => e.currentTarget.querySelector('input')?.focus()}>
        {items.map((item, i) => (
          <span className="jdf-chip" key={`${item}-${i}`}>
            {String(item)}
            {!disabled && (
              <button type="button" onClick={(e) => { e.stopPropagation(); removeAt(i) }} aria-label={t('chips.remove', { value: item })}>
                <Icon name="close" size={13} />
              </button>
            )}
          </span>
        ))}
        {!disabled && (
          <input
            id={id}
            value={text}
            placeholder={items.length === 0 ? placeholder : ''}
            onFocus={() => setFocused(true)}
            spellCheck={false}
            onChange={(e) => { setText(e.target.value); setError(null) }}
            onKeyDown={(e) => {
              if ((e.key === 'Enter' || e.key === ',' || (e.key === 'Tab' && text.trim())) && text.trim()) {
                e.preventDefault()
                add(text)
              } else if (e.key === 'Backspace' && text === '' && items.length > 0) {
                removeAt(items.length - 1)
              }
            }}
            onBlur={() => { setFocused(false); if (text.trim()) add(text) }}
            onPaste={(e) => {
              const pasted = e.clipboardData.getData('text')
              if (/[,\n;]/.test(pasted)) { e.preventDefault(); add(pasted) }
            }}
          />
        )}
      </div>
      {matches.length > 0 && (
        <ul className="jdf-suggest" role="listbox">
          {matches.map(m => (
            <li key={m}><button type="button" onMouseDown={(e) => { e.preventDefault(); add(m) }}>{m}</button></li>
          ))}
        </ul>
      )}
      {error && <small className="jdf-error">{error}</small>}
    </div>
  )
}

ChipInput.propTypes = {
  id: PropTypes.string,
  value: PropTypes.array,
  onChange: PropTypes.func.isRequired,
  placeholder: PropTypes.string,
  itemType: PropTypes.oneOf(['string', 'integer', 'number']),
  disabled: PropTypes.bool,
  validate: PropTypes.func,
  suggestions: PropTypes.arrayOf(PropTypes.string),
}

/**
 * Text input with a list of suggestions under it (header names, content types), drawn by us instead of the browser's
 * datalist so it matches the rest of the panel. Arrow keys move through the list, Enter picks.
 */
export function SuggestInput({ id, value, onChange, suggestions, placeholder, disabled = false, ariaLabel, mono = true, inputRef }) {
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(-1)
  const text = value ?? ''
  const matches = open && suggestions?.length
    ? suggestions.filter(s => s.toLowerCase().includes(text.toLowerCase()) && s.toLowerCase() !== text.toLowerCase()).slice(0, 8)
    : []

  const pick = (s) => { onChange(s); setOpen(false); setActive(-1) }

  return (
    <div className="jdf-suggest-wrap">
      <input
        id={id}
        ref={inputRef}
        className={`jdf-input${mono ? ' is-mono' : ''}`}
        value={text}
        placeholder={placeholder}
        disabled={disabled}
        spellCheck={false}
        autoComplete="off"
        aria-label={ariaLabel}
        onFocus={() => setOpen(true)}
        onBlur={() => setOpen(false)}
        onChange={(e) => { onChange(e.target.value); setOpen(true); setActive(-1) }}
        onKeyDown={(e) => {
          if (!matches.length) return
          if (e.key === 'ArrowDown') { e.preventDefault(); setActive(i => (i + 1) % matches.length) }
          else if (e.key === 'ArrowUp') { e.preventDefault(); setActive(i => (i <= 0 ? matches.length - 1 : i - 1)) }
          else if (e.key === 'Enter' && active >= 0) { e.preventDefault(); pick(matches[active]) }
          else if (e.key === 'Escape') setOpen(false)
        }}
      />
      {matches.length > 0 && (
        <ul className="jdf-suggest" role="listbox">
          {matches.map((m, i) => (
            <li key={m}>
              <button type="button" className={i === active ? 'is-active' : ''} onMouseDown={(e) => { e.preventDefault(); pick(m) }}>{m}</button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

SuggestInput.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  suggestions: PropTypes.arrayOf(PropTypes.string),
  placeholder: PropTypes.string,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  mono: PropTypes.bool,
  inputRef: PropTypes.func,
}

/** Code editor field (SQL, HTML, Markdown...), lazy-loaded. */
export function CodeField({ id, value, onChange, kind = 'text', dialect = '', disabled = false, ariaLabel, minHeight }) {
  const { t } = useTranslation('components')
  const aside = useContext(CodeRunContext)

  return (
    <div className="jdf-code" style={minHeight ? { '--jdf-code-min': `${minHeight}px` } : undefined}>
      <LazyCodeEditor
        id={id}
        value={value ?? ''}
        onChange={(text) => onChange(text === '' ? undefined : text)}
        kind={kind}
        dialect={dialect}
        readOnly={disabled}
        ariaLabel={ariaLabel}
        title={ariaLabel}
        expandLabel={t(aside ? 'codeEditor.openWithTest' : 'codeEditor.openBig')}
        aside={aside}
      />
    </div>
  )
}

CodeField.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  kind: PropTypes.string,
  dialect: PropTypes.string,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  minHeight: PropTypes.number,
}

/**
 * A JSON value of any shape (a request body, parameters) in a JSON code editor. The text is kept while it does not parse,
 * so typing is not interrupted; only valid JSON is written to the job data.
 */
export function JsonValueField({ id, value, onChange, disabled = false, ariaLabel, minHeight }) {
  const { t } = useTranslation('jobDataForm')
  const format = (v) => (v === undefined ? '' : JSON.stringify(v, null, 2))
  const [text, setText] = useState(format(value))
  const [invalid, setInvalid] = useState(false)
  const lastSent = useRef(JSON.stringify(value))

  useEffect(() => {
    const incoming = JSON.stringify(value)
    if (incoming !== lastSent.current) {
      lastSent.current = incoming
      setText(format(value))
      setInvalid(false)
    }
  }, [value])

  const handle = (next) => {
    setText(next)
    if (next.trim() === '') {
      setInvalid(false)
      lastSent.current = undefined
      return onChange(undefined)
    }
    try {
      const parsed = JSON.parse(next)
      setInvalid(false)
      lastSent.current = JSON.stringify(parsed)
      onChange(parsed)
    } catch {
      setInvalid(true)
    }
  }

  return (
    <div className="jdf-code" style={minHeight ? { '--jdf-code-min': `${minHeight}px` } : undefined}>
      <LazyCodeEditor id={id} value={text} onChange={handle} kind="json" readOnly={disabled} ariaLabel={ariaLabel} />
      {invalid && <small className="jdf-error">{t('json.invalid')}</small>}
    </div>
  )
}

JsonValueField.propTypes = {
  id: PropTypes.string,
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
  minHeight: PropTypes.number,
}

const pad = (n) => String(n).padStart(2, '0')

/**
 * Date and time field over the custom picker. The job data holds ISO text: "2026-12-10T09:30:00Z" for date-time (picked
 * in local time, stored in UTC), "2026-12-10" for date and "09:30:00" for time.
 */
export function DateTimeField({ id, value, onChange, format = 'date-time', disabled = false, ariaLabel }) {
  const mode = format === 'date' ? 'date' : format === 'time' ? 'time' : 'datetime'

  let pickerValue = ''
  if (value) {
    if (mode === 'datetime') {
      const d = new Date(value)
      if (!Number.isNaN(d.getTime()))
        pickerValue = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`
    } else if (mode === 'time') {
      pickerValue = String(value).slice(0, 5)
    } else {
      pickerValue = String(value).slice(0, 10)
    }
  }

  const handle = (e) => {
    const v = e.target.value
    if (!v) return onChange(undefined)
    if (mode === 'datetime') return onChange(new Date(v).toISOString())
    if (mode === 'time') return onChange(`${v}:00`)
    return onChange(v)
  }

  return <DateTimePicker id={id} mode={mode} value={pickerValue} onChange={handle} disabled={disabled} aria-label={ariaLabel} />
}

DateTimeField.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  format: PropTypes.string,
  disabled: PropTypes.bool,
  ariaLabel: PropTypes.string,
}

/** Small "+ Add" style button. */
export function AddButton({ onClick, children, disabled = false }) {
  return (
    <button type="button" className="jdf-add" onClick={onClick} disabled={disabled}>
      <Icon name="add" size={16} />
      {children}
    </button>
  )
}

AddButton.propTypes = { onClick: PropTypes.func.isRequired, children: PropTypes.node, disabled: PropTypes.bool }

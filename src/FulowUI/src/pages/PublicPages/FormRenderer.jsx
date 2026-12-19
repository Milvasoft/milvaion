import { useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import { answersFromValues, arrangeFields, describeResult, fieldsFromSchema, fileAccepted, initialValues, resultText, visibility } from './publicPage'
import Select from '../../components/Select'
import DateTimePicker from '../../components/DateTimePicker'
import './PublicPages.css'

const formatSize = (bytes) => (bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`)

/** A file field: the visitor picks a file, it is uploaded at once, and its ref becomes the answer. */
function FileField({ field, value, onChange, invalid, upload }) {
  const { t } = useTranslation('publicPages')
  const id = `pp-field-${field.name}`
  const input = useRef(null)
  const [state, setState] = useState({ busy: false, error: '' })

  const pick = async (event) => {
    const file = event.target.files?.[0]

    event.target.value = ''

    if (!file) return

    if (!fileAccepted(field.accept, file)) return setState({ busy: false, error: t('form.fileType') })
    if (file.size > field.maxSizeMb * 1024 * 1024) return setState({ busy: false, error: t('form.fileTooLarge', { max: field.maxSizeMb }) })

    setState({ busy: true, error: '' })

    const result = await upload(field.name, file)

    if (result.error) return setState({ busy: false, error: result.error })

    setState({ busy: false, error: '' })
    onChange({ ref: result.ref, name: result.name ?? file.name, size: result.size ?? file.size })
  }

  return (
    <div className="pp-field">
      <label className="pp-label" htmlFor={id}>
        <InfoTip text={field.description} />{field.label}{field.required && <span className="pp-required" aria-hidden="true"> *</span>}
      </label>
      <input ref={input} id={id} type="file" className="pp-file-input" accept={field.accept || undefined} onChange={pick} aria-invalid={invalid || undefined} />
      {value?.ref ? (
        <div className="pp-file">
          <Icon name="description" size={18} />
          <span className="pp-file-name">{value.name}</span>
          {value.size ? <span className="pp-muted">{formatSize(value.size)}</span> : null}
          <button type="button" className="pp-file-remove" onClick={() => onChange(null)} aria-label={t('form.removeFile')}><Icon name="close" size={16} /></button>
        </div>
      ) : (
        <button type="button" className="pp-button pp-button--ghost pp-file-pick" onClick={() => input.current?.click()} disabled={state.busy}>
          <Icon name="upload" size={16} /> {state.busy ? t('form.uploading') : t('form.chooseFile')}
        </button>
      )}
      <span className="pp-hint">{t('form.fileLimit', { max: field.maxSizeMb })}{field.accept ? ` · ${field.accept}` : ''}</span>
      {state.error && <span className="pp-field-error" role="alert">{state.error}</span>}
    </div>
  )
}

FileField.propTypes = { field: PropTypes.object.isRequired, value: PropTypes.object, onChange: PropTypes.func.isRequired, invalid: PropTypes.bool, upload: PropTypes.func.isRequired }

// Dates and times use our own picker, with the value format of the native input.
const PICKER_MODES = { date: 'date', time: 'time', 'datetime-local': 'datetime' }

/** One field of the form, drawn from its schema property. */
export function FormField({ field, value, onChange, invalid, upload }) {
  const id = `pp-field-${field.name}`
  const common = { id, name: field.name, 'aria-invalid': invalid || undefined, required: field.required }

  if (field.control === 'file') return <FileField field={field} value={value} onChange={onChange} invalid={invalid} upload={upload} />

  if (field.control === 'checkbox') {
    return (
      <label className="pp-check mv-switch" htmlFor={id}>
        <input {...common} type="checkbox" checked={value === true} onChange={e => onChange(e.target.checked)} />
        <span><InfoTip text={field.description} />{field.label}{field.required && <span className="pp-required" aria-hidden="true"> *</span>}</span>
      </label>
    )
  }

  let control

  if (field.control === 'select') {
    control = (
      <Select id={id} name={field.name} aria-invalid={invalid || undefined} className="pp-input" value={value} onChange={e => onChange(e.target.value)}>
        <option value="">—</option>
        {field.options.map((option, index) => <option key={index} value={String(index)}>{String(option)}</option>)}
      </Select>
    )
  } else if (field.control === 'textarea' || field.control === 'json') {
    control = (
      <textarea
        {...common}
        className={'pp-input pp-textarea' + (field.control === 'json' ? ' pp-mono' : '')}
        value={value}
        onChange={e => onChange(e.target.value)}
        rows={field.control === 'json' ? 6 : 4}
        maxLength={field.maxLength}
        placeholder={field.control === 'json' ? (field.type === 'array' ? '[ ]' : '{ }') : field.placeholder}
      />
    )
  } else if (field.control === 'number') {
    control = (
      <input
        {...common}
        className="pp-input"
        type="number"
        inputMode={field.type === 'integer' ? 'numeric' : 'decimal'}
        step={field.type === 'integer' ? 1 : 'any'}
        min={field.minimum}
        max={field.maximum}
        value={value}
        onChange={e => onChange(e.target.value)}
        placeholder={field.placeholder}
      />
    )
  } else if (PICKER_MODES[field.inputType]) {
    control = <DateTimePicker id={id} name={field.name} className="pp-input" mode={PICKER_MODES[field.inputType]} value={value} onChange={e => onChange(e.target.value)} aria-label={field.label} />
  } else {
    control = (
      <input
        {...common}
        className="pp-input"
        type={field.inputType}
        value={value}
        onChange={e => onChange(e.target.value)}
        maxLength={field.maxLength}
        placeholder={field.placeholder}
        autoComplete="off"
      />
    )
  }

  return (
    <div className="pp-field">
      <label className="pp-label" htmlFor={id}>
        <InfoTip text={field.description} />{field.label}{field.required && <span className="pp-required" aria-hidden="true"> *</span>}
      </label>
      {control}
    </div>
  )
}

FormField.propTypes = { field: PropTypes.object.isRequired, value: PropTypes.any, onChange: PropTypes.func.isRequired, invalid: PropTypes.bool, upload: PropTypes.func }

/** The result of a run, shown after a form that waits for it: a text, values beside their names, a table, or JSON. */
export function ResultView({ result }) {
  const shown = describeResult(result)

  if (!shown) return null
  if (shown.kind === 'text') return <p className="pp-result-text">{shown.text}</p>
  if (shown.kind === 'json') return <pre className="pp-result-json">{shown.text}</pre>

  return (
    <div className="pp-result">
      {shown.pairs.length > 0 && (
        <dl className="pp-result-pairs">
          {shown.pairs.map(([key, value]) => (
            <div key={key}><dt>{key}</dt><dd>{value}</dd></div>
          ))}
        </dl>
      )}
      {shown.kind === 'rows' && (
        <div className="pp-result-table-scroll">
          <table className="pp-result-table">
            <thead><tr>{shown.columns.map(c => <th key={c}>{c}</th>)}</tr></thead>
            <tbody>
              {shown.rows.map((row, i) => (
                <tr key={i}>{shown.columns.map(c => <td key={c}>{resultText(row[c])}</td>)}</tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}

ResultView.propTypes = { result: PropTypes.any }

/**
 * A form laid out in steps, sections and columns, with conditional fields. `onSubmit(answers)` returns
 * `{ error }` to show an error, anything else to finish; `upload(field, file)` returns `{ ref, name, size }` or
 * `{ error }`.
 */
export function LaidOutForm({ schema, layout, submitLabel, onSubmit, upload, compact = false }) {
  const { t } = useTranslation('publicPages')
  const fields = useMemo(() => fieldsFromSchema(schema), [schema])
  const steps = useMemo(() => arrangeFields(fields, layout), [fields, layout])
  const all = useMemo(() => steps.flatMap(s => s.sections.flatMap(section => section.fields)), [steps])
  const [values, setValues] = useState(() => initialValues(all))
  const [error, setError] = useState(null)
  const [sending, setSending] = useState(false)
  const [index, setIndex] = useState(0)

  const isVisible = useMemo(() => visibility(all, values), [all, values])
  const set = (name, value) => setValues(prev => ({ ...prev, [name]: value }))
  const step = steps[Math.min(index, steps.length - 1)]
  const last = index >= steps.length - 1
  const stepFields = step.sections.flatMap(s => s.fields)

  const next = (event) => {
    event.preventDefault()

    const checked = answersFromValues(stepFields, values, isVisible)

    if (checked.error) return setError({ message: checked.error, field: checked.field })

    setError(null)
    setIndex(i => i + 1)
  }

  const submit = async (event) => {
    event.preventDefault()

    const answers = answersFromValues(all, values, isVisible)

    if (answers.error) {
      // Back to the step the field is on.
      const at = steps.findIndex(s => s.sections.some(section => section.fields.some(f => f.name === answers.field)))

      if (at >= 0) setIndex(at)

      return setError({ message: answers.error, field: answers.field })
    }

    setSending(true)
    setError(null)
    try {
      const result = await onSubmit(answers.value)

      if (result?.error) setError({ message: result.error })
      else {
        setValues(initialValues(all))
        setIndex(0)
      }
    } finally {
      setSending(false)
    }
  }

  return (
    <form className={'pp-form' + (compact ? ' pp-form--compact' : '')} onSubmit={last ? submit : next} noValidate>
      {steps.length > 1 && (
        <ol className="pp-steps" aria-label={t('form.steps')}>
          {steps.map((s, i) => (
            <li key={i} className={i === index ? 'is-current' : i < index ? 'is-done' : ''} aria-current={i === index ? 'step' : undefined}>
              <span className="pp-step-number">{i < index ? <Icon name="check" size={14} /> : i + 1}</span>
              <span className="pp-step-title">{s.title || t('form.step', { number: i + 1 })}</span>
            </li>
          ))}
        </ol>
      )}

      {steps.length > 1 && step.description && <p className="pp-description">{step.description}</p>}

      {all.length === 0 && <p className="pp-muted">{t('form.noFields')}</p>}

      {step.sections.map((section, s) => {
        const shown = section.fields.filter(isVisible)

        if (shown.length === 0 && !section.title) return null

        return (
          <section key={s} className="pp-section">
            {section.title && <h2 className="pp-section-title">{section.title}</h2>}
            {section.description && <p className="pp-section-description">{section.description}</p>}
            <div className="pp-grid" style={{ '--pp-columns': section.columns }}>
              {shown.map(field => (
                <div key={field.name} className="pp-cell" style={{ '--pp-span': field.span }}>
                  <FormField field={field} value={values[field.name]} onChange={value => set(field.name, value)} invalid={error?.field === field.name} upload={upload} />
                </div>
              ))}
            </div>
          </section>
        )
      })}

      {error && <div className="pp-error" role="alert"><Icon name="error" size={16} /> {error.message}</div>}

      <div className="pp-actions">
        {index > 0 && (
          <button type="button" className="pp-button pp-button--ghost" onClick={() => { setError(null); setIndex(i => i - 1) }} disabled={sending}>
            <Icon name="arrow_back" size={16} /> {t('form.back')}
          </button>
        )}
        <button type="submit" className="pp-button" disabled={sending}>
          {last ? (sending ? t('form.sending') : submitLabel || t('form.submit')) : <>{t('form.next')} <Icon name="arrow_forward" size={16} /></>}
        </button>
      </div>
    </form>
  )
}

LaidOutForm.propTypes = {
  schema: PropTypes.object,
  layout: PropTypes.object,
  submitLabel: PropTypes.string,
  onSubmit: PropTypes.func.isRequired,
  upload: PropTypes.func,
  compact: PropTypes.bool,
}

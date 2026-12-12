import { useMemo, useState } from 'react'
import { useLocation, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import publicPageService from '../../services/publicPageService'
import { answersFromValues, fieldsFromSchema, initialValues, isEmbed, pageErrorMessage } from './publicPage'
import usePublicPage from './usePublicPage'
import './PublicPages.css'

/** One field of the form, drawn from its schema property. */
function FormField({ field, value, onChange, invalid }) {
  const id = `pp-field-${field.name}`
  const common = { id, name: field.name, 'aria-invalid': invalid || undefined, required: field.required }

  if (field.control === 'checkbox') {
    return (
      <label className="pp-check" htmlFor={id}>
        <input {...common} type="checkbox" checked={value === true} onChange={e => onChange(e.target.checked)} />
        <span><InfoTip text={field.description} />{field.label}{field.required && <span className="pp-required" aria-hidden="true"> *</span>}</span>
      </label>
    )
  }

  let control

  if (field.control === 'select') {
    control = (
      <select {...common} className="pp-input" value={value} onChange={e => onChange(e.target.value)}>
        <option value="">—</option>
        {field.options.map((option, index) => <option key={index} value={String(index)}>{String(option)}</option>)}
      </select>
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

/** The form itself, once the page is known. */
function FormBody({ token, page }) {
  const { t } = useTranslation('publicPages')
  const fields = useMemo(() => fieldsFromSchema(page.schema), [page.schema])
  const [values, setValues] = useState(() => initialValues(fields))
  const [error, setError] = useState(null)
  const [sending, setSending] = useState(false)
  const [done, setDone] = useState(null)

  const set = (name, value) => setValues(prev => ({ ...prev, [name]: value }))

  const submit = async (event) => {
    event.preventDefault()

    const answers = answersFromValues(fields, values)

    if (answers.error) return setError({ message: answers.error, field: answers.field })

    setSending(true)
    setError(null)
    try {
      const { ok, status, data } = await publicPageService.submitForm(token, answers.value)

      if (!ok) return setError({ message: pageErrorMessage(status, data) })

      setDone(data?.message || page.successMessage || t('form.thanks'))
    } finally {
      setSending(false)
    }
  }

  const again = () => {
    setValues(initialValues(fields))
    setDone(null)
  }

  if (done) {
    return (
      <div className="pp-done" role="status">
        <Icon name="check_circle" size={44} className="pp-done-icon" />
        <p className="pp-done-text">{done}</p>
        <button type="button" className="pp-button pp-button--ghost" onClick={again}>{t('form.again')}</button>
      </div>
    )
  }

  return (
    <form className="pp-form" onSubmit={submit} noValidate>
      {fields.length === 0 && <p className="pp-muted">{t('form.noFields')}</p>}
      {fields.map(field => (
        <FormField key={field.name} field={field} value={values[field.name]} onChange={value => set(field.name, value)} invalid={error?.field === field.name} />
      ))}
      {error && <div className="pp-error" role="alert"><Icon name="error" size={16} /> {error.message}</div>}
      <button type="submit" className="pp-button" disabled={sending}>
        {sending ? t('form.sending') : page.submitLabel || t('form.submit')}
      </button>
    </form>
  )
}

/** A public form (/f/{token}): anyone with the address fills it in, and the answers start a run of the workflow. */
export default function PublicForm() {
  const { token } = useParams()
  const { search } = useLocation()
  const embed = isEmbed(search)
  const { t } = useTranslation('publicPages')
  const { page, error, loading } = usePublicPage(token, 'form')

  return (
    <div className={'pp-page' + (embed ? ' pp-page--embed' : '')}>
      <main className="pp-card">
        {loading && <p className="pp-muted">{t('common:state.loading')}</p>}
        {!loading && error && (
          <div className="pp-unavailable" role="alert">
            <Icon name="link_off" size={36} />
            <p>{error}</p>
          </div>
        )}
        {page && (
          <>
            {!embed && (
              <header className="pp-header">
                <h1>{page.title}</h1>
                {page.description && <p className="pp-description">{page.description}</p>}
              </header>
            )}
            <FormBody token={token} page={page} />
          </>
        )}
      </main>
    </div>
  )
}

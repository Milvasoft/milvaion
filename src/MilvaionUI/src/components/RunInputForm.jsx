import { useEffect, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Select from './Select'
import { buildInput, initialValues, inputFields } from '../utils/runInput'

/**
 * The input of a run: a form made from the workflow's input schema, or JSON. Reports
 * `{ value }` when it can be sent, otherwise `{ error }`.
 */
function RunInputForm({ schema, onChange, disabled }) {
  const { t } = useTranslation('components')
  const fields = useMemo(() => inputFields(schema), [schema])
  const [mode, setMode] = useState(fields ? 'form' : 'json')
  const [values, setValues] = useState(() => initialValues(fields ?? []))
  const [json, setJson] = useState('{}')

  const built = useMemo(() => fields ? buildInput(fields, values) : null, [fields, values])

  const jsonResult = useMemo(() => {
    if (!json.trim()) return { value: {} }

    try {
      return { value: JSON.parse(json) }
    } catch {
      return { error: t('runInput.notJson') }
    }
  }, [json, t])

  useEffect(() => {
    if (mode === 'json') onChange(jsonResult.error ? { error: jsonResult.error } : { value: jsonResult.value })
    else onChange(built.errors ? { error: t('runInput.fieldsMissing') } : { value: built.value })
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode, built, jsonResult])

  const switchTo = (next) => {
    // The other view starts from what this one holds.
    if (next === 'json' && built?.value) setJson(JSON.stringify(built.value, null, 2))
    setMode(next)
  }

  const set = (name, value) => setValues(prev => ({ ...prev, [name]: value }))

  return (
    <div className="twm-input">
      {fields && (
        <div className="twm-input-views" role="group" aria-label={t('runInput.editor')}>
          <button type="button" className={mode === 'form' ? 'is-active' : ''} aria-pressed={mode === 'form'} onClick={() => switchTo('form')}>{t('runInput.fields')}</button>
          <button type="button" className={mode === 'json' ? 'is-active' : ''} aria-pressed={mode === 'json'} onClick={() => switchTo('json')}>JSON</button>
        </div>
      )}

      {mode === 'form' && fields ? (
        <div className="twm-input-fields">
          {fields.length === 0 && <span className="twm-hint">{t('runInput.noFields')}</span>}
          {fields.map(field => {
            const id = `twm-input-${field.name}`
            const error = built?.errors?.[field.name]

            return (
              <div key={field.name} className="twm-field">
                <label className="twm-label" htmlFor={id}>
                  {field.title || field.name}{field.required && ' *'}
                  <span className="twm-hint">{field.type}</span>
                </label>
                {field.enum ? (
                  <Select id={id} value={values[field.name]} onChange={e => set(field.name, e.target.value)} disabled={disabled} aria-label={field.name}>
                    <option value="">{field.required ? t('runInput.choose') : t('common:state.none')}</option>
                    {field.enum.map(option => <option key={String(option)} value={String(option)}>{String(option)}</option>)}
                  </Select>
                ) : field.type === 'boolean' ? (
                  <Select id={id} value={values[field.name]} onChange={e => set(field.name, e.target.value)} disabled={disabled} aria-label={field.name}>
                    <option value="">{field.required ? t('runInput.choose') : t('common:state.none')}</option>
                    <option value="true">true</option>
                    <option value="false">false</option>
                  </Select>
                ) : field.type === 'json' ? (
                  <textarea id={id} className="twm-textarea" rows={2} value={values[field.name]} onChange={e => set(field.name, e.target.value)} disabled={disabled} spellCheck={false} placeholder="JSON" aria-label={field.name} />
                ) : (
                  <input
                    id={id}
                    type="text"
                    inputMode={field.type === 'string' ? 'text' : 'decimal'}
                    className="form-input"
                    value={values[field.name]}
                    onChange={e => set(field.name, e.target.value)}
                    disabled={disabled}
                    aria-label={field.name}
                  />
                )}
                {field.description && <span className="twm-hint twm-hint--below">{field.description}</span>}
                {error && <span className="twm-error">{error}</span>}
              </div>
            )
          })}
        </div>
      ) : (
        <>
          <textarea
            className={`twm-textarea${jsonResult.error ? ' twm-textarea--error' : ''}`}
            rows={5}
            value={json}
            onChange={e => setJson(e.target.value)}
            disabled={disabled}
            spellCheck={false}
            aria-label={t('runInput.asJson')}
          />
          {jsonResult.error && <span className="twm-error">{jsonResult.error}</span>}
        </>
      )}
    </div>
  )
}

RunInputForm.propTypes = {
  schema: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default RunInputForm

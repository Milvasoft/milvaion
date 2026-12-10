import { Suspense, useCallback, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import SchemaForm from './SchemaForm'
import { formFor } from './forms/registry'
import { FORM_HINT_KEYWORD, parseData, parseSchema, stringifyData } from './jobDataModel'
import './JobDataForm.css'

const VIEW_KEY = 'jobForm_dataView'

const readView = () => {
  try { return localStorage.getItem(VIEW_KEY) === 'json' ? 'json' : 'form' } catch { return 'form' }
}

/**
 * Job data editor of the job form. With a schema it opens on a visual form: the worker's own form when its job data names
 * one, otherwise a form generated from the schema. "JSON" switches to the raw editor (passed in as jsonView, with the
 * schema and the example button). Both edit the same job data text, so switching never loses anything; the choice is
 * remembered in this browser. Without a schema there is only the JSON editor.
 */
function JobDataPanel({ schema, value, onChange, disabled = false, jsonView, jobName }) {
  const { t } = useTranslation('jobDataForm')
  const [view, setViewState] = useState(readView)
  const parsedSchema = useMemo(() => parseSchema(schema), [schema])
  const data = useMemo(() => parseData(value), [value])

  const setView = (next) => {
    setViewState(next)
    try { localStorage.setItem(VIEW_KEY, next) } catch { /* private mode */ }
  }

  const handleData = useCallback((next) => onChange(stringifyData(next)), [onChange])

  if (!parsedSchema?.properties) return jsonView

  const CustomForm = formFor(parsedSchema[FORM_HINT_KEYWORD])
  const fieldCount = Object.keys(parsedSchema.properties).length

  return (
    <div className="jdf-panel">
      <div className="jdf-panel-bar">
        <div className="jdf-view" role="tablist" aria-label={t('view.label')}>
          <button type="button" role="tab" aria-selected={view === 'form'} className={view === 'form' ? 'is-on' : ''} onClick={() => setView('form')}>
            <Icon name="dynamic_form" size={16} />{t('view.form')}
          </button>
          <button type="button" role="tab" aria-selected={view === 'json'} className={view === 'json' ? 'is-on' : ''} onClick={() => setView('json')}>
            <Icon name="data_object" size={16} />{t('view.json')}
          </button>
        </div>
        <span className="jdf-panel-note">
          {CustomForm ? t('view.customNote', { name: jobName }) : t('view.genericNote', { count: fieldCount })}
        </span>
      </div>

      {view === 'json' ? jsonView : data === null ? (
        <div className="jdf-invalid">
          <Icon name="error" size={18} />
          <span>{t('invalidJson')}</span>
          <button type="button" className="btn btn-secondary btn-sm" onClick={() => setView('json')}>{t('openJson')}</button>
        </div>
      ) : (
        <div className="jdf-form">
          {CustomForm ? (
            <Suspense fallback={<div className="jdf-loading">{t('loading')}</div>}>
              <CustomForm schema={parsedSchema} data={data} onChange={handleData} disabled={disabled} />
            </Suspense>
          ) : (
            <SchemaForm schema={parsedSchema} data={data} onChange={handleData} disabled={disabled} />
          )}
        </div>
      )}
    </div>
  )
}

JobDataPanel.propTypes = {
  schema: PropTypes.oneOfType([PropTypes.string, PropTypes.object]),
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  jsonView: PropTypes.node,
  jobName: PropTypes.string,
}

export default JobDataPanel

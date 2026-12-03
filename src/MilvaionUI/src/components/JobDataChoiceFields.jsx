import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import './JobDataChoiceFields.css'
import Select from './Select'

/**
 * Drop-downs for the job data fields whose schema lists allowed values (an enum, or values the worker reads from its own
 * configuration, such as SMTP configurations or AI models). Picking a value writes it into the job data JSON; the JSON
 * editor stays the source of truth, so anything set there shows up here and values outside the list are kept.
 */
function JobDataChoiceFields({ schema, value, onChange, disabled = false }) {
  const { t } = useTranslation('components')
  let parsedSchema = schema

  if (typeof schema === 'string') {
    try {
      parsedSchema = JSON.parse(schema)
    } catch {
      return null
    }
  }

  const properties = parsedSchema?.properties || {}
  const fields = Object.entries(properties).filter(([, prop]) => Array.isArray(prop?.enum) && prop.enum.length > 0)

  if (fields.length === 0)
    return null

  let data = null

  try {
    const parsed = JSON.parse(value || '{}')
    data = parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : null
  } catch {
    data = null
  }

  const required = parsedSchema.required || []

  // The schema uses camelCase; job data written by hand may use another casing. Update the key that is already there.
  const keyFor = (name) => (data ? Object.keys(data).find(k => k.toLowerCase() === name.toLowerCase()) : null) ?? name

  const handleSelect = (name, selected) => {
    if (!data)
      return

    const key = keyFor(name)
    const next = { ...data }

    if (selected === '')
      delete next[key]
    else
      next[key] = selected

    onChange(JSON.stringify(next, null, 2))
  }

  return (
    <div className="job-data-choices">
      <div className="job-data-choices-fields">
        {fields.map(([name, prop]) => {
          const current = data ? data[keyFor(name)] : undefined
          const currentText = current === undefined || current === null ? '' : String(current)
          const isCustom = currentText !== '' && !prop.enum.includes(currentText)

          return (
            <div className="form-group" key={name}>
              <label htmlFor={`job-data-choice-${name}`}>
                {name} {required.includes(name) && <span className="required">*</span>}
              </label>
              <Select
                id={`job-data-choice-${name}`}
                value={currentText}
                onChange={(e) => handleSelect(name, e.target.value)}
                disabled={disabled || !data}
              >
                <option value="">{t('jobDataChoices.notSet')}</option>
                {isCustom && <option value={currentText}>{t('jobDataChoices.custom', { value: currentText })}</option>}
                {prop.enum.map(option => (
                  <option key={option} value={option}>{option}</option>
                ))}
              </Select>
              {prop.description && <small>{prop.description}</small>}
            </div>
          )
        })}
      </div>
      {!data && <small className="job-data-choices-warning">{t('jobDataChoices.invalidJson')}</small>}
    </div>
  )
}

JobDataChoiceFields.propTypes = {
  schema: PropTypes.oneOfType([PropTypes.string, PropTypes.object]),
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default JobDataChoiceFields

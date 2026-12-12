import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import Select from './Select'
import secretService from '../services/secretService'
import { getApiErrorMessage } from '../utils/errorUtils'
import { userCan } from '../utils/permissions'
import './SecretPicker.css'

/**
 * Chooses a project secret by name, with a shortcut that adds a new one right here: its name and value are typed in a
 * small panel under the list, the secret is created and chosen. The value goes to the API once and is never shown
 * again. Without the permission to list secrets (names is null) the name is typed by hand.
 */
function SecretPicker({ id, value, onChange, names, onNamesChange, emptyLabel, suggestedName, placeholder }) {
  const { t } = useTranslation('common')
  const canCreate = names != null && userCan('SecretManagement.Create')

  const [adding, setAdding] = useState(false)
  const [name, setName] = useState('')
  const [secretValue, setSecretValue] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)

  if (names == null) {
    return (
      <input id={id} type="text" className="form-input" value={value || ''} onChange={(e) => onChange(e.target.value)}
        placeholder={placeholder} autoComplete="off" spellCheck={false} />
    )
  }

  const options = value && !names.includes(value) ? [value, ...names] : names

  const open = () => {
    setName(suggestedName && !names.includes(suggestedName) ? suggestedName : '')
    setSecretValue('')
    setError(null)
    setAdding(true)
  }

  const create = async () => {
    const trimmed = name.trim()

    if (!trimmed || !secretValue) {
      setError(t('secretPicker.required'))
      return
    }

    setSaving(true)
    setError(null)

    try {
      await secretService.create({ name: trimmed, value: secretValue })
      onNamesChange?.([...names, trimmed].sort((a, b) => a.localeCompare(b)))
      onChange(trimmed)
      setAdding(false)
      setSecretValue('')
    } catch (err) {
      setError(getApiErrorMessage(err, t('secretPicker.failed')))
    } finally {
      setSaving(false)
    }
  }

  // Enter in the panel adds the secret instead of submitting the surrounding form.
  const onKeyDown = (e) => {
    if (e.key === 'Enter') {
      e.preventDefault()
      create()
    } else if (e.key === 'Escape') {
      e.stopPropagation()
      setAdding(false)
    }
  }

  return (
    <div className="secret-picker">
      <div className="secret-picker-row">
        <Select id={id} className="form-input" value={value || ''} onChange={(e) => onChange(e.target.value)}>
          <option value="">{emptyLabel}</option>
          {options.map(n => <option key={n} value={n}>{n}</option>)}
        </Select>
        {canCreate && (
          <button type="button" className="secret-picker-add" onClick={() => (adding ? setAdding(false) : open())}
            title={t('secretPicker.new')} aria-label={t('secretPicker.new')} aria-expanded={adding}>
            <Icon name={adding ? 'close' : 'add'} size={18} />
          </button>
        )}
      </div>

      {adding && (
        <div className="secret-picker-panel" onKeyDown={onKeyDown}>
          <div className="secret-picker-fields">
            <input type="text" className="form-input" value={name} onChange={(e) => setName(e.target.value)}
              placeholder={t('secretPicker.name')} aria-label={t('secretPicker.name')} autoComplete="off" spellCheck={false} autoFocus />
            <input type="password" className="form-input" value={secretValue} onChange={(e) => setSecretValue(e.target.value)}
              placeholder={t('secretPicker.value')} aria-label={t('secretPicker.value')} autoComplete="new-password" />
            <button type="button" className="btn btn-primary secret-picker-save" onClick={create} disabled={saving}>
              {saving ? t('state.saving') : t('secretPicker.create')}
            </button>
          </div>
          {error && <span className="secret-picker-error">{error}</span>}
        </div>
      )}
    </div>
  )
}

SecretPicker.propTypes = {
  id: PropTypes.string,
  value: PropTypes.string,
  onChange: PropTypes.func.isRequired,
  names: PropTypes.arrayOf(PropTypes.string),
  onNamesChange: PropTypes.func,
  emptyLabel: PropTypes.string,
  suggestedName: PropTypes.string,
  placeholder: PropTypes.string,
}

export default SecretPicker

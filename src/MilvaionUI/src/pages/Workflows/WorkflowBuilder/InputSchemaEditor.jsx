import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import DraftInput from './DraftInput'
import {
  FIELD_TYPES, addField, isFieldSchema, parseSchema, removeField, renameField, schemaFields, setKeyword, setRequired,
} from './inputSchema'

function FieldRow({ field, taken, onChange }) {
  const { t } = useTranslation('builder')
  const { name, type, description, required } = field

  return (
    <div className="wfb-schema-row">
      <DraftInput
        data-field-drop="off"
        value={name}
        aria-label={t('fields.name')}
        check={next => !next ? t('fields.nameNeeded') : taken.includes(next) ? t('fields.nameTaken') : null}
        onCommit={next => onChange(schema => renameField(schema, name, next))}
      />
      <Select
        className="wfb-select"
        value={type}
        onChange={e => onChange(schema => setKeyword(schema, name, 'type', e.target.value))}
        aria-label={t('schema.typeOf', { name })}
      >
        {!FIELD_TYPES.includes(type) && <option value={type}>{type || t('schema.anyType')}</option>}
        {FIELD_TYPES.map(t => <option key={t} value={t}>{t}</option>)}
      </Select>
      <input
        data-field-drop="off"
        className="wfb-input"
        value={description}
        onChange={e => onChange(schema => setKeyword(schema, name, 'description', e.target.value), `schema:${name}:description`)}
        placeholder={t('common:fields.description')}
        aria-label={t('schema.descriptionOf', { name })}
      />
      <label className="wfb-schema-required">
        <input
          type="checkbox"
          checked={required}
          onChange={e => onChange(schema => setRequired(schema, name, e.target.checked))}
          aria-label={t('schema.requiredOf', { name })}
        />
        {t('common:state.required')}
      </label>
      <button
        type="button"
        className="wfb-connection-remove"
        onClick={() => onChange(schema => removeField(schema, name))}
        title={t('fields.remove', { name })}
        aria-label={t('fields.remove', { name })}
      >
        <Icon name="close" size={14} />
      </button>
    </div>
  )
}

/**
 * The JSON Schema of the run input, edited field by field or as JSON.
 *
 * @param {string} text The schema as JSON text; empty for none.
 * @param {(text: string, mergeKey?: string) => void} onChange `mergeKey` is given while typing.
 * @param {string} title Heading; the editor also edits other schemas, such as an approval's form.
 */
function InputSchemaEditor({ text, onChange, title: titleProp, hint: hintProp, emptyNote: emptyNoteProp }) {
  const { t } = useTranslation('builder')
  const title = titleProp ?? t('schema.title')
  const hint = hintProp ?? t('schema.hint')
  const emptyNote = emptyNoteProp ?? t('schema.empty')
  const [mode, setMode] = useLocalStorageState('milvaion.workflowBuilder.schemaMode', 'fields')

  const parsed = parseSchema(text)
  const asFields = !parsed.error && isFieldSchema(parsed.value)
  const showing = asFields ? mode : 'json'
  const fields = asFields ? schemaFields(parsed.value) : []

  const change = (edit, mergeKey) => {
    const next = edit(parsed.value)

    onChange(next === null ? '' : JSON.stringify(next, null, 2), mergeKey)
  }

  return (
    <div className="wfb-setting-field wfb-setting-field--full">
      <div className="wfb-schema-header">
        <span className="wfb-schema-title" title={hint}>{title}</span>
        <div className="wfb-data-views wfb-data-views--inline" role="group" aria-label={t('schema.editorLabel', { title })}>
          <button type="button" className={showing === 'fields' ? 'is-active' : ''} aria-pressed={showing === 'fields'} disabled={!asFields} onClick={() => setMode('fields')}>
            {t('fields.fields')}
          </button>
          <button type="button" className={showing === 'json' ? 'is-active' : ''} aria-pressed={showing === 'json'} onClick={() => setMode('json')}>
            JSON
          </button>
        </div>
      </div>

      {showing === 'fields' ? (
        <div className="wfb-schema-rows">
          {fields.map((field, index) => (
            <FieldRow
              key={index}
              field={field}
              taken={fields.filter(f => f !== field).map(f => f.name)}
              onChange={change}
            />
          ))}
          <div className="wfb-input-add">
            <button type="button" className="wfb-btn-xs" onClick={() => change(addField)}>
              <Icon name="add" size={13} /> {t('fields.add')}
            </button>
            {fields.length === 0 && <span className="wfb-data-note">{emptyNote}</span>}
          </div>
        </div>
      ) : (
        <>
          <textarea
            data-field-drop="off"
            className="wfb-textarea wfb-schema-json"
            rows={Math.min(12, Math.max(4, text.split('\n').length))}
            value={text}
            onChange={e => onChange(e.target.value, 'schema:json')}
            placeholder={'{"type": "object", "properties": {"id": {"type": "string"}}}'}
            aria-label={t('schema.asJson', { title })}
            spellCheck={false}
          />
          {parsed.error
            ? <span className="wfb-data-note wfb-data-note--problem">{parsed.error}</span>
            : !asFields && <span className="wfb-data-note">{t('schema.onlyJson')}</span>}
        </>
      )}
    </div>
  )
}

export default InputSchemaEditor

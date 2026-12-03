import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import DraftInput from './DraftInput'
import {
  FIELD_TYPES, addField, isFieldSchema, parseSchema, removeField, renameField, schemaFields, setKeyword, setRequired,
} from './inputSchema'

function FieldRow({ field, taken, onChange }) {
  const { name, type, description, required } = field

  return (
    <div className="wfb-schema-row">
      <DraftInput
        value={name}
        aria-label="Field name"
        check={next => !next ? 'A name is needed.' : taken.includes(next) ? 'This name is used already.' : null}
        onCommit={next => onChange(schema => renameField(schema, name, next))}
      />
      <Select
        className="wfb-select"
        value={type}
        onChange={e => onChange(schema => setKeyword(schema, name, 'type', e.target.value))}
        aria-label={`Type of ${name}`}
      >
        {!FIELD_TYPES.includes(type) && <option value={type}>{type || 'any / other'}</option>}
        {FIELD_TYPES.map(t => <option key={t} value={t}>{t}</option>)}
      </Select>
      <input
        className="wfb-input"
        value={description}
        onChange={e => onChange(schema => setKeyword(schema, name, 'description', e.target.value), `schema:${name}:description`)}
        placeholder="Description"
        aria-label={`Description of ${name}`}
      />
      <label className="wfb-schema-required">
        <input
          type="checkbox"
          checked={required}
          onChange={e => onChange(schema => setRequired(schema, name, e.target.checked))}
          aria-label={`${name} is required`}
        />
        Required
      </label>
      <button
        type="button"
        className="wfb-connection-remove"
        onClick={() => onChange(schema => removeField(schema, name))}
        title={`Remove ${name}`}
        aria-label={`Remove ${name}`}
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
function InputSchemaEditor({ text, onChange, title = 'Input Schema', hint = 'JSON Schema of the input a run starts with. Expressions read it as input.', emptyNote = 'A run can start with any input.' }) {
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
        <div className="wfb-data-views wfb-data-views--inline" role="group" aria-label={`${title} editor`}>
          <button type="button" className={showing === 'fields' ? 'is-active' : ''} aria-pressed={showing === 'fields'} disabled={!asFields} onClick={() => setMode('fields')}>
            Fields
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
              <Icon name="add" size={13} /> Field
            </button>
            {fields.length === 0 && <span className="wfb-data-note">{emptyNote}</span>}
          </div>
        </div>
      ) : (
        <>
          <textarea
            className="wfb-textarea wfb-schema-json"
            rows={Math.min(12, Math.max(4, text.split('\n').length))}
            value={text}
            onChange={e => onChange(e.target.value, 'schema:json')}
            placeholder={'{"type": "object", "properties": {"id": {"type": "string"}}}'}
            aria-label={`${title} as JSON`}
            spellCheck={false}
          />
          {parsed.error
            ? <span className="wfb-data-note wfb-data-note--problem">{parsed.error}</span>
            : !asFields && <span className="wfb-data-note">This schema can only be edited as JSON.</span>}
        </>
      )}
    </div>
  )
}

export default InputSchemaEditor

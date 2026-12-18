import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import { useLocalStorageState } from '../../../hooks/useLocalStorageState'
import ValuePreviews from './ExpressionPreview'
import { TemplateInput } from './ExpressionField'
import DraftInput from './DraftInput'
import { parseInput } from './workflowDoc'
import FieldTextarea from './FieldTextarea'
import FileField from '../../../components/JobDataForm/FileField'
import { isFileRef } from '../../../utils/fileRefs'
import { allowFieldDrop, readFieldDrop, fieldExpression, fieldName, insertIntoJson } from './expressions'

// Names of the fields for guided tours (data-tour; see klavoz.map.json).
const NAME_TOUR = 'step-input.field-name'
const VALUE_TOUR = 'step-input.field-value'
const JSON_TOUR = 'step-input.json'

/** A value that is not a text, edited as JSON. Half-typed JSON stays here until it parses. */
function JsonValueInput({ name, value, context, onChange }) {
  const { t } = useTranslation('builder')
  const [json, setJson] = useState(() => JSON.stringify(value, null, 2))
  const [problem, setProblem] = useState(null)

  // Undo, or another editor of the same value. The user's own formatting is left alone.
  useEffect(() => {
    setJson(prev => {
      try {
        if (JSON.stringify(JSON.parse(prev)) === JSON.stringify(value)) return prev
      } catch {
        // Half-typed text gives way to a value that changed from outside.
      }

      return JSON.stringify(value, null, 2)
    })
    setProblem(null)
  }, [value])

  const change = (text) => {
    setJson(text)

    let parsed

    try {
      parsed = JSON.parse(text)
    } catch (err) {
      setProblem(err.message)
      return
    }

    setProblem(null)
    onChange(parsed)
  }

  return (
    <>
      <FieldTextarea
        data-tour={VALUE_TOUR}
        value={json}
        onChange={change}
        insert={insertIntoJson}
        rows={Math.min(8, json.split('\n').length)}
        aria-label={t('input.valueOf', { name })}
      />
      {problem
        ? <span className="wfb-data-note wfb-data-note--problem">{t('input.notTaken', { problem })}</span>
        : <ValuePreviews value={value} context={context} />}
    </>
  )
}

function InputRow({ name, value, taken, context, fileHint, onRename, onChange, onRemove }) {
  const { t } = useTranslation('builder')
  const isText = typeof value === 'string'
  // A field the job marks with [FileInput] shows the uploader while it is empty or holds a file ref; an expression
  // ({{ steps.x.output.file }}) is edited as text.
  const [asFile, setAsFile] = useState(() => !!fileHint && (value === '' || isFileRef(value)))
  const kind = asFile && fileHint ? 'file' : isText ? 'text' : 'json'

  const changeKind = (kind) => {
    setAsFile(kind === 'file')

    if (kind === 'file') {
      onChange(isFileRef(value) ? value : '')
      return
    }

    if (kind === 'text') {
      if (isText) return

      onChange(JSON.stringify(value))
      return
    }

    let parsed

    try {
      parsed = JSON.parse(value)
    } catch {
      parsed = value === '' ? {} : [value]
    }

    onChange(typeof parsed === 'string' ? [parsed] : parsed)
  }

  return (
    <div className="wfb-input-row">
      <div className="wfb-input-row-head">
        <DraftInput
          data-tour={NAME_TOUR}
          value={name}
          aria-label={t('fields.name')}
          check={next => !next ? t('fields.nameNeeded') : taken.includes(next) ? t('fields.nameTaken') : null}
          onCommit={onRename}
        />
        <Select data-tour="step-input.field-kind" className="wfb-select" value={kind} onChange={e => changeKind(e.target.value)} aria-label={t('input.kindOf', { name })}>
          {fileHint && <option value="file">{t('input.file')}</option>}
          <option value="text">{t('input.text')}</option>
          <option value="json">JSON</option>
        </Select>
        <button data-tour="step-input.remove-field" type="button" className="wfb-connection-remove" onClick={onRemove} title={t('fields.remove', { name })} aria-label={t('fields.remove', { name })}>
          <Icon name="close" size={14} />
        </button>
      </div>

      {kind === 'file'
        ? <FileField value={isFileRef(value) ? value : undefined} onChange={ref => onChange(ref ?? '')} hint={fileHint} ariaLabel={t('input.valueOf', { name })} />
        : isText
        ? <TemplateInput tour={VALUE_TOUR} value={value} onChange={onChange} context={context} ariaLabel={t('input.valueOf', { name })} />
        : <JsonValueInput name={name} value={value} context={context} onChange={onChange} />}
    </div>
  )
}

function FieldRows({ value, context, schemaFields, onChange, emptyNote }) {
  const { t } = useTranslation('builder')
  const entries = Object.entries(value ?? {})
  const names = entries.map(([name]) => name)
  const missing = schemaFields.filter(f => !f.name.includes('.') && !names.includes(f.name))

  const write = (next) => onChange(next.length > 0 ? JSON.stringify(Object.fromEntries(next), null, 2) : '')

  const add = (name, initial) => {
    let unique = name

    for (let n = 2; names.includes(unique); n++) unique = `${name}_${n}`

    write([...entries, [unique, initial]])
  }

  const onDrop = (event) => {
    const field = readFieldDrop(event)

    if (field) add(fieldName(field), fieldExpression(field))
  }

  return (
    <div className="wfb-input-rows" onDragOver={allowFieldDrop} onDrop={onDrop}>
      {entries.map(([name, child], index) => (
        <InputRow
          key={name}
          name={name}
          value={child}
          taken={names.filter(n => n !== name)}
          context={context}
          fileHint={schemaFields.find(f => f.name === name)?.file}
          onRename={next => write(entries.map((entry, i) => i === index ? [next, entry[1]] : entry))}
          onChange={next => write(entries.map((entry, i) => i === index ? [name, next] : entry))}
          onRemove={() => write(entries.filter((_, i) => i !== index))}
        />
      ))}

      {entries.length === 0 && (
        <span className="wfb-data-note">{emptyNote ?? t('input.empty')}</span>
      )}

      <div className="wfb-input-add">
        <button data-tour="step-input.add-field" type="button" className="wfb-btn-xs" onClick={() => add('field', '')}>
          <Icon name="add" size={13} /> {t('fields.add')}
        </button>
        {missing.map(f => (
          <button
            key={f.name}
            type="button"
            data-tour="step-input.add-known-field"
            className="wfb-btn-xs"
            onClick={() => add(f.name, '')}
            title={f.description || t('input.typeField', { type: f.type })}
          >
            <Icon name="add" size={13} /> {f.name}
          </button>
        ))}
      </div>
    </div>
  )
}

/**
 * The input of a Task step: a JSON object merged over the job's own data, edited field by field
 * or as JSON.
 *
 * @param {string} text The input as JSON text; empty for none.
 * @param {object} context Data the previews are evaluated against.
 * @param {object[]} schemaFields Fields to offer: those of the job's data, or of the input schema of the workflow a step runs.
 * @param {string} title Heading; `hint` says what happens to the input.
 */
function InputEditor({ text, onChange, context, schemaFields = [], emptyNote, title: titleProp, hint: hintProp }) {
  const { t } = useTranslation('builder')
  const title = titleProp ?? t('input.title')
  const hint = hintProp ?? t('input.hint')
  const [mode, setMode] = useLocalStorageState('fulow.workflowBuilder.inputMode', 'fields')

  const parsed = parseInput(text)
  const showing = parsed.error ? 'json' : mode

  return (
    <div className="wfb-field">
      <div className="wfb-field-header">
        <label><InfoTip text={<>{hint} {t('input.expressionsHint', { example: '{{ steps.load.result.id }}' })}</>} />{title}</label>
        <div className="wfb-data-views wfb-data-views--inline" role="group" aria-label={t('input.editorLabel')}>
          <button
            type="button"
            data-tour="step-input.fields-view"
            className={showing === 'fields' ? 'is-active' : ''}
            aria-pressed={showing === 'fields'}
            disabled={!!parsed.error}
            onClick={() => setMode('fields')}
          >
            {t('fields.fields')}
          </button>
          <button
            type="button"
            data-tour="step-input.json-view"
            className={showing === 'json' ? 'is-active' : ''}
            aria-pressed={showing === 'json'}
            onClick={() => setMode('json')}
          >
            JSON
          </button>
        </div>
      </div>

      {showing === 'fields'
        ? <FieldRows value={parsed.value} context={context} schemaFields={schemaFields} onChange={onChange} emptyNote={emptyNote} />
        : (
          <>
            <FieldTextarea
              data-tour={JSON_TOUR}
              value={text}
              onChange={onChange}
              insert={insertIntoJson}
              rows={Math.min(16, Math.max(5, text.split('\n').length))}
              placeholder={'{"key": "value"}'}
              aria-label={t('input.asJson')}
            />
            {parsed.error
              ? <span className="wfb-data-note wfb-data-note--problem">{parsed.error}</span>
              : <ValuePreviews value={parsed.value} context={context} />}
          </>
        )}
    </div>
  )
}

export default InputEditor

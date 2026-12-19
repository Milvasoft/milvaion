import { useId } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import { editorKindIn, languageLabel, normalizeEditorHint } from '../../utils/editorHints'
import { FILE_HINT_KEYWORD, normalizeFileHint } from '../../utils/fileRefs'
import FileField from './FileField'
import { getAt, keyIn, labelOf, requiredOf, setAt, isEmptyValue } from './jobDataModel'
import {
  AddButton, ChipInput, ChoiceSelect, CodeField, DateTimeField, Field, FieldGrid,
  JsonValueField, KeyValueEditor, NumberInput, Section, Switch, TextInput,
} from './fields'

/*
 * A form generated from a job data JSON schema, for workers without a form of their own. Each property gets the input its
 * schema calls for: a switch for a boolean, a drop-down for an enum, a picker for a date, a code editor where the worker
 * asked for one, a key/value table for a dictionary, chips for a list of values, a folding group for a nested object and
 * repeatable cards for a list of objects. Short fields share a two-column grid; larger ones take a whole row.
 */

const isScalarSchema = (s) => ['string', 'integer', 'number', 'boolean'].includes(s?.type)

/** Whether a property is drawn as a large block (a whole row) rather than a grid cell. */
function isBlock(prop) {
  if (!prop) return true
  if (prop['x-fulow-editor']) return true
  if (prop[FILE_HINT_KEYWORD]) return true
  if (prop.type === 'object' || prop.type === 'array' || prop.type === undefined) return true
  return false
}

/** One property, by its schema. */
export function SchemaField({ name, prop, value, onChange, required = false, disabled = false, label, data }) {
  const { t } = useTranslation('jobDataForm')
  const id = useId()
  const title = label ?? labelOf(name)
  const hint = prop?.description
  const hinted = normalizeEditorHint(prop?.['x-fulow-editor'])
  // A code field whose language the user picks (a script) is coloured as the language chosen in the same job data.
  const editor = hinted && { ...hinted, kind: editorKindIn(hinted, data) }
  const fileHint = normalizeFileHint(prop?.[FILE_HINT_KEYWORD])

  // File picker: uploads the file and stores its fulow:// ref.
  if (fileHint && (prop.type === undefined || prop.type === 'string')) {
    return (
      <Field label={title} required={required} hint={hint} htmlFor={id} span>
        <FileField id={id} value={typeof value === 'string' ? value : undefined} onChange={onChange} hint={fileHint} disabled={disabled} ariaLabel={title} />
      </Field>
    )
  }

  // Code editor the worker asked for.
  if (editor && (prop.type === undefined || prop.type === 'string')) {
    return (
      <Field label={title} required={required} hint={hint} htmlFor={id} span aside={<span className="jdf-kind">{t(`kinds.${editor.kind}`, { defaultValue: editor.kind })}</span>}>
        <CodeField id={id} value={typeof value === 'string' ? value : undefined} onChange={onChange} kind={editor.kind} dialect={editor.dialect} disabled={disabled} ariaLabel={title} />
      </Field>
    )
  }

  if (Array.isArray(prop?.enum) && prop.enum.length > 0) {
    const isLanguage = name.toLowerCase() === 'language'

    return (
      <Field label={title} required={required} hint={hint} htmlFor={id}>
        <ChoiceSelect
          id={id}
          value={value}
          onChange={onChange}
          options={isLanguage ? prop.enum.map(value => ({ value, label: languageLabel(value) })) : prop.enum}
          placeholder={prop.default !== undefined ? t('defaultValue', { value: isLanguage ? languageLabel(prop.default) : prop.default }) : undefined}
          disabled={disabled}
          ariaLabel={title}
        />
      </Field>
    )
  }

  switch (prop?.type) {
    case 'boolean':
      return (
        <div className="jdf-field">
          <Switch
            checked={value === undefined ? prop.default === true : value === true}
            onChange={onChange}
            label={title}
            hint={hint}
            disabled={disabled}
          />
        </div>
      )

    case 'integer':
    case 'number':
      return (
        <Field label={title} required={required} hint={hint} htmlFor={id}>
          <NumberInput
            id={id}
            value={typeof value === 'number' ? value : undefined}
            onChange={onChange}
            integer={prop.type === 'integer'}
            placeholder={prop.default !== undefined ? String(prop.default) : undefined}
            disabled={disabled}
          />
        </Field>
      )

    case 'string':
      if (['date-time', 'date', 'time'].includes(prop.format)) {
        return (
          <Field label={title} required={required} hint={hint} htmlFor={id}>
            <DateTimeField id={id} value={value} onChange={onChange} format={prop.format} disabled={disabled} ariaLabel={title} />
          </Field>
        )
      }
      return (
        <Field label={title} required={required} hint={hint} htmlFor={id}>
          <TextInput
            id={id}
            value={typeof value === 'string' || typeof value === 'number' ? value : undefined}
            onChange={onChange}
            placeholder={prop.default !== undefined ? String(prop.default) : undefined}
            type={prop.format === 'email' ? 'email' : prop.format === 'uri' ? 'url' : 'text'}
            mono={prop.format === 'uri' || prop.format === 'uuid'}
            disabled={disabled}
          />
        </Field>
      )

    case 'array': {
      const items = prop.items ?? {}
      if (items.type === 'object' && items.properties) {
        return (
          <Field label={title} required={required} hint={hint} span>
            <ObjectList schema={items} value={Array.isArray(value) ? value : undefined} onChange={onChange} disabled={disabled} itemLabel={title} />
          </Field>
        )
      }
      if (isScalarSchema(items)) {
        return (
          <Field label={title} required={required} hint={hint} htmlFor={id} span>
            <ChipInput
              id={id}
              value={Array.isArray(value) ? value : undefined}
              onChange={onChange}
              itemType={items.type === 'integer' ? 'integer' : items.type === 'number' ? 'number' : 'string'}
              placeholder={t('chips.placeholder')}
              disabled={disabled}
            />
          </Field>
        )
      }
      break
    }

    case 'object': {
      if (prop.additionalProperties && !prop.properties) {
        const valueType = prop.additionalProperties.type
        return (
          <Field label={title} required={required} hint={hint} span>
            <KeyValueEditor
              value={value && typeof value === 'object' && !Array.isArray(value) ? value : undefined}
              onChange={onChange}
              valueType={valueType === 'integer' || valueType === 'number' ? valueType : valueType === 'string' ? 'string' : 'any'}
              disabled={disabled}
            />
          </Field>
        )
      }
      if (prop.properties && Object.keys(prop.properties).length > 0) {
        const filled = value && typeof value === 'object' && Object.keys(value).length > 0
        return (
          <div className="jdf-field is-span">
            <Section title={title} hint={hint} defaultOpen={required || !!filled} badge={filled ? <span className="jdf-set-dot" title={t('isSet')} /> : null}>
              {hint && <p className="jdf-section-desc">{hint}</p>}
              <SchemaFields schema={prop} data={value && typeof value === 'object' ? value : {}} onChange={(next) => onChange(isEmptyValue(next) ? undefined : next)} disabled={disabled} />
            </Section>
          </div>
        )
      }
      break
    }

    default:
      break
  }

  // Anything else (an untyped value, an object without known properties): JSON.
  return (
    <Field label={title} required={required} hint={hint} htmlFor={id} span aside={<span className="jdf-kind">JSON</span>}>
      <JsonValueField id={id} value={value} onChange={onChange} disabled={disabled} ariaLabel={title} minHeight={90} />
    </Field>
  )
}

SchemaField.propTypes = {
  data: PropTypes.object,
  name: PropTypes.string.isRequired,
  prop: PropTypes.object,
  value: PropTypes.any,
  onChange: PropTypes.func.isRequired,
  required: PropTypes.bool,
  disabled: PropTypes.bool,
  label: PropTypes.node,
}

/**
 * The properties of an object schema as fields. `only` and `exclude` pick a subset, for forms that draw some fields
 * themselves and leave the rest to this. Required fields come first, then the rest in schema order. Code in a language
 * the job lets you choose is what the job is about: it follows the required fields, before the optional ones.
 */
export function SchemaFields({ schema, data, onChange, disabled = false, only, exclude, labels }) {
  const required = requiredOf(schema)
  const entries = Object.entries(schema?.properties ?? {})
    .filter(([name]) => (!only || only.includes(name)) && (!exclude || !exclude.includes(name)))

  const ordered = [
    ...entries.filter(([name]) => required.includes(name)),
    ...entries.filter(([name]) => !required.includes(name)),
  ]

  const isMain = (prop) => !!normalizeEditorHint(prop?.['x-fulow-editor'])?.selectable
  const main = ordered.filter(([, prop]) => isMain(prop))
  const allCells = ordered.filter(([, prop]) => !isBlock(prop))
  const first = main.length > 0 ? allCells.filter(([name]) => required.includes(name)) : allCells
  const cells = allCells.filter(entry => !first.includes(entry))
  const blocks = ordered.filter(([, prop]) => isBlock(prop) && !isMain(prop))

  const render = ([name, prop]) => (
    <SchemaField
      key={name}
      name={name}
      prop={prop}
      label={labels?.[name]}
      value={getAt(data, [name])}
      onChange={(v) => onChange(setAt(data, [keyIn(data, name)], v))}
      required={required.includes(name)}
      disabled={disabled}
      data={data}
    />
  )

  return (
    <div className="jdf-fields">
      {first.length > 0 && <FieldGrid>{first.map(render)}</FieldGrid>}
      {main.map(render)}
      {cells.length > 0 && <FieldGrid>{cells.map(render)}</FieldGrid>}
      {blocks.map(render)}
    </div>
  )
}

SchemaFields.propTypes = {
  schema: PropTypes.object,
  data: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  only: PropTypes.arrayOf(PropTypes.string),
  exclude: PropTypes.arrayOf(PropTypes.string),
  labels: PropTypes.object,
}

/** A list of objects as cards that can be added and removed. */
export function ObjectList({ schema, value, onChange, disabled = false, itemLabel, renderItem }) {
  const { t } = useTranslation('jobDataForm')
  const items = Array.isArray(value) ? value : []

  const update = (index, next) => {
    const list = items.map((item, i) => (i === index ? next : item))
    onChange(list)
  }

  const remove = (index) => {
    const list = items.filter((_, i) => i !== index)
    onChange(list.length > 0 ? list : undefined)
  }

  return (
    <div className="jdf-objlist">
      {items.map((item, index) => (
        <div className="jdf-objcard" key={index}>
          <div className="jdf-objcard-head">
            <span>{itemLabel} #{index + 1}</span>
            {!disabled && (
              <button type="button" className="jdf-icon-btn" onClick={() => remove(index)} title={t('list.remove')} aria-label={t('list.remove')}>
                <Icon name="delete" size={16} />
              </button>
            )}
          </div>
          {renderItem
            ? renderItem(item ?? {}, (next) => update(index, next))
            : <SchemaFields schema={schema} data={item ?? {}} onChange={(next) => update(index, next)} disabled={disabled} />}
        </div>
      ))}
      {!disabled && <AddButton onClick={() => onChange([...items, {}])}>{t('list.add')}</AddButton>}
    </div>
  )
}

ObjectList.propTypes = {
  schema: PropTypes.object,
  value: PropTypes.array,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
  itemLabel: PropTypes.node,
  renderItem: PropTypes.func,
}

/** The generic form for a whole job data object. */
function SchemaForm({ schema, data, onChange, disabled = false }) {
  return <SchemaFields schema={schema} data={data} onChange={onChange} disabled={disabled} />
}

SchemaForm.propTypes = {
  schema: PropTypes.object,
  data: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default SchemaForm

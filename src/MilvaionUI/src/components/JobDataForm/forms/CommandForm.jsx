import { useId, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../Icon'
import { sniffLanguage } from '../../CodeEditor/languages'
import { EDITOR_KINDS, normalizeEditorHint } from '../../../utils/editorHints'
import { getAt, keyIn, schemaAt, setAt } from '../jobDataModel'
import { AddButton, ChoiceSelect, CodeField, Field, KeyValueEditor, Section, TextInput } from '../fields'
import { EnumOrText, Note, OtherSettings } from './workerFormParts'
import { enumOf, moveItem, previewCommandLine } from './workerFormUtils'

const DRAWN = ['command', 'parameters', 'standardInput', 'fileName', 'arguments']
const CONFIGURED_KEYS = ['command', 'parameters']
const ADHOC_KEYS = ['fileName', 'arguments']

const hasValue = (v) => v !== undefined && v !== null && v !== '' && !(Array.isArray(v) && v.length === 0) && !(typeof v === 'object' && !Array.isArray(v) && Object.keys(v).length === 0)

let argSeq = 0
const nextArgId = () => `a${++argSeq}`

/** Ordered list of arguments: each one its own row, movable up and down, since their order matters. */
function ArgumentList({ value, onChange, disabled }) {
  const { t } = useTranslation('workerForms')
  const items = Array.isArray(value) ? value.map(v => (v === null || v === undefined ? '' : String(v))) : []
  // Stable row ids so typing does not lose focus when rows move; rebuilt when the count changes from outside.
  const idsRef = useRef([])
  if (idsRef.current.length !== items.length) {
    const ids = idsRef.current.slice(0, items.length)
    while (ids.length < items.length) ids.push(nextArgId())
    idsRef.current = ids
  }

  const emit = (list, ids) => {
    if (ids) idsRef.current = ids
    onChange(list.length > 0 ? list : undefined)
  }

  const move = (from, to) => emit(moveItem(items, from, to), moveItem(idsRef.current, from, to))
  const remove = (index) => emit(items.filter((_, i) => i !== index), idsRef.current.filter((_, i) => i !== index))
  const update = (index, text) => emit(items.map((v, i) => (i === index ? text : v)))
  const add = () => emit([...items, ''], [...idsRef.current, nextArgId()])

  return (
    <div className="cmdf-args">
      {items.length === 0 && <div className="cmdf-args-empty">{t('cmd.noArguments')}</div>}
      {items.map((arg, index) => (
        <div className="cmdf-arg" key={idsRef.current[index]}>
          <span className="cmdf-arg-index">{index + 1}</span>
          <input
            className="jdf-input is-mono"
            value={arg}
            disabled={disabled}
            spellCheck={false}
            placeholder={t('cmd.argumentPlaceholder')}
            aria-label={t('cmd.argumentN', { n: index + 1 })}
            onChange={(e) => update(index, e.target.value)}
          />
          <div className="cmdf-arg-actions">
            <button type="button" className="jdf-icon-btn cmdf-move" disabled={disabled || index === 0} onClick={() => move(index, index - 1)} title={t('cmd.moveUp')} aria-label={t('cmd.moveUp')}>
              <Icon name="arrow_upward" size={16} />
            </button>
            <button type="button" className="jdf-icon-btn cmdf-move" disabled={disabled || index === items.length - 1} onClick={() => move(index, index + 1)} title={t('cmd.moveDown')} aria-label={t('cmd.moveDown')}>
              <Icon name="arrow_downward" size={16} />
            </button>
            <button type="button" className="jdf-icon-btn" disabled={disabled} onClick={() => remove(index)} title={t('cmd.removeArgument')} aria-label={t('cmd.removeArgument')}>
              <Icon name="close" size={16} />
            </button>
          </div>
        </div>
      ))}
      {!disabled && <AddButton onClick={add}>{t('cmd.addArgument')}</AddButton>}
    </div>
  )
}

ArgumentList.propTypes = { value: PropTypes.array, onChange: PropTypes.func.isRequired, disabled: PropTypes.bool }

/**
 * Job data form of the command worker. A job runs either a command the worker configures (picked by name, with values for
 * its declared parameters) or, where the worker allows it, any executable with its own arguments; both may feed text to
 * the program's standard input.
 */
function CommandForm({ schema, data, onChange, disabled = false }) {
  const { t } = useTranslation('workerForms')
  const ids = { command: useId(), fileName: useId(), stdin: useId(), lang: useId() }

  const isAdHocData = hasValue(getAt(data, 'fileName')) || hasValue(getAt(data, 'arguments'))
  const [modeState, setModeState] = useState(isAdHocData ? 'adhoc' : 'configured')
  // The data decides when it clearly belongs to one mode (JSON edited by hand); otherwise the user's last choice holds.
  const isConfiguredData = hasValue(getAt(data, 'command')) || hasValue(getAt(data, 'parameters'))
  const mode = isAdHocData && !isConfiguredData ? 'adhoc' : isConfiguredData && !isAdHocData ? 'configured' : modeState
  // What the other mode held, so switching back and forth does not lose it.
  const stash = useRef({})
  const [pickedLang, setPickedLang] = useState(null)

  const set = (name, value) => onChange(setAt(data, name, value))

  const switchMode = (next) => {
    if (next === mode) return
    const leaving = next === 'adhoc' ? CONFIGURED_KEYS : ADHOC_KEYS
    const entering = next === 'adhoc' ? ADHOC_KEYS : CONFIGURED_KEYS
    let out = data
    const kept = {}
    for (const key of leaving) {
      kept[key] = getAt(data, key)
      out = setAt(out, keyIn(out, key), undefined)
    }
    for (const key of entering)
      if (stash.current[key] !== undefined && !hasValue(getAt(out, key))) out = setAt(out, key, stash.current[key])
    stash.current = { ...stash.current, ...kept }
    setModeState(next)
    onChange(out)
  }

  const commands = enumOf(schema, 'command')
  const parameters = getAt(data, 'parameters')
  const fileName = getAt(data, 'fileName')
  const args = getAt(data, 'arguments')
  const stdin = getAt(data, 'standardInput')
  const stdinText = typeof stdin === 'string' ? stdin : undefined

  const hint = normalizeEditorHint(schemaAt(schema, 'standardInput')?.['x-milvaion-editor'])
  const lang = pickedLang ?? sniffLanguage(stdinText ?? '') ?? (hint?.kind && hint.kind !== 'text' ? hint.kind : null) ?? 'shell'
  const langOptions = EDITOR_KINDS.map(k => ({ value: k, label: t(`jobDataForm:kinds.${k}`, { defaultValue: k }) }))
  const preview = mode === 'adhoc' && (hasValue(fileName) || hasValue(args)) ? previewCommandLine(fileName ?? '', Array.isArray(args) ? args : []) : ''

  return (
    <div className="cmdf">
      <div className="cmdf-mode" role="radiogroup" aria-label={t('cmd.mode')}>
        {[
          { id: 'configured', icon: 'terminal', title: t('cmd.configured'), desc: t('cmd.configuredDesc') },
          { id: 'adhoc', icon: 'bolt', title: t('cmd.adhoc'), desc: t('cmd.adhocDesc') },
        ].map(card => (
          <button
            type="button"
            key={card.id}
            role="radio"
            aria-checked={mode === card.id}
            className={`cmdf-mode-card${mode === card.id ? ' is-on' : ''}`}
            disabled={disabled}
            onClick={() => switchMode(card.id)}
          >
            <Icon name={card.icon} size={20} />
            <span className="cmdf-mode-text">
              <strong>{card.title}</strong>
              <small>{card.desc}</small>
            </span>
          </button>
        ))}
      </div>

      {mode === 'configured' ? (
        <>
          <Field label={t('cmd.command')} required htmlFor={ids.command} hint={commands.length === 0 ? t('cmd.commandFreeHint') : t('cmd.commandHint')}>
            <EnumOrText
              id={ids.command}
              options={commands}
              value={getAt(data, 'command')}
              onChange={(v) => set('command', v)}
              placeholder={commands.length > 0 ? t('cmd.pickCommand') : t('cmd.commandPlaceholder')}
              disabled={disabled}
              ariaLabel={t('cmd.command')}
            />
          </Field>
          <Field label={t('cmd.parameters')} hint={t('cmd.parametersHint')}>
            <KeyValueEditor
              value={parameters && typeof parameters === 'object' && !Array.isArray(parameters) ? parameters : undefined}
              onChange={(v) => set('parameters', v)}
              keyPlaceholder={t('cmd.paramName')}
              valuePlaceholder={t('cmd.paramValue')}
              valueType="any"
              disabled={disabled}
            />
          </Field>
        </>
      ) : (
        <>
          <Note tone="warning" icon="shield">{t('cmd.adhocNote')}</Note>
          <Field label={t('cmd.fileName')} required htmlFor={ids.fileName} hint={t('cmd.fileNameHint')}>
            <TextInput id={ids.fileName} value={typeof fileName === 'string' ? fileName : undefined} onChange={(v) => set('fileName', v)} placeholder="/usr/bin/python3" disabled={disabled} mono />
          </Field>
          <Field label={t('cmd.arguments')} hint={t('cmd.argumentsHint')}>
            <ArgumentList value={Array.isArray(args) ? args : undefined} onChange={(v) => set('arguments', v)} disabled={disabled} />
          </Field>
          {preview && (
            <div className="cmdf-preview" aria-label={t('cmd.preview')}>
              <span className="cmdf-preview-label">{t('cmd.preview')}</span>
              <code>{preview}</code>
            </div>
          )}
        </>
      )}

      <Section title={t('cmd.stdin')} icon="input" defaultOpen={!!stdinText} hint={t('cmd.stdinHint')} badge={stdinText ? <span className="jdf-set-dot" /> : null}>
        <div className="cmdf-stdin-bar">
          <span className="jdf-hint">{t('cmd.stdinDesc')}</span>
          <div className="cmdf-lang">
            <label className="jdf-label" htmlFor={ids.lang}>{t('cmd.highlight')}</label>
            <ChoiceSelect id={ids.lang} value={lang} onChange={(v) => setPickedLang(v ?? null)} options={langOptions} placeholder={false} ariaLabel={t('cmd.highlight')} />
          </div>
        </div>
        <CodeField id={ids.stdin} value={stdinText} onChange={(v) => set('standardInput', v)} kind={lang} disabled={disabled} ariaLabel={t('cmd.stdin')} minHeight={160} />
      </Section>

      <OtherSettings schema={schema} data={data} onChange={onChange} disabled={disabled} drawn={DRAWN} />
    </div>
  )
}

CommandForm.propTypes = {
  schema: PropTypes.object.isRequired,
  data: PropTypes.object.isRequired,
  onChange: PropTypes.func.isRequired,
  disabled: PropTypes.bool,
}

export default CommandForm

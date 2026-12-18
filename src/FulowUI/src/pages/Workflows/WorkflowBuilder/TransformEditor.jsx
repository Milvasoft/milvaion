import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import workflowService from '../../../services/workflowService'
import {
  AGGREGATE_FUNCTIONS, FILTER_OPERATORS, MAX_ITEMS, VALUELESS_OPERATORS,
  modeOf, sampleDocument, switchMode, transformProblem,
} from './transform'

/** A list of rows with an add button, for the conditions, fields and aggregations of a simple mode. */
function Rows({ items, onChange, blank, render, addLabel, addTour }) {
  const { t } = useTranslation('transform')
  const list = Array.isArray(items) ? items : []
  const set = (index, changes) => onChange(list.map((item, i) => i === index ? { ...item, ...changes } : item))

  return (
    <>
      {list.map((item, index) => (
        <div key={index} className="wfb-input-row">
          <div className="wfb-input-row-head">
            {render(item, changes => set(index, changes), index)}
            <button data-tour="transform.remove-row" type="button" className="wfb-connection-remove" onClick={() => onChange(list.filter((_, i) => i !== index))} title={t('editor.remove')} aria-label={t('editor.remove')}>
              <Icon name="close" size={14} />
            </button>
          </div>
        </div>
      ))}
      <div className="wfb-input-add">
        <button type="button" data-tour={addTour} className="wfb-btn-xs" disabled={list.length >= MAX_ITEMS} onClick={() => onChange([...list, blank()])}>
          <Icon name="add" size={13} /> {addLabel}
        </button>
      </div>
    </>
  )
}

/** A plain text input that writes on every change; `drop` says how it takes a dragged field (see FieldDropZone). */
const TextInput = ({ value, onChange, placeholder, label, drop = 'off', tour }) => (
  <input data-tour={tour} data-field-drop={drop} className="wfb-input" value={value ?? ''} placeholder={placeholder} aria-label={label} onChange={e => onChange(e.target.value)} />
)

/** Parses a typed filter value: JSON when it parses (numbers, true, null), else the text itself. */
const typedValue = (text) => {
  try { return JSON.parse(text) } catch { return text }
}

/**
 * The configuration of a Transform node: a JSONata expression, or a Filter, Map or Aggregate the
 * server turns into one. "Test" runs it on the data of the last run (or an empty one) on the server.
 */
function TransformEditor({ step, onChange, context }) {
  const { t } = useTranslation('transform')
  const config = step.config ?? {}
  const mode = modeOf(config)
  const [preview, setPreview] = useState(null)
  const problem = transformProblem(config)

  const set = (changes) => onChange({ ...config, ...changes })

  const test = async () => {
    setPreview({ state: 'loading' })

    try {
      const response = await workflowService.previewTransform(config, sampleDocument(context))
      const data = response?.data ?? response

      setPreview(data?.error
        ? { state: 'error', message: data.error, expression: data.expression }
        : { state: 'value', value: data?.result ?? null, expression: data?.expression, durationMs: data?.durationMs })
    } catch (err) {
      setPreview({ state: 'error', message: err.isValidationError ? err.message : t('editor.previewFailed') })
    }
  }

  return (
    <>
      <div className="wfb-field">
        <label><InfoTip text={t(`modeHints.${mode}`)} />{t('editor.mode')}</label>
        <Select data-tour="transform.mode" className="wfb-select" value={mode} onChange={e => { setPreview(null); onChange(switchMode(config, e.target.value)) }} aria-label={t('editor.mode')}>
          {['jsonata', 'filter', 'map', 'aggregate'].map(m => <option key={m} value={m}>{t(`modes.${m}`)}</option>)}
        </Select>
      </div>

      {mode === 'jsonata' && (
        <div className="wfb-field">
          <label><InfoTip text={t('editor.expressionHint')} />{t('editor.expression')}</label>
          <textarea
            data-tour="transform.expression"
            data-field-drop="path"
            className="wfb-input wfb-code-input"
            rows={8}
            spellCheck={false}
            value={config.expression ?? ''}
            placeholder={'steps.load.result.items[price > 10].{ "id": id, "total": price * qty }'}
            onChange={e => set({ expression: e.target.value })}
            aria-label={t('editor.expression')}
          />
        </div>
      )}

      {mode !== 'jsonata' && (
        <div className="wfb-field">
          <label><InfoTip text={t('editor.sourceHint')} />{t('editor.source')}</label>
          <TextInput tour="transform.source" value={config.source} onChange={source => set({ source })} placeholder="steps.load.result.items" label={t('editor.source')} drop="path" />
        </div>
      )}

      {mode === 'filter' && (
        <div className="wfb-field">
          <label>{t('editor.conditions')}</label>
          <Select data-tour="transform.match" className="wfb-select" value={config.match === 'any' ? 'any' : 'all'} onChange={e => set({ match: e.target.value })} aria-label={t('editor.match')}>
            <option value="all">{t('editor.matchAll')}</option>
            <option value="any">{t('editor.matchAny')}</option>
          </Select>
          <Rows
            items={config.conditions}
            onChange={conditions => set({ conditions })}
            blank={() => ({ field: '', operator: 'eq', value: '' })}
            addLabel={t('editor.addCondition')}
            addTour="transform.add-condition"
            render={(item, change, index) => (
              <>
                <TextInput tour="transform.condition-field" value={item.field} onChange={field => change({ field })} placeholder="status" label={t('editor.fieldOf', { n: index + 1 })} />
                <Select data-tour="transform.condition-operator" className="wfb-select" value={item.operator ?? 'eq'} onChange={e => change({ operator: e.target.value })} aria-label={t('editor.operatorOf', { n: index + 1 })}>
                  {FILTER_OPERATORS.map(op => <option key={op} value={op}>{t(`operators.${op}`)}</option>)}
                </Select>
                {!VALUELESS_OPERATORS.includes(item.operator) && (
                  <TextInput
                    tour="transform.condition-value"
                    value={typeof item.value === 'string' ? item.value : JSON.stringify(item.value ?? '')}
                    onChange={text => change({ value: typedValue(text) })}
                    placeholder="active"
                    label={t('editor.valueOf', { n: index + 1 })}
                  />
                )}
              </>
            )}
          />
        </div>
      )}

      {mode === 'map' && (
        <div className="wfb-field">
          <label>{t('editor.fields')}</label>
          <Rows
            items={config.fields}
            onChange={fields => set({ fields })}
            blank={() => ({ name: '', path: '' })}
            addLabel={t('editor.addField')}
            addTour="transform.add-field"
            render={(item, change, index) => (
              <>
                <TextInput tour="transform.field-name" value={item.name} onChange={name => change({ name })} placeholder="id" label={t('editor.nameOf', { n: index + 1 })} />
                <TextInput tour="transform.field-path" value={item.path} onChange={path => change({ path })} placeholder="customer.id" label={t('editor.pathOf', { n: index + 1 })} />
              </>
            )}
          />
        </div>
      )}

      {mode === 'aggregate' && (
        <div className="wfb-field">
          <label>{t('editor.groupBy')}</label>
          <TextInput tour="transform.group-by" value={config.groupBy} onChange={groupBy => set({ groupBy })} placeholder="country" label={t('editor.groupBy')} />
          <label>{t('editor.aggregations')}</label>
          <Rows
            items={config.aggregations}
            onChange={aggregations => set({ aggregations })}
            blank={() => ({ name: '', function: 'sum', field: '' })}
            addLabel={t('editor.addAggregation')}
            addTour="transform.add-aggregation"
            render={(item, change, index) => (
              <>
                <TextInput tour="transform.aggregation-name" value={item.name} onChange={name => change({ name })} placeholder="total" label={t('editor.nameOf', { n: index + 1 })} />
                <Select data-tour="transform.aggregation-function" className="wfb-select" value={item.function ?? 'count'} onChange={e => change({ function: e.target.value })} aria-label={t('editor.functionOf', { n: index + 1 })}>
                  {AGGREGATE_FUNCTIONS.map(fn => <option key={fn} value={fn}>{t(`functions.${fn}`)}</option>)}
                </Select>
                {(item.function ?? 'count') !== 'count' && (
                  <TextInput tour="transform.aggregation-field" value={item.field} onChange={field => change({ field })} placeholder="amount" label={t('editor.fieldOf', { n: index + 1 })} />
                )}
              </>
            )}
          />
        </div>
      )}

      <div className="wfb-field">
        <div className="wfb-input-add">
          <button data-tour="transform.test" type="button" className="wfb-btn-xs" disabled={!!problem || preview?.state === 'loading'} onClick={test}>
            <Icon name="play_arrow" size={13} /> {t('editor.test')}
          </button>
        </div>
        <span className="wfb-hint">{context?.run ? t('editor.testHint') : t('editor.testHintEmpty')}</span>
        {problem && <span className="wfb-data-note wfb-data-note--problem">{t(`problems.${problem.key}`, { name: step.stepName, ...problem.values })}</span>}
        {preview?.state === 'loading' && <span className="wfb-data-note">{t('editor.testing')}</span>}
        {preview?.state === 'error' && <span className="wfb-data-note wfb-data-note--problem">{preview.message}</span>}
        {preview?.state === 'value' && (
          <>
            <span className="wfb-data-note">{t('editor.result', { ms: Math.round(preview.durationMs ?? 0) })}</span>
            <pre className="wfb-code-preview">{preview.value === null ? 'undefined' : JSON.stringify(preview.value, null, 2)}</pre>
          </>
        )}
        {mode !== 'jsonata' && preview?.expression && (
          <details>
            <summary>{t('editor.generated')}</summary>
            <pre className="wfb-code-preview">{preview.expression}</pre>
          </details>
        )}
      </div>
    </>
  )
}

export default TransformEditor

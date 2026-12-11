import { useTranslation } from 'react-i18next'
import Select from '../../../components/Select'
import { TemplateInput } from './ExpressionField'
import { KV_OPERATIONS, isArithmetic, kvExpression, kvProblem, operationOf, switchOperation } from './kvNode'

/** Reads a number field: empty is none, text with an expression stays text. */
const numberOrText = (raw) => {
  if (raw === '') return undefined
  if (raw.includes('{{')) return raw

  const number = Number(raw)

  return Number.isFinite(number) ? number : raw
}

/**
 * The configuration of a KV node: what it does with which key. Key, namespace and value may hold
 * expressions, so a key can be made from the input (`last-{{ input.region }}`).
 */
function KvNodeEditor({ step, onChange, context }) {
  const { t } = useTranslation('kv')
  const config = step.config ?? {}
  const operation = operationOf(config)
  const set = (changes) => {
    const next = { ...config, ...changes }

    for (const [name, value] of Object.entries(changes)) if (value === undefined) delete next[name]

    onChange(next)
  }
  const found = kvProblem(config)

  return (
    <>
      <div className="wfb-field">
        <label>{t('node.operation')}</label>
        <Select className="wfb-select" value={operation} onChange={e => onChange(switchOperation(config, e.target.value))} aria-label={t('node.operation')}>
          {KV_OPERATIONS.map(op => <option key={op} value={op}>{t(`node.operations.${op}`)}</option>)}
        </Select>
        <span className="wfb-hint">{t(`node.operationHints.${operation}`)}</span>
      </div>

      <div className="wfb-field">
        <label>{t('columns.key')}</label>
        <TemplateInput value={config.key ?? ''} onChange={key => set({ key })} context={context} placeholder="orders/last-id" ariaLabel={t('columns.key')} />
      </div>

      <div className="wfb-field">
        <label>{t('columns.namespace')}</label>
        <input className="wfb-input" value={config.namespace ?? ''} placeholder="default" aria-label={t('columns.namespace')} onChange={e => set({ namespace: e.target.value || undefined })} />
      </div>

      {operation === 'set' && (
        <div className="wfb-field">
          <label>{t('columns.value')}</label>
          <TemplateInput value={typeof config.value === 'string' ? config.value : JSON.stringify(config.value ?? '')} onChange={value => set({ value })} context={context} rows={3} placeholder="{{ steps.load.result.lastId }}" ariaLabel={t('columns.value')} />
          <span className="wfb-hint">{t('node.valueHint')}</span>
        </div>
      )}

      {/* The amount: what is added, subtracted, multiplied by or divided by. It may be an expression. */}
      {isArithmetic(operation) && (
        <div className="wfb-field">
          <label>{t(`node.byLabels.${operation}`)}</label>
          <TemplateInput value={config.by == null ? '' : String(config.by)} onChange={by => set({ by: numberOrText(by) })} context={context} placeholder={operation === 'multiply' || operation === 'divide' ? '2' : '1'} ariaLabel={t(`node.byLabels.${operation}`)} />
        </div>
      )}

      {(operation === 'set' || isArithmetic(operation)) && (
        <div className="wfb-field">
          <label>{t('node.ttl')}</label>
          <input className="wfb-input" value={config.ttlSeconds ?? ''} placeholder={t('expiry.never')} aria-label={t('node.ttl')} onChange={e => set({ ttlSeconds: numberOrText(e.target.value) })} />
          <span className="wfb-hint">{t(isArithmetic(operation) ? 'node.ttlHintIncrement' : 'node.ttlHint')}</span>
        </div>
      )}

      {(operation === 'set' || operation === 'delete') && (
        <div className="wfb-field">
          <label>{t('node.expectedVersion')}</label>
          <input className="wfb-input" value={config.expectedVersion ?? ''} aria-label={t('node.expectedVersion')} onChange={e => set({ expectedVersion: numberOrText(e.target.value) })} />
          <span className="wfb-hint">{t('node.expectedVersionHint')}</span>
        </div>
      )}

      {operation === 'get' && (
        <label className="wfb-check">
          <input type="checkbox" checked={config.failIfMissing === true} onChange={e => set({ failIfMissing: e.target.checked || undefined })} />
          <span>{t('node.failIfMissing')}</span>
        </label>
      )}

      {found && <span className="wfb-hint wfb-hint--problem">{t(`node.problems.${found.key}`, { ...found.values, name: step.stepName || step.key })}</span>}

      {config.key && !found && (
        <span className="wfb-hint">{t('node.readElsewhere', { expression: kvExpression(config.key, config.namespace) })}</span>
      )}
    </>
  )
}

export default KvNodeEditor

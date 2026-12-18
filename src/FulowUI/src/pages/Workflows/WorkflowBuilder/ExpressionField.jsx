import { useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { TemplatePreview } from './ExpressionPreview'
import FieldTextarea from './FieldTextarea'
import { insertReference, isSingleExpression, appendRule, ruleText } from './expressions'

/** A text that may hold expressions: fields can be put into it, and it is previewed below. `tour` names its box for guided tours. */
export function TemplateInput({ value, onChange, context, rows = 1, placeholder, ariaLabel, tour }) {
  return (
    <>
      <FieldTextarea data-tour={tour} value={value} onChange={onChange} insert={insertReference} rows={rows} placeholder={placeholder} aria-label={ariaLabel} />
      <TemplatePreview template={value} context={context} />
    </>
  )
}

const statuses = ['Completed', 'Failed', 'Skipped', 'Cancelled']
const operators = ['==', '!=', '>', '>=', '<', '<=']

/** Writes one comparison into the expression, so that a simple condition needs no typing of it. */
function RuleInserter({ expression, steps, fieldsOf, onChange }) {
  const { t } = useTranslation('builder')
  const [open, setOpen] = useState(false)
  const [stepKey, setStepKey] = useState('')
  const [kind, setKind] = useState('status')
  const [field, setField] = useState('')
  const [operator, setOperator] = useState('==')
  const [value, setValue] = useState('Completed')
  const listId = useId()

  if (steps.length === 0) return null

  if (!open) {
    return (
      <button data-tour="expression.add-comparison" type="button" className="wfb-btn-xs wfb-rule-toggle" onClick={() => setOpen(true)}>
        <Icon name="add" size={13} /> {t('rule.add')}
      </button>
    )
  }

  const step = steps.find(s => s.key === stepKey) ?? steps[0]
  const rule = ruleText({ key: step.key, kind, field, operator, value })
  const empty = !expression.trim()

  // Only a whole expression can be extended; half of one is the user's to finish.
  const extendable = empty || isSingleExpression(expression)

  const add = (join) => onChange(appendRule(expression, rule, join))

  const changeKind = (next) => {
    setKind(next)
    setOperator('==')
    setValue(next === 'status' ? 'Completed' : '')
  }

  return (
    <div className="wfb-rule">
      <div className="wfb-rule-row">
        <Select data-tour="expression.step" className="wfb-select" value={step.key} onChange={e => setStepKey(e.target.value)} aria-label={t('rule.step')}>
          {steps.map(s => <option key={s.key} value={s.key}>{s.stepName || s.key}</option>)}
        </Select>
        <Select data-tour="expression.compare" className="wfb-select" value={kind} onChange={e => changeKind(e.target.value)} aria-label={t('rule.what')}>
          <option value="status">{t('rule.status')}</option>
          <option value="field">{t('rule.resultField')}</option>
        </Select>
      </div>

      <div className="wfb-rule-row">
        {kind === 'field' && (
          <>
            <input
              data-tour="expression.field"
              data-field-drop="off"
              className="wfb-input"
              value={field}
              onChange={e => setField(e.target.value)}
              placeholder={t('rule.fieldPlaceholder')}
              aria-label={t('rule.field')}
              list={listId}
            />
            <datalist id={listId}>
              {fieldsOf(step).map(f => <option key={f.name} value={f.name} />)}
            </datalist>
          </>
        )}
        <Select data-tour="expression.operator" className="wfb-select" value={operator} onChange={e => setOperator(e.target.value)} aria-label={t('rule.operator')}>
          {(kind === 'status' ? operators.slice(0, 2) : operators).map(op => <option key={op} value={op}>{op}</option>)}
        </Select>
        {kind === 'status' ? (
          <Select data-tour="expression.value" className="wfb-select" value={value} onChange={e => setValue(e.target.value)} aria-label={t('common:fields.status')}>
            {statuses.map(status => <option key={status} value={status}>{status}</option>)}
          </Select>
        ) : (
          <input data-tour="expression.value" data-field-drop="off" className="wfb-input" value={value} onChange={e => setValue(e.target.value)} placeholder={t('rule.valuePlaceholder')} aria-label={t('common:fields.value')} />
        )}
      </div>

      <code className="wfb-rule-text">{rule}</code>

      <div className="wfb-input-add">
        {empty
          ? <button data-tour="expression.insert-and" type="button" className="wfb-btn-xs" onClick={() => add('&&')}>{t('common:actions.add')}</button>
          : (
            <>
              <button data-tour="expression.insert-and" type="button" className="wfb-btn-xs" disabled={!extendable} onClick={() => add('&&')}>{t('rule.and')}</button>
              <button data-tour="expression.insert-or" type="button" className="wfb-btn-xs" disabled={!extendable} onClick={() => add('||')}>{t('rule.or')}</button>
            </>
          )}
        <button type="button" className="wfb-btn-xs" onClick={() => setOpen(false)}>{t('common:actions.close')}</button>
      </div>

      {!extendable && <span className="wfb-data-note">{t('rule.notExtendable')}</span>}
    </div>
  )
}

/**
 * The expression of a condition or a switch case: exactly one `{{ … }}` that gives true or false.
 *
 * @param {object[]} steps Steps that can be read, with their keys.
 * @param {(step: object) => object[]} fieldsOf Result fields of a step.
 */
function ExpressionField({ value, onChange, context, steps, fieldsOf, ariaLabel, tour }) {
  const { t } = useTranslation('builder')
  const text = typeof value === 'string' ? value : ''

  return (
    <div className="wfb-expression">
      <TemplateInput
        tour={tour}
        value={text}
        onChange={onChange}
        context={context}
        rows={3}
        placeholder="{{ steps.load.status == 'Completed' }}"
        ariaLabel={ariaLabel}
      />
      {text.trim() && !isSingleExpression(text) && (
        <span className="wfb-data-note wfb-data-note--problem">{t('expression.single', { open: '{{', close: '}}' })}</span>
      )}
      <RuleInserter expression={text} steps={steps} fieldsOf={fieldsOf} onChange={onChange} />
    </div>
  )
}

export default ExpressionField

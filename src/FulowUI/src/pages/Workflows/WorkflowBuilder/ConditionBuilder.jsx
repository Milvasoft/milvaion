import { useContext, useMemo, useState } from 'react'
import PropTypes from 'prop-types'
import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import ExpressionField from './ExpressionField'
import { TemplatePreview } from './ExpressionPreview'
import { FieldsContext } from './stepFields'
import { fieldReference } from './expressions'
import { OPERATORS, newRule, operatorOf, rulesExpression, ruleProblem, rulesMatch } from './conditionRules'

const STATUSES = ['Completed', 'Failed', 'Skipped', 'Cancelled']

/**
 * The fields a rule can compare, from the steps before this one and the run input: each step's status and result,
 * every field of its result (from the worker's description or the last run) and, for lists, their count.
 */
function useFieldOptions() {
  const { t } = useTranslation('builder')
  const groups = useContext(FieldsContext)

  return useMemo(() => groups.filter(g => !g.isItem).map(group => {
    const name = group.isInput ? t('panel.runInput') : group.stepName
    const options = []

    if (!group.isInput) {
      options.push({ ref: `steps.${group.key}.status`, label: `${name} › ${t('cond.status')}`, status: true })
      options.push({ ref: fieldReference({ key: group.key }), label: `${name} › ${t('cond.result')}` })
    }

    for (const field of group.fields ?? []) {
      const path = field.path ?? field.name?.split('.') ?? []
      const ref = group.isInput ? fieldReference({ root: 'input', path }) : fieldReference({ key: group.key, path })
      const label = `${name} › ${path.join('.')}`

      options.push({ ref, label, type: field.type })
      if (field.type === 'array') options.push({ ref, label: `${label} (${t('cond.count')})`, count: true })
    }

    return { name, key: group.key, isInput: !!group.isInput, options }
  }), [groups, t])
}

const optionId = (field) => field ? `${field.ref}${field.count ? '#count' : ''}` : ''

/** One rule: a field, a comparison and, when the comparison needs one, a value. */
function RuleRow({ rule, groups, onChange, onRemove }) {
  const { t } = useTranslation('builder')
  const all = groups.flatMap(g => g.options)
  const field = all.find(o => optionId(o) === optionId(rule.field)) ?? rule.field
  const operator = operatorOf(rule.operator)
  const operators = field?.status ? OPERATORS.filter(o => o.id === 'eq' || o.id === 'neq') : field?.count ? OPERATORS.filter(o => o.numeric || o.id === 'eq' || o.id === 'neq') : OPERATORS

  const problem = ruleProblem({ ...rule, field: rule.field && { ...rule.field, type: rule.field.type ?? field?.type } })

  const pickField = (id) => {
    const next = all.find(o => optionId(o) === id) ?? null
    const keep = next && (next.status ? ['eq', 'neq'] : operators.map(o => o.id)).includes(rule.operator)

    onChange({ ...rule, field: next && { ref: next.ref, label: next.label, type: next.type, count: !!next.count, status: !!next.status }, operator: keep ? rule.operator : newRule(next).operator, value: next?.status ? 'Completed' : rule.value })
  }

  return (
    <div className="wfb-cond-rule">
      <Select data-tour="condition.field" className="wfb-select wfb-cond-field" value={optionId(rule.field)} onChange={e => pickField(e.target.value)} aria-label={t('cond.field')}>
        <option value="">{t('cond.pickField')}</option>
        {rule.field && !all.some(o => optionId(o) === optionId(rule.field)) && <option value={optionId(rule.field)}>{rule.field.label ?? rule.field.ref}</option>}
        {/* The labels name their step; the list is searched when it is long. */}
        {all.map(o => <option key={optionId(o)} value={optionId(o)} data-icon={o.status ? 'flag' : o.count ? 'tag' : 'data_object'}>{o.label}</option>)}
      </Select>
      <Select data-tour="condition.operator" className="wfb-select wfb-cond-op" value={rule.operator} onChange={e => onChange({ ...rule, operator: e.target.value })} aria-label={t('cond.operator')}>
        {operators.map(o => <option key={o.id} value={o.id}>{t(`cond.ops.${o.id}`)}</option>)}
      </Select>
      {operator.value && (field?.status ? (
        <Select data-tour="condition.value" className="wfb-select wfb-cond-value" value={rule.value} onChange={e => onChange({ ...rule, value: e.target.value })} aria-label={t('cond.value')}>
          {STATUSES.map(s => <option key={s} value={s}>{t(`cond.statuses.${s}`)}</option>)}
        </Select>
      ) : (
        <input data-tour="condition.value" data-field-drop="off" className="wfb-input wfb-cond-value" value={rule.value ?? ''} onChange={e => onChange({ ...rule, value: e.target.value })} placeholder={t('cond.valuePlaceholder')} aria-label={t('cond.value')} />
      ))}
      {problem && <span className="wfb-cond-problem" role="alert">{t(`cond.problems.${problem}`)}</span>}
      <button data-tour="condition.remove-rule" type="button" className="wfb-cond-remove" onClick={onRemove} title={t('cond.remove')} aria-label={t('cond.remove')}>
        <Icon name="close" size={16} />
      </button>
    </div>
  )
}

/**
 * The condition of a Condition step: rules picked from the fields of the steps before it, for anyone, or an expression
 * for those who write one. The rules make the expression; an expression edited by hand opens as an expression.
 */
function ConditionBuilder({ config, onChange, context, steps, fieldsOf }) {
  const { t } = useTranslation('builder')
  const groups = useFieldOptions()
  const expression = typeof config?.expression === 'string' ? config.expression : ''
  const [mode, setMode] = useState(() => !expression.trim() || rulesMatch(config) ? 'rules' : 'expression')
  const rules = rulesMatch(config) ? config.rules : { join: 'and', items: [] }
  const items = rules.items.length > 0 ? rules.items : [newRule()]
  const handWritten = expression.trim() && !rulesMatch(config)
  const hasFields = groups.some(g => !g.isInput || g.options.length > 0)

  const setRules = (next) => onChange({ ...config, rules: next, expression: rulesExpression(next) })
  const setItem = (index, rule) => setRules({ ...rules, items: items.map((r, i) => i === index ? rule : r) })
  const removeItem = (index) => setRules({ ...rules, items: items.filter((_, i) => i !== index) })

  return (
    <div className="wfb-cond">
      <div className="jdf-view wfb-cond-mode" role="tablist" aria-label={t('panel.expression')}>
        <button data-tour="condition.rules" type="button" role="tab" aria-selected={mode === 'rules'} className={mode === 'rules' ? 'is-on' : ''} onClick={() => setMode('rules')}>
          <Icon name="checklist" size={16} />{t('cond.rulesMode')}
        </button>
        <button data-tour="condition.expression" type="button" role="tab" aria-selected={mode === 'expression'} className={mode === 'expression' ? 'is-on' : ''} onClick={() => setMode('expression')}>
          <Icon name="data_object" size={16} />{t('cond.expressionMode')}
        </button>
      </div>

      {mode === 'expression' ? (
        <ExpressionField tour="condition.expression-text" value={expression} onChange={next => onChange({ ...config, expression: next })} context={context} steps={steps} fieldsOf={fieldsOf} ariaLabel={t('panel.conditionExpression')} />
      ) : (
        <>
          {handWritten && <span className="wfb-data-note">{t('cond.replacesExpression')}</span>}

          <div className="wfb-cond-join">
            <span>{t('cond.trueWhen')}</span>
            <Select data-tour="condition.join" className="wfb-select" value={rules.join} onChange={e => setRules({ ...rules, items, join: e.target.value })} aria-label={t('cond.join')}>
              <option value="and">{t('cond.all')}</option>
              <option value="or">{t('cond.any')}</option>
            </Select>
          </div>

          {items.map((rule, index) => (
            <RuleRow key={index} rule={rule} groups={groups} onChange={next => setItem(index, next)} onRemove={() => removeItem(index)} />
          ))}

          <button data-tour="condition.add-rule" type="button" className="wfb-btn-xs wfb-cond-add" onClick={() => setRules({ ...rules, items: [...items, newRule()] })}>
            <Icon name="add" size={13} /> {t('cond.addRule')}
          </button>

          {!hasFields && <span className="wfb-hint">{t('cond.noFields')}</span>}
          {groups.some(g => !g.isInput && g.options.length <= 2) && hasFields && <span className="wfb-hint">{t('cond.runForFields')}</span>}

          {rulesExpression(rules) && (
            <div className="wfb-cond-preview">
              <span className="wfb-hint">{t('cond.lastRun')}</span>
              <TemplatePreview template={rulesExpression(rules)} context={context} />
            </div>
          )}
        </>
      )}

      <span className="wfb-hint">
        <Trans t={t} i18nKey="panel.conditionHint" components={{ yes: <strong>true</strong>, no: <strong>false</strong> }} />
      </span>
    </div>
  )
}

ConditionBuilder.propTypes = {
  config: PropTypes.object,
  onChange: PropTypes.func.isRequired,
  context: PropTypes.object,
  steps: PropTypes.array,
  fieldsOf: PropTypes.func,
}

export default ConditionBuilder

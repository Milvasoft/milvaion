import { useId, useState } from 'react'
import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import { TemplatePreview } from './ExpressionPreview'
import { allowFieldDrop, readFieldDrop, dropPosition, fieldReference, insertReference, isSingleExpression, appendRule, ruleText } from './expressions'

/** A text that may hold expressions: fields can be dropped into it, and it is previewed below. */
export function TemplateInput({ value, onChange, context, rows = 1, placeholder, ariaLabel }) {
  const onDrop = (event) => {
    const position = dropPosition(event)
    const field = readFieldDrop(event)

    if (field) onChange(insertReference(value, position, fieldReference(field.key, field.path)))
  }

  return (
    <>
      <textarea
        className="wfb-textarea"
        rows={rows}
        value={value}
        onChange={e => onChange(e.target.value)}
        onDragOver={allowFieldDrop}
        onDrop={onDrop}
        placeholder={placeholder}
        aria-label={ariaLabel}
        spellCheck={false}
      />
      <TemplatePreview template={value} context={context} />
    </>
  )
}

const statuses = ['Completed', 'Failed', 'Skipped', 'Cancelled']
const operators = ['==', '!=', '>', '>=', '<', '<=']

/** Writes one comparison into the expression, so that a simple condition needs no typing of it. */
function RuleInserter({ expression, steps, fieldsOf, onChange }) {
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
      <button type="button" className="wfb-btn-xs wfb-rule-toggle" onClick={() => setOpen(true)}>
        <Icon name="add" size={13} /> Comparison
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
        <Select className="wfb-select" value={step.key} onChange={e => setStepKey(e.target.value)} aria-label="Step">
          {steps.map(s => <option key={s.key} value={s.key}>{s.stepName || s.key}</option>)}
        </Select>
        <Select className="wfb-select" value={kind} onChange={e => changeKind(e.target.value)} aria-label="What to compare">
          <option value="status">status</option>
          <option value="field">result field</option>
        </Select>
      </div>

      <div className="wfb-rule-row">
        {kind === 'field' && (
          <>
            <input
              className="wfb-input"
              value={field}
              onChange={e => setField(e.target.value)}
              placeholder="field, or empty for all"
              aria-label="Field"
              list={listId}
            />
            <datalist id={listId}>
              {fieldsOf(step).map(f => <option key={f.name} value={f.name} />)}
            </datalist>
          </>
        )}
        <Select className="wfb-select" value={operator} onChange={e => setOperator(e.target.value)} aria-label="Operator">
          {(kind === 'status' ? operators.slice(0, 2) : operators).map(op => <option key={op} value={op}>{op}</option>)}
        </Select>
        {kind === 'status' ? (
          <Select className="wfb-select" value={value} onChange={e => setValue(e.target.value)} aria-label="Status">
            {statuses.map(status => <option key={status} value={status}>{status}</option>)}
          </Select>
        ) : (
          <input className="wfb-input" value={value} onChange={e => setValue(e.target.value)} placeholder="value" aria-label="Value" />
        )}
      </div>

      <code className="wfb-rule-text">{rule}</code>

      <div className="wfb-input-add">
        {empty
          ? <button type="button" className="wfb-btn-xs" onClick={() => add('&&')}>Add</button>
          : (
            <>
              <button type="button" className="wfb-btn-xs" disabled={!extendable} onClick={() => add('&&')}>And</button>
              <button type="button" className="wfb-btn-xs" disabled={!extendable} onClick={() => add('||')}>Or</button>
            </>
          )}
        <button type="button" className="wfb-btn-xs" onClick={() => setOpen(false)}>Close</button>
      </div>

      {!extendable && <span className="wfb-data-note">The text is not one whole expression, so it cannot be extended here.</span>}
    </div>
  )
}

/**
 * The expression of a condition or a switch case: exactly one `{{ … }}` that gives true or false.
 *
 * @param {object[]} steps Steps that can be read, with their keys.
 * @param {(step: object) => object[]} fieldsOf Result fields of a step.
 */
function ExpressionField({ value, onChange, context, steps, fieldsOf, ariaLabel }) {
  const text = typeof value === 'string' ? value : ''

  return (
    <div className="wfb-expression">
      <TemplateInput
        value={text}
        onChange={onChange}
        context={context}
        rows={3}
        placeholder="{{ steps.load.status == 'Completed' }}"
        ariaLabel={ariaLabel}
      />
      {text.trim() && !isSingleExpression(text) && (
        <span className="wfb-data-note wfb-data-note--problem">It must be exactly one expression between {'{{'} and {'}}'}.</span>
      )}
      <RuleInserter expression={text} steps={steps} fieldsOf={fieldsOf} onChange={onChange} />
    </div>
  )
}

export default ExpressionField

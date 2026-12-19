import { Trans, useTranslation } from 'react-i18next'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import Select from '../../../components/Select'
import DraftInput from './DraftInput'
import ExpressionField, { TemplateInput } from './ExpressionField'
import { MAX_EVENT_WAIT_SECONDS, isValidKey, switchCases } from './workflowDoc'
import { formatSpan } from '../workflowEvents'

// The name of a case, for guided tours (data-tour; see klavoz.map.json).
const CASE_TOUR = 'switch.case-name'

/** The cases of a Switch, tried from top to bottom. */
export function SwitchEditor({ step, onChange, context, steps, fieldsOf }) {
  const { t } = useTranslation('builder')
  const cases = switchCases(step)
  const write = (next) => onChange({ ...step.config, cases: next })

  const addCase = () => {
    let n = cases.length + 1

    while (cases.some(c => c?.port === `case_${n}`)) n++

    write([...cases, { port: `case_${n}`, expression: '' }])
  }

  const move = (index, by) => {
    const next = [...cases]
    const [moved] = next.splice(index, 1)

    next.splice(index + by, 0, moved)
    write(next)
  }

  const checkPort = (index) => (port) => {
    if (!isValidKey(port)) return t('switch.portInvalid')
    if (port === 'default' || cases.some((c, i) => i !== index && c?.port === port)) return t('switch.portTaken')

    return null
  }

  return (
    <div className="wfb-field">
      <label><InfoTip text={<Trans t={t} i18nKey="switch.hint" components={{ port: <strong>default</strong> }} />} />{t('switch.cases')}</label>

      {cases.map((item, index) => (
        <div key={index} className="wfb-input-row">
          <div className="wfb-input-row-head">
            <span className="wfb-switch-kind">{t(index === 0 ? 'switch.if' : 'switch.elseIf')}</span>
            <DraftInput
              data-tour={CASE_TOUR}
              value={item?.port ?? ''}
              aria-label={t('switch.portOf', { n: index + 1 })}
              check={checkPort(index)}
              onCommit={port => write(cases.map((c, i) => i === index ? { ...c, port } : c))}
            />
            <button data-tour="switch.move-up" type="button" className="wfb-connection-remove" disabled={index === 0} onClick={() => move(index, -1)} title={t('switch.earlier')} aria-label={t('switch.earlier')}>
              <Icon name="arrow_upward" size={14} />
            </button>
            <button data-tour="switch.move-down" type="button" className="wfb-connection-remove" disabled={index === cases.length - 1} onClick={() => move(index, 1)} title={t('switch.later')} aria-label={t('switch.later')}>
              <Icon name="arrow_downward" size={14} />
            </button>
            <button data-tour="switch.remove-case" type="button" className="wfb-connection-remove" onClick={() => write(cases.filter((_, i) => i !== index))} title={t('switch.remove')} aria-label={t('switch.remove')}>
              <Icon name="close" size={14} />
            </button>
          </div>
          <ExpressionField
            tour="switch.case-expression"
            value={item?.expression}
            onChange={expression => write(cases.map((c, i) => i === index ? { ...c, expression } : c))}
            context={context}
            steps={steps}
            fieldsOf={fieldsOf}
            ariaLabel={t('switch.expressionOf', { n: index + 1 })}
          />
        </div>
      ))}

      <div className="wfb-input-row wfb-switch-else">
        <span className="wfb-switch-kind">{t('switch.else')}</span>
        <span className="wfb-switch-else-text">{t('switch.elseText')}</span>
      </div>

      <div className="wfb-input-add">
        <button data-tour="switch.add-case" type="button" className="wfb-btn-xs" onClick={addCase}>
          <Icon name="add" size={13} /> {t('switch.add')}
        </button>
      </div>
    </div>
  )
}

/** When a Merge goes on. */
export function MergeEditor({ step, onChange, incoming }) {
  const { t } = useTranslation('builder')
  const config = step.config ?? {}
  const mode = config.mode ?? 'all'

  const setMode = (next) => {
    const { count, ...rest } = config

    onChange(next === 'count' ? { ...rest, mode: next, count: count ?? Math.max(1, Math.min(2, incoming)) } : { ...rest, mode: next })
  }

  return (
    <div className="wfb-field">
      <label><InfoTip text={mode === 'all' ? t('merge.allHint') : t('merge.othersRun')} />{t('merge.goOnAfter')}</label>
      <Select data-tour="merge.mode" className="wfb-select" value={mode} onChange={e => setMode(e.target.value)} aria-label={t('merge.mode')}>
        <option value="all">{t('merge.all')}</option>
        <option value="any">{t('merge.any')}</option>
        <option value="count">{t('merge.count')}</option>
      </Select>

      {mode === 'count' && (
        <input
          data-tour="merge.count"
          className="wfb-input"
          type="number"
          min={1}
          max={Math.max(1, incoming)}
          value={config.count ?? ''}
          onChange={e => onChange({ ...config, count: e.target.value === '' ? null : Number(e.target.value) })}
          aria-label={t('merge.number')}
        />
      )}

      <span className="wfb-hint">
        {incoming === 0 ? t('merge.noIncoming') : t('merge.incoming', { count: incoming })}
      </span>
    </div>
  )
}

/** How long a Delay waits. */
export function DelayEditor({ step, onChange, context }) {
  const { t } = useTranslation('builder')
  const config = step.config ?? {}
  const kind = config.until != null ? 'until' : 'seconds'

  const setKind = (next) => {
    const rest = { ...config }

    delete rest.seconds
    delete rest.until

    onChange(next === 'until' ? { ...rest, until: '' } : { ...rest, seconds: 60 })
  }

  // A number is stored as one; anything else is an expression.
  const setSeconds = (text) => onChange({ ...config, seconds: /^\s*\d+(\.\d+)?\s*$/.test(text) ? Number(text) : text })

  return (
    <div className="wfb-field">
      <label><InfoTip text={kind === 'seconds' ? t('delay.secondsHint') : t('delay.dateHint')} />{t('delay.wait')}</label>
      <Select data-tour="delay.kind" className="wfb-select" value={kind} onChange={e => setKind(e.target.value)} aria-label={t('delay.kind')}>
        <option value="seconds">{t('delay.forSeconds')}</option>
        <option value="until">{t('delay.untilDate')}</option>
      </Select>

      {kind === 'seconds' ? (
        <TemplateInput
          tour="delay.seconds"
          value={config.seconds == null ? '' : String(config.seconds)}
          onChange={setSeconds}
          context={context}
          placeholder={t('delay.secondsPlaceholder', { example: '{{ steps.load.result.wait }}' })}
          ariaLabel={t('delay.seconds')}
        />
      ) : (
        <TemplateInput
          tour="delay.until"
          value={String(config.until)}
          onChange={until => onChange({ ...config, until })}
          context={context}
          placeholder={t('delay.datePlaceholder', { date: '2027-01-31T09:00:00Z', example: '{{ steps.load.result.publishAt }}' })}
          ariaLabel={t('delay.date')}
        />
      )}
    </div>
  )
}

/** The event a WaitForEvent node waits for, its correlation and its timeout. */
export function WaitForEventEditor({ step, onChange, context }) {
  const { t } = useTranslation('builder')
  const config = step.config ?? {}
  const set = (field, value) => {
    const next = { ...config, [field]: value }

    // An empty optional field is left out: no correlation, no timeout.
    if (value == null || value === '') delete next[field]

    onChange(next)
  }

  const timeout = config.timeoutSeconds

  return (
    <>
      <div className="wfb-field">
        <label htmlFor={`event-${step.tempId}`}><InfoTip text={<Trans t={t} i18nKey="event.nameHint" components={{ endpoint: <code>POST /api/v1/workflows/events</code> }} />} />{t('event.name')}</label>
        <input
          data-tour="event.name"
          data-field-drop="off"
          id={`event-${step.tempId}`}
          className="wfb-input"
          value={config.eventName ?? ''}
          maxLength={100}
          placeholder="order.paid"
          onChange={e => set('eventName', e.target.value)}
        />
      </div>

      <div className="wfb-field">
        <label><InfoTip text={t('event.correlationHint')} />{t('event.correlation')}</label>
        <TemplateInput
          tour="event.correlation"
          value={config.correlation ?? ''}
          onChange={value => set('correlation', value)}
          context={context}
          placeholder="{{ input.orderId }}"
          ariaLabel={t('event.correlation')}
        />
      </div>

      <div className="wfb-field">
        <label className="wfb-check mv-switch">
          <input data-tour="event.time-limit" type="checkbox" checked={timeout != null} onChange={e => set('timeoutSeconds', e.target.checked ? 86400 : null)} />
          {t('timeout.toggle')}
        </label>
        {timeout != null && (
          <input
            data-tour="event.time-limit-seconds"
            className="wfb-input"
            type="number"
            min={1}
            max={MAX_EVENT_WAIT_SECONDS}
            value={timeout}
            onChange={e => set('timeoutSeconds', e.target.value === '' ? 0 : Number(e.target.value))}
            aria-label={t('timeout.seconds')}
          />
        )}
        <span className="wfb-hint">
          {timeout != null
            ? (timeout > 0 ? t('event.timeoutSpan', { span: formatSpan(timeout * 1000) }) : t('event.timeoutPlain'))
            : t('event.noTimeout')}
        </span>
      </div>

      <span className="wfb-hint">
        <Trans t={t} i18nKey="event.result" components={{ expression: <code>{`{{ steps.${step.key || 'key'}.result }}`}</code> }} />
      </span>
    </>
  )
}

const newPolicy = { maxAttempts: 3, backoff: 'exponential', backoffSeconds: 10, maxBackoffSeconds: 300, retryOn: 'any' }

/** Retries and time limit of one Task step. */
export function PolicyEditor({ policy, onChange }) {
  const { t } = useTranslation('builder')
  const set = (field, value) => onChange({ ...policy, [field]: value })

  // An empty optional field is stored as null: no limit of its own.
  const number = (field, optional = false) => ({
    className: 'wfb-input',
    type: 'number',
    value: policy[field] ?? '',
    onChange: e => set(field, e.target.value === '' ? (optional ? null : 0) : Number(e.target.value)),
  })

  return (
    <div className="wfb-field">
      <label className="wfb-check mv-switch">
        <input data-tour="policy.retries" type="checkbox" checked={!!policy} onChange={e => onChange(e.target.checked ? newPolicy : null)} />
        <InfoTip text={policy ? t('policy.hintOn') : t('policy.hintOff')} />
        {t('policy.toggle')}
      </label>

      {policy && (
        <div className="wfb-policy">
          <label>{t('policy.attempts')}<input data-tour="policy.attempts" {...number('maxAttempts')} min={1} max={100} /></label>
          <label>
            {t('policy.waitBetween')}
            <Select data-tour="policy.backoff" className="wfb-select" value={policy.backoff ?? 'fixed'} onChange={e => set('backoff', e.target.value)}>
              <option value="fixed">{t('policy.fixed')}</option>
              <option value="exponential">{t('policy.exponential')}</option>
            </Select>
          </label>
          <label>{t('policy.firstWait')}<input data-tour="policy.first-wait" {...number('backoffSeconds')} min={0} /></label>
          <label>{t('policy.longestWait')}<input data-tour="policy.longest-wait" {...number('maxBackoffSeconds', true)} min={1} placeholder={t('policy.longestWaitPlaceholder')} /></label>
          <label>{t('policy.timeLimit')}<input data-tour="policy.time-limit" {...number('timeoutSeconds', true)} min={1} placeholder={t('policy.timeLimitPlaceholder')} /></label>
          <label>
            {t('policy.retryOn')}
            <Select data-tour="policy.retry-on" className="wfb-select" value={policy.retryOn ?? 'any'} onChange={e => set('retryOn', e.target.value)}>
              <option value="any">{t('policy.any')}</option>
              <option value="transient">{t('policy.transient')}</option>
            </Select>
          </label>
        </div>
      )}
    </div>
  )
}

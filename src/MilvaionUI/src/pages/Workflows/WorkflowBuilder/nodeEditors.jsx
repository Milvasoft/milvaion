import Icon from '../../../components/Icon'
import Select from '../../../components/Select'
import DraftInput from './DraftInput'
import ExpressionField, { TemplateInput } from './ExpressionField'
import { MAX_EVENT_WAIT_SECONDS, isValidKey, switchCases } from './workflowDoc'
import { formatSpan } from '../workflowEvents'

/** The cases of a Switch, tried from top to bottom. */
export function SwitchEditor({ step, onChange, context, steps, fieldsOf }) {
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
    if (!isValidKey(port)) return 'Use lowercase letters, digits and underscores, starting with a letter.'
    if (port === 'default' || cases.some((c, i) => i !== index && c?.port === port)) return 'This port is taken.'

    return null
  }

  return (
    <div className="wfb-field">
      <label>Cases</label>

      {cases.map((item, index) => (
        <div key={index} className="wfb-input-row">
          <div className="wfb-input-row-head">
            <DraftInput
              value={item?.port ?? ''}
              aria-label={`Port of case ${index + 1}`}
              check={checkPort(index)}
              onCommit={port => write(cases.map((c, i) => i === index ? { ...c, port } : c))}
            />
            <button type="button" className="wfb-connection-remove" disabled={index === 0} onClick={() => move(index, -1)} title="Try earlier" aria-label="Try earlier">
              <Icon name="arrow_upward" size={14} />
            </button>
            <button type="button" className="wfb-connection-remove" disabled={index === cases.length - 1} onClick={() => move(index, 1)} title="Try later" aria-label="Try later">
              <Icon name="arrow_downward" size={14} />
            </button>
            <button type="button" className="wfb-connection-remove" onClick={() => write(cases.filter((_, i) => i !== index))} title="Remove case" aria-label="Remove case">
              <Icon name="close" size={14} />
            </button>
          </div>
          <ExpressionField
            value={item?.expression}
            onChange={expression => write(cases.map((c, i) => i === index ? { ...c, expression } : c))}
            context={context}
            steps={steps}
            fieldsOf={fieldsOf}
            ariaLabel={`Expression of case ${index + 1}`}
          />
        </div>
      ))}

      <div className="wfb-input-add">
        <button type="button" className="wfb-btn-xs" onClick={addCase}>
          <Icon name="add" size={13} /> Case
        </button>
      </div>

      <span className="wfb-hint">
        The first case that is true decides the port. When none is, the flow leaves at <strong>default</strong>.
      </span>
    </div>
  )
}

/** When a Merge goes on. */
export function MergeEditor({ step, onChange, incoming }) {
  const config = step.config ?? {}
  const mode = config.mode ?? 'all'

  const setMode = (next) => {
    const { count, ...rest } = config

    onChange(next === 'count' ? { ...rest, mode: next, count: count ?? Math.max(1, Math.min(2, incoming)) } : { ...rest, mode: next })
  }

  return (
    <div className="wfb-field">
      <label>Go On After</label>
      <Select className="wfb-select" value={mode} onChange={e => setMode(e.target.value)} aria-label="Merge mode">
        <option value="all">All branches have ended</option>
        <option value="any">Any branch has arrived</option>
        <option value="count">A number of branches have arrived</option>
      </Select>

      {mode === 'count' && (
        <input
          className="wfb-input"
          type="number"
          min={1}
          max={Math.max(1, incoming)}
          value={config.count ?? ''}
          onChange={e => onChange({ ...config, count: e.target.value === '' ? null : Number(e.target.value) })}
          aria-label="Number of branches"
        />
      )}

      <span className="wfb-hint">
        {incoming === 0 ? 'Nothing connects into this merge yet.' : `${incoming} incoming connection${incoming === 1 ? '' : 's'}.`}
        {mode === 'all' ? ' Goes on when at least one branch was taken.' : ' The other branches keep running.'}
      </span>
    </div>
  )
}

/** How long a Delay waits. */
export function DelayEditor({ step, onChange, context }) {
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
      <label>Wait</label>
      <Select className="wfb-select" value={kind} onChange={e => setKind(e.target.value)} aria-label="Kind of wait">
        <option value="seconds">For a number of seconds</option>
        <option value="until">Until a date</option>
      </Select>

      {kind === 'seconds' ? (
        <TemplateInput
          value={config.seconds == null ? '' : String(config.seconds)}
          onChange={setSeconds}
          context={context}
          placeholder="60, or {{ steps.load.result.wait }}"
          ariaLabel="Seconds"
        />
      ) : (
        <TemplateInput
          value={String(config.until)}
          onChange={until => onChange({ ...config, until })}
          context={context}
          placeholder="2027-01-31T09:00:00Z, or {{ steps.load.result.publishAt }}"
          ariaLabel="Date"
        />
      )}

      <span className="wfb-hint">
        {kind === 'seconds'
          ? 'Counts from the end of the step before. A number or one expression.'
          : 'An ISO 8601 date, in UTC unless it says otherwise, or an expression. A date that has passed does not wait.'}
      </span>
    </div>
  )
}

/** The event a WaitForEvent node waits for, its correlation and its timeout. */
export function WaitForEventEditor({ step, onChange, context }) {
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
        <label htmlFor={`event-${step.tempId}`}>Event name</label>
        <input
          id={`event-${step.tempId}`}
          className="wfb-input"
          value={config.eventName ?? ''}
          maxLength={100}
          placeholder="order.paid"
          onChange={e => set('eventName', e.target.value)}
        />
        <span className="wfb-hint">
          The name an event is sent with, to <code>POST /api/v1/workflows/events</code>. Fixed text, no expressions.
        </span>
      </div>

      <div className="wfb-field">
        <label>Correlation</label>
        <TemplateInput
          value={config.correlation ?? ''}
          onChange={value => set('correlation', value)}
          context={context}
          placeholder="{{ input.orderId }}"
          ariaLabel="Correlation"
        />
        <span className="wfb-hint">
          Optional. Read once, when the node starts to wait; only an event with the same correlation reaches it.
          Without one, any event of the name does.
        </span>
      </div>

      <div className="wfb-field">
        <label className="wfb-check">
          <input type="checkbox" checked={timeout != null} onChange={e => set('timeoutSeconds', e.target.checked ? 86400 : null)} />
          Time out
        </label>
        {timeout != null && (
          <input
            className="wfb-input"
            type="number"
            min={1}
            max={MAX_EVENT_WAIT_SECONDS}
            value={timeout}
            onChange={e => set('timeoutSeconds', e.target.value === '' ? 0 : Number(e.target.value))}
            aria-label="Timeout in seconds"
          />
        )}
        <span className="wfb-hint">
          {timeout != null
            ? `Seconds${timeout > 0 ? ` (${formatSpan(timeout * 1000)})` : ''}. Without the event by then, the flow goes out of the timeout port.`
            : 'Without a timeout the node waits until the event comes or the run ends.'}
        </span>
      </div>

      <span className="wfb-hint">
        The event&apos;s payload is the node&apos;s result: <code>{`{{ steps.${step.key || 'key'}.result }}`}</code> in the steps after it.
      </span>
    </>
  )
}

const newPolicy = { maxAttempts: 3, backoff: 'exponential', backoffSeconds: 10, maxBackoffSeconds: 300, retryOn: 'any' }

/** Retries and time limit of one Task step. */
export function PolicyEditor({ policy, onChange }) {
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
      <label className="wfb-check">
        <input type="checkbox" checked={!!policy} onChange={e => onChange(e.target.checked ? newPolicy : null)} />
        Retry policy of this step
      </label>

      {policy && (
        <div className="wfb-policy">
          <label>Attempts<input {...number('maxAttempts')} min={1} max={100} /></label>
          <label>
            Wait between
            <Select className="wfb-select" value={policy.backoff ?? 'fixed'} onChange={e => set('backoff', e.target.value)}>
              <option value="fixed">The same every time</option>
              <option value="exponential">Doubles every time</option>
            </Select>
          </label>
          <label>First wait (s)<input {...number('backoffSeconds')} min={0} /></label>
          <label>Longest wait (s)<input {...number('maxBackoffSeconds', true)} min={1} placeholder="7 days" /></label>
          <label>Time limit (s)<input {...number('timeoutSeconds', true)} min={1} placeholder="The job's" /></label>
          <label>
            Retry on
            <Select className="wfb-select" value={policy.retryOn ?? 'any'} onChange={e => set('retryOn', e.target.value)}>
              <option value="any">Every failure</option>
              <option value="transient">Timeouts and lost workers</option>
            </Select>
          </label>
        </div>
      )}

      <span className="wfb-hint">
        {policy
          ? "The workflow's Max Retries does not apply to this step. A permanent job error is never retried."
          : "Without one, the workflow's Max Retries applies."}
      </span>
    </div>
  )
}

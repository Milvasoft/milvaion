import { useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import JsonView from '../../components/JsonView'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { userCan } from '../../utils/permissions'
import { conversation, tokenText } from './agents'

const statusText = {
  AwaitingApproval: 'Waits for a decision',
  Running: 'Running',
  Waiting: 'Waiting for its job or run',
  Done: 'Done',
  Failed: 'Failed',
  Refused: 'Refused',
}

function Value({ value, name }) {
  if (value == null || value === '') return <span className="agt-dim">—</span>
  if (typeof value === 'object') return <JsonView data={value} name={name} maxHeight={220} collapsible />

  return <pre className="agt-text">{String(value)}</pre>
}

Value.propTypes = { value: PropTypes.any, name: PropTypes.string }

/**
 * An Agent step in a run, as a conversation: what the model was given and said, every tool call
 * it made with its arguments and result, and the tokens. Calls that wait for a decision are
 * approved or refused here by users who may trigger workflows.
 */
function AgentRunPanel({ stepRun, onDecided }) {
  const agent = stepRun.agent
  const items = conversation(agent)
  const canDecide = userCan('WorkflowManagement.Trigger')
  const [busy, setBusy] = useState(null)
  const [error, setError] = useState('')

  const decide = async (index, approve) => {
    setBusy(`${index}:${approve}`)
    setError('')

    try {
      const result = await workflowService.decideAgentCall({ stepRunId: agent.stepRunId, index, approve })

      if (result?.isSuccess === false) throw new Error(result?.messages?.[0]?.message)

      await onDecided(approve)
    } catch (err) {
      setError(getApiErrorMessage(err, err?.message || 'The decision was not recorded.'))
    } finally {
      setBusy(null)
    }
  }

  if (!agent || items.length === 0) {
    return <p className="agt-empty">{stepRun.status === 0 ? 'The agent has not started.' : 'Nothing recorded yet.'}</p>
  }

  return (
    <div className="agt">
      <div className="agt-summary">
        <span><Icon name="token" size={14} /> {tokenText(agent.tokens)} tokens</span>
        <span><Icon name="forum" size={14} /> {items.filter(i => i.kind === 'Model').length} model turns</span>
        <span><Icon name="build" size={14} /> {items.filter(i => i.kind === 'Tool').length} tool calls</span>
        {agent.awaitingApproval?.length > 0 && <span className="agt-waits"><Icon name="pending_actions" size={14} /> {agent.awaitingApproval.length} waiting for a decision</span>}
      </div>

      {error && <p className="agt-error" role="alert">{error}</p>}

      <ol className="agt-list">
        {items.map(item => (
          <li key={item.index} className={`agt-item agt-item--${item.kind.toLowerCase()} agt-status--${item.status.toLowerCase()}`}>
            {item.kind === 'Start' && (
              <>
                <div className="agt-head"><Icon name="play_circle" size={15} /> Started{item.tools.length > 0 && ` with ${item.tools.length} tool${item.tools.length === 1 ? '' : 's'}: ${item.tools.join(', ')}`}</div>
                {item.text && <pre className="agt-text">{item.text}</pre>}
              </>
            )}

            {item.kind === 'Model' && (
              <>
                <div className="agt-head">
                  <Icon name="smart_toy" size={15} /> Model{item.model && <code>{item.model}</code>}
                  <span className="agt-meta">{tokenText(item.inputTokens)} in · {tokenText(item.outputTokens)} out{item.stopReason ? ` · ${item.stopReason}` : ''}</span>
                </div>
                {item.text && <pre className="agt-text">{item.text}</pre>}
                {item.calls.length > 0 && <div className="agt-calls">Calls {item.calls.map((c, i) => <code key={`${c}-${i}`}>{c}</code>)}</div>}
                {item.status === 'Failed' && <span className="agt-error">This turn failed.</span>}
              </>
            )}

            {item.kind === 'Tool' && (
              <>
                <div className="agt-head">
                  <Icon name="build" size={15} /> <code>{item.toolName}</code>
                  <span className={`agt-badge agt-badge--${item.status.toLowerCase()}`}>{statusText[item.status] ?? item.status}</span>
                  {item.decidedBy && <span className="agt-meta">{item.status === 'Refused' ? 'Refused' : 'Approved'} by {item.decidedBy}</span>}
                </div>
                <div className="agt-io">
                  <span className="agt-label">Arguments</span>
                  <Value value={item.arguments} name="arguments" />
                  {item.result != null && item.result !== '' && (
                    <>
                      <span className="agt-label">Result</span>
                      <Value value={item.result} name="result" />
                    </>
                  )}
                </div>
                {item.decide && (
                  canDecide ? (
                    <div className="agt-decide">
                      <button type="button" className="dtl-btn dtl-btn--success dtl-btn--sm" disabled={!!busy} onClick={() => decide(item.index, true)}>
                        <Icon name="check" size={14} /> {busy === `${item.index}:true` ? 'Approving…' : 'Approve the call'}
                      </button>
                      <button type="button" className="dtl-btn dtl-btn--danger dtl-btn--sm" disabled={!!busy} onClick={() => decide(item.index, false)}>
                        <Icon name="block" size={14} /> {busy === `${item.index}:false` ? 'Refusing…' : 'Refuse'}
                      </button>
                      <span className="agt-meta">A refused call is told to the model, which goes on without it.</span>
                    </div>
                  ) : <p className="agt-meta">Waits for someone who may trigger workflows to approve or refuse it.</p>
                )}
              </>
            )}
          </li>
        ))}
      </ol>
    </div>
  )
}

AgentRunPanel.propTypes = {
  stepRun: PropTypes.object.isRequired,
  onDecided: PropTypes.func.isRequired,
}

export default AgentRunPanel

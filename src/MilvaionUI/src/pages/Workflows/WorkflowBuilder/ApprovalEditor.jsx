import { useEffect, useState } from 'react'
import Icon from '../../../components/Icon'
import roleService from '../../../services/roleService'
import notificationChannelService from '../../../services/notificationChannelService'
import { TemplateInput } from './ExpressionField'
import InputSchemaEditor from './InputSchemaEditor'
import { MAX_EVENT_WAIT_SECONDS } from './workflowDoc'
import { addName, formFromText, formText, sameForm } from '../approvals'
import { formatSpan } from '../workflowEvents'

// Loaded once per page: the lists rarely change while a workflow is edited. A user who may not
// list them types the names.
let rolesRequest = null
let channelsRequest = null

const loadRoles = () => (rolesRequest ??= roleService.getAll({ rowCount: 1000 })
  .then(r => (r?.data ?? []).map(role => role.name).filter(Boolean))
  .catch(() => []))

const loadChannels = () => (channelsRequest ??= notificationChannelService.getAll()
  .then(r => (r?.data?.channels ?? []).map(c => ({ name: c.name, enabled: c.enabled, global: c.projectId == null })))
  .catch(() => []))

/** Names picked from a list, or typed. */
function NameList({ id, label, names, options, placeholder, onChange, hint }) {
  const [draft, setDraft] = useState('')
  const listId = `${id}-options`

  const add = () => {
    const next = addName(names, draft)

    if (next !== names) onChange(next)
    setDraft('')
  }

  return (
    <div className="wfb-field">
      <label htmlFor={id}>{label}</label>
      {names.length > 0 && (
        <div className="wfb-names">
          {names.map(name => (
            <span key={name} className="wfb-name-chip">
              {name}
              <button type="button" onClick={() => onChange(names.filter(n => n !== name))} aria-label={`Remove ${name}`} title={`Remove ${name}`}>
                <Icon name="close" size={12} />
              </button>
            </span>
          ))}
        </div>
      )}
      <div className="wfb-name-add">
        <input
          id={id}
          className="wfb-input"
          list={listId}
          value={draft}
          maxLength={100}
          placeholder={placeholder}
          onChange={e => setDraft(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add() } }}
        />
        <datalist id={listId}>
          {options.filter(o => !names.includes(o.name)).map(o => <option key={o.name} value={o.name}>{o.note}</option>)}
        </datalist>
        <button type="button" className="wfb-btn-xs" onClick={add} disabled={!draft.trim()}>
          <Icon name="add" size={13} /> Add
        </button>
      </div>
      {hint && <span className="wfb-hint">{hint}</span>}
    </div>
  )
}

/** Who answers an Approval, what they see and fill in, where they are told, and how long it waits. */
export function ApprovalEditor({ step, onChange, context }) {
  const config = step.config ?? {}
  const [roles, setRoles] = useState([])
  const [channels, setChannels] = useState([])
  // The form is edited as text and stored once it is a JSON object, or removed when it is empty.
  const [schemaText, setSchemaText] = useState(() => formText(config.form))

  useEffect(() => {
    let active = true

    loadRoles().then(list => active && setRoles(list))
    loadChannels().then(list => active && setChannels(list))

    return () => { active = false }
  }, [])

  // Another step selected, or an undo: start from what is stored, unless the text already says it.
  useEffect(() => {
    setSchemaText(current => sameForm(current, config.form) ? current : formText(config.form))
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [step.tempId, JSON.stringify(config.form ?? null)])

  const set = (field, value) => {
    const next = { ...config, [field]: value }

    if (value == null || value === '' || (Array.isArray(value) && value.length === 0) || value === false) delete next[field]

    onChange(next)
  }

  const changeForm = (text) => {
    setSchemaText(text)

    const parsed = formFromText(text)

    if (!parsed.error) set('form', parsed.value)
  }

  const approverRoles = Array.isArray(config.approverRoles) ? config.approverRoles : []
  const channelNames = Array.isArray(config.channels) ? config.channels : []
  const timeout = config.timeoutSeconds
  const nobody = approverRoles.length === 0 && !config.allowLinkDecision

  return (
    <>
      <div className="wfb-field">
        <label>Title</label>
        <TemplateInput
          value={config.title ?? ''}
          onChange={value => set('title', value)}
          context={context}
          placeholder="Pay {{ steps.invoice.result.total }}"
          ariaLabel="Title"
        />
        <span className="wfb-hint">What the approvers are asked. Expressions are read when the node starts to wait.</span>
      </div>

      <div className="wfb-field">
        <label>Message</label>
        <TemplateInput
          value={config.message ?? ''}
          onChange={value => set('message', value)}
          context={context}
          placeholder="Invoice {{ steps.invoice.result.number }}"
          ariaLabel="Message"
        />
      </div>

      <NameList
        id={`roles-${step.tempId}`}
        label="Approver roles"
        names={approverRoles}
        options={roles.map(name => ({ name }))}
        placeholder={roles.length ? 'Pick or type a role' : 'Type a role name'}
        onChange={value => set('approverRoles', value)}
        hint="Users with one of these roles, for the whole installation or in the project of the run, answer in Milvaion. Super admins are not let through without one."
      />

      <NameList
        id={`channels-${step.tempId}`}
        label="Notification channels"
        names={channelNames}
        options={channels.map(c => ({ name: c.name, note: [c.global ? 'global' : null, c.enabled ? null : 'disabled'].filter(Boolean).join(', ') }))}
        placeholder={channels.length ? 'Pick a channel' : 'Type a channel name'}
        onChange={value => set('channels', value)}
        hint="Each one gets the title, the message and a link to the approval. Channels of the project, or global ones."
      />

      <div className="wfb-field">
        <label className="wfb-check">
          <input type="checkbox" checked={config.allowLinkDecision === true} onChange={e => set('allowLinkDecision', e.target.checked)} />
          Allow answers through links without signing in
        </label>
        {config.allowLinkDecision === true && (
          <div className="wfb-warning" role="note">
            <Icon name="warning" size={16} />
            <span>
              Anyone who holds a link from the channels can approve or reject, without an account. The answer is recorded with the
              channel and address, not with a person. Use it only for channels whose members may all decide. An approval with a
              form is still approved in Milvaion.
            </span>
          </div>
        )}
        {nobody && <span className="wfb-hint wfb-hint--problem">Nobody could answer: add an approver role or allow answers through links.</span>}
      </div>

      <div className="wfb-field">
        <InputSchemaEditor
          text={schemaText}
          onChange={changeForm}
          title="Approval form"
          hint="JSON Schema of what the approver fills in to approve. It is the form in the step's result."
          emptyNote="No form: approving needs no fields."
        />
        {formFromText(schemaText).error && <span className="wfb-hint wfb-hint--problem">The form is not saved until it is a JSON object.</span>}
      </div>

      <div className="wfb-field">
        <label className="wfb-check">
          <input type="checkbox" checked={timeout != null} onChange={e => set('timeoutSeconds', e.target.checked ? 172800 : null)} />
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
            ? `Seconds${timeout > 0 ? ` (${formatSpan(timeout * 1000)})` : ''}. Without an answer by then, the flow goes out of the timeout port and links stop working.`
            : 'Without a timeout it waits until it is answered or the run ends; links work 30 days.'}
        </span>
      </div>

      <span className="wfb-hint">
        The answer is the node&apos;s result: <code>{`{{ steps.${step.key || 'key'}.result.approved }}`}</code>, <code>comment</code>, <code>form</code>, <code>userName</code>.
      </span>
    </>
  )
}

export default ApprovalEditor

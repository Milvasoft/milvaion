import { useCallback, useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import workflowService from '../../services/workflowService'
import secretService from '../../services/secretService'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import TableActions, { ActionButton } from '../../components/TableActions'
import { formatDate } from '../../utils/dateUtils'
import { copyText } from '../../utils/clipboard'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { curlExample, triggerPayload, webhookUrl } from './webhookTrigger'

const emptyForm = () => ({ name: '', secretName: '', responseTimeoutSeconds: '', rateLimitPerMinute: '60', isEnabled: true })

/** The token of a trigger, shown once. It cannot be read again; rotating makes a new one. */
function TokenDialog({ token, onClose }) {
  const [copied, setCopied] = useState(null)
  const url = webhookUrl(token.path)

  const copy = async (what, text) => {
    await copyText(text)
    setCopied(what)
  }

  return (
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content wft-token" role="dialog" aria-label="Webhook address">
        <div className="modal-header">
          <h2><Icon name="key" size={22} /> Webhook address</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label="Close"><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wft-warning"><Icon name="warning" size={16} /> Copy it now: it is shown only this once. The address is the credential; whoever has it can start the workflow.</p>
          <div className="wft-copy">
            <code>{url}</code>
            <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => copy('url', url)}>
              <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={14} /> {copied === 'url' ? 'Copied' : 'Copy'}
            </button>
          </div>
          <p className="wft-hint">{token.signed ? 'Requests must be signed with the secret of the trigger:' : 'Call it like this:'}</p>
          <pre className="wft-example">{curlExample(url, token.signed)}</pre>
        </div>
        <div className="modal-footer">
          <button className="wfd-btn wfd-btn-primary" onClick={onClose}>Done</button>
        </div>
      </div>
    </div>
  )
}

TokenDialog.propTypes = { token: PropTypes.object.isRequired, onClose: PropTypes.func.isRequired }

/** Webhook triggers of a workflow: POST /hooks/{token} starts a run with the body as its input. */
function WorkflowTriggers({ workflowId, showConfirm, showError }) {
  const [triggers, setTriggers] = useState(null)
  const [error, setError] = useState(null)
  const [form, setForm] = useState(null)
  const [editing, setEditing] = useState(null)
  const [formError, setFormError] = useState('')
  const [busy, setBusy] = useState(false)
  const [token, setToken] = useState(null)
  const [secretNames, setSecretNames] = useState(null)

  const load = useCallback(async () => {
    try {
      setTriggers((await workflowService.getTriggers(workflowId))?.data ?? [])
      setError(null)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The triggers could not be loaded.'))
    }
  }, [workflowId])

  useEffect(() => { load() }, [load])

  const open = (trigger) => {
    setEditing(trigger)
    setForm(trigger
      ? { name: trigger.name, secretName: trigger.secretName ?? '', responseTimeoutSeconds: trigger.responseTimeoutSeconds ?? '', rateLimitPerMinute: String(trigger.rateLimitPerMinute), isEnabled: trigger.isEnabled }
      : emptyForm())
    setFormError('')
    // Without the permission to list secrets the name is typed.
    secretService.getAll().then(r => setSecretNames((r?.data?.data || r?.data || []).map(s => s.name))).catch(() => setSecretNames(null))
  }

  const save = async () => {
    const payload = triggerPayload(form)

    if (payload.error) {
      setFormError(payload.error)
      return
    }

    setBusy(true)
    try {
      if (editing) {
        await workflowService.updateTrigger(editing.id, { ...payload.value, isEnabled: form.isEnabled })
      } else {
        const created = (await workflowService.createTrigger({ workflowId, ...payload.value }))?.data
        setToken({ ...created, signed: !!payload.value.secretName })
      }

      setForm(null)
      await load()
    } catch (err) {
      setFormError(getApiErrorMessage(err, 'The trigger could not be saved.'))
    } finally {
      setBusy(false)
    }
  }

  const setEnabled = async (trigger, isEnabled) => {
    try {
      await workflowService.updateTrigger(trigger.id, { isEnabled })
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, 'The trigger could not be changed.'))
    }
  }

  const rotate = async (trigger) => {
    if (!(await showConfirm(`"${trigger.name}" gets a new address. The old one stops working at once.`, 'New Webhook Address', 'Make a new one', 'Cancel'))) return

    try {
      const rotated = (await workflowService.rotateTrigger(trigger.id))?.data
      setToken({ ...rotated, signed: !!trigger.secretName })
    } catch (err) {
      showError(getApiErrorMessage(err, 'The address could not be renewed.'))
    }
  }

  const remove = async (trigger) => {
    if (!(await showConfirm(`"${trigger.name}" is deleted, and its address stops working.`, 'Delete Trigger', 'Delete', 'Cancel'))) return

    try {
      await workflowService.deleteTrigger(trigger.id)
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, 'The trigger could not be deleted.'))
    }
  }

  const set = (field, value) => setForm(prev => ({ ...prev, [field]: value }))

  return (
    <div className="wft">
      <div className="wft-head">
        <span className="wft-hint">A POST with a JSON body to the address of a trigger starts a run; the body is the input of the run.</span>
        <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => open(null)}><Icon name="add" size={16} /> Add webhook</button>
      </div>

      {error && <div className="error">{error}</div>}

      {triggers?.length > 0 && (
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>Trigger</th>
                <th className="mv-col-tight">Signed</th>
                <th className="mv-col-tight">Waits</th>
                <th className="mv-col-tight">Limit</th>
                <th>Last call</th>
                <th className="mv-table-actions">Actions</th>
              </tr>
            </thead>
            <tbody>
              {triggers.map(trigger => (
                <tr key={trigger.id} className={'mv-table-row' + (trigger.isEnabled ? '' : ' tone-idle')}>
                  <td>
                    <span className="mv-table-primary">{trigger.name}</span>
                    <span className="mv-table-muted">{trigger.isEnabled ? 'Enabled' : 'Disabled'}</span>
                  </td>
                  <td className="mv-col-tight">{trigger.secretName ? <span title={`Secret ${trigger.secretName}`}>Yes</span> : <span className="mv-table-dim">No</span>}</td>
                  <td className="mv-col-tight">{trigger.responseTimeoutSeconds ? `${trigger.responseTimeoutSeconds}s` : <span className="mv-table-dim">No</span>}</td>
                  <td className="mv-col-tight">{trigger.rateLimitPerMinute}/min</td>
                  <td>{trigger.lastTriggeredAt ? formatDate(trigger.lastTriggeredAt) : <span className="mv-table-dim">Never</span>}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton icon={trigger.isEnabled ? 'pause' : 'play_arrow'} title={trigger.isEnabled ? 'Disable' : 'Enable'} onClick={() => setEnabled(trigger, !trigger.isEnabled)} />
                      <ActionButton icon="autorenew" title="New address" onClick={() => rotate(trigger)} />
                      <ActionButton intent="edit" icon="edit" title="Edit" onClick={() => open(trigger)} />
                      <ActionButton intent="danger" icon="delete" title="Delete" onClick={() => remove(trigger)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {triggers?.length === 0 && <p className="wft-hint">No webhook triggers.</p>}

      {form && (
        <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) setForm(null) }}>
          <div className="modal-content wft-form" role="dialog" aria-label={editing ? 'Edit webhook trigger' : 'Add webhook trigger'}>
            <div className="modal-header">
              <h2>{editing ? 'Edit Webhook Trigger' : 'Add Webhook Trigger'}</h2>
              <button className="modal-close-btn" onClick={() => setForm(null)} aria-label="Close"><Icon name="close" size={20} /></button>
            </div>
            <div className="modal-body">
              {formError && <div className="wft-error" role="alert"><Icon name="error" size={16} /> {formError}</div>}
              <label className="wft-label" htmlFor="wftName">Name *</label>
              <input id="wftName" className="form-input" value={form.name} onChange={e => set('name', e.target.value)} maxLength={100} autoComplete="off" />

              <label className="wft-label" htmlFor="wftSecret">Signing secret</label>
              {secretNames ? (
                <Select id="wftSecret" value={form.secretName} onChange={e => set('secretName', e.target.value)}>
                  <option value="">None: anyone with the address may call it</option>
                  {secretNames.map(name => <option key={name} value={name}>{name}</option>)}
                </Select>
              ) : (
                <input id="wftSecret" className="form-input" value={form.secretName} onChange={e => set('secretName', e.target.value)} placeholder="Name of a secret of this project" autoComplete="off" />
              )}
              <span className="wft-hint">With a secret, each request carries an HMAC-SHA256 signature of its timestamp and body.</span>

              <div className="wft-row">
                <div>
                  <label className="wft-label" htmlFor="wftWait">Wait for the run (s)</label>
                  <input id="wftWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder="Answer at once" />
                </div>
                <div>
                  <label className="wft-label" htmlFor="wftRate">Requests a minute</label>
                  <input id="wftRate" className="form-input" type="number" min={1} max={10000} value={form.rateLimitPerMinute} onChange={e => set('rateLimitPerMinute', e.target.value)} />
                </div>
              </div>

              {editing && (
                <label className="wft-check"><input type="checkbox" checked={form.isEnabled} onChange={e => set('isEnabled', e.target.checked)} /> Enabled</label>
              )}
              {!editing && <span className="wft-hint">The address is shown once, after saving.</span>}
            </div>
            <div className="modal-footer">
              <button className="wfd-btn" onClick={() => setForm(null)} disabled={busy}>Cancel</button>
              <button className="wfd-btn wfd-btn-primary" onClick={save} disabled={busy}>{busy ? 'Saving…' : editing ? 'Save' : 'Add'}</button>
            </div>
          </div>
        </div>
      )}

      {token && <TokenDialog token={token} onClose={() => setToken(null)} />}
    </div>
  )
}

WorkflowTriggers.propTypes = {
  workflowId: PropTypes.string.isRequired,
  showConfirm: PropTypes.func.isRequired,
  showError: PropTypes.func.isRequired,
}

export default WorkflowTriggers

import { useCallback, useEffect, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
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
  const { t } = useTranslation('workflows')
  const [copied, setCopied] = useState(null)
  const url = webhookUrl(token.path)

  const copy = async (what, text) => {
    await copyText(text)
    setCopied(what)
  }

  return (
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget) onClose() }}>
      <div className="modal-content wft-token" role="dialog" aria-label={t('triggers.addressTitle')}>
        <div className="modal-header">
          <h2><Icon name="key" size={22} /> {t('triggers.addressTitle')}</h2>
          <button className="modal-close-btn" onClick={onClose} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wft-warning"><Icon name="warning" size={16} /> {t('triggers.warning')}</p>
          <div className="wft-copy">
            <code>{url}</code>
            <button type="button" className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => copy('url', url)}>
              <Icon name={copied === 'url' ? 'check' : 'content_copy'} size={14} /> {copied === 'url' ? t('common:actions.copied') : t('common:actions.copy')}
            </button>
          </div>
          <p className="wft-hint">{token.signed ? t('triggers.signedHint') : t('triggers.callHint')}</p>
          <pre className="wft-example">{curlExample(url, token.signed)}</pre>
        </div>
        <div className="modal-footer">
          <button className="wfd-btn wfd-btn-primary" onClick={onClose}>{t('common:actions.done')}</button>
        </div>
      </div>
    </div>
  )
}

TokenDialog.propTypes = { token: PropTypes.object.isRequired, onClose: PropTypes.func.isRequired }

/** Webhook triggers of a workflow: POST /hooks/{token} starts a run with the body as its input. */
function WorkflowTriggers({ workflowId, showConfirm, showError }) {
  const { t } = useTranslation('workflows')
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
      setError(getApiErrorMessage(err, t('triggers.loadFailed')))
    }
  }, [workflowId, t])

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
      setFormError(getApiErrorMessage(err, t('triggers.saveFailed')))
    } finally {
      setBusy(false)
    }
  }

  const setEnabled = async (trigger, isEnabled) => {
    try {
      await workflowService.updateTrigger(trigger.id, { isEnabled })
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.changeFailed')))
    }
  }

  const rotate = async (trigger) => {
    if (!(await showConfirm(t('triggers.rotateConfirm', { name: trigger.name }), t('triggers.rotateTitle'), t('triggers.rotateAction'), t('common:actions.cancel')))) return

    try {
      const rotated = (await workflowService.rotateTrigger(trigger.id))?.data
      setToken({ ...rotated, signed: !!trigger.secretName })
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.rotateFailed')))
    }
  }

  const remove = async (trigger) => {
    if (!(await showConfirm(t('triggers.deleteConfirm', { name: trigger.name }), t('triggers.deleteTitle'), t('common:actions.delete'), t('common:actions.cancel')))) return

    try {
      await workflowService.deleteTrigger(trigger.id)
      await load()
    } catch (err) {
      showError(getApiErrorMessage(err, t('triggers.deleteFailed')))
    }
  }

  const set = (field, value) => setForm(prev => ({ ...prev, [field]: value }))

  return (
    <div className="wft">
      <div className="wft-head">
        <span className="wft-hint">{t('triggers.intro')}</span>
        <button className="dtl-btn dtl-btn--secondary dtl-btn--sm" onClick={() => open(null)}><Icon name="add" size={16} /> {t('triggers.add')}</button>
      </div>

      {error && <div className="error">{error}</div>}

      {triggers?.length > 0 && (
        <div className="mv-table-scroll">
          <table className="mv-table">
            <thead>
              <tr>
                <th>{t('triggers.columns.trigger')}</th>
                <th className="mv-col-tight">{t('triggers.columns.signed')}</th>
                <th className="mv-col-tight">{t('triggers.columns.waits')}</th>
                <th className="mv-col-tight">{t('triggers.columns.limit')}</th>
                <th>{t('triggers.columns.lastCall')}</th>
                <th className="mv-table-actions">{t('common:fields.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {triggers.map(trigger => (
                <tr key={trigger.id} className={'mv-table-row' + (trigger.isEnabled ? '' : ' tone-idle')}>
                  <td>
                    <span className="mv-table-primary">{trigger.name}</span>
                    <span className="mv-table-muted">{trigger.isEnabled ? t('common:values.enabled') : t('common:values.disabled')}</span>
                  </td>
                  <td className="mv-col-tight">{trigger.secretName ? <span title={t('triggers.secretTitle', { name: trigger.secretName })}>{t('common:values.yes')}</span> : <span className="mv-table-dim">{t('common:values.no')}</span>}</td>
                  <td className="mv-col-tight">{trigger.responseTimeoutSeconds ? t('common:time.units.sDecimal', { value: trigger.responseTimeoutSeconds }) : <span className="mv-table-dim">{t('common:values.no')}</span>}</td>
                  <td className="mv-col-tight">{t('triggers.perMinute', { rate: trigger.rateLimitPerMinute })}</td>
                  <td>{trigger.lastTriggeredAt ? formatDate(trigger.lastTriggeredAt) : <span className="mv-table-dim">{t('common:state.never')}</span>}</td>
                  <td className="mv-table-actions">
                    <TableActions>
                      <ActionButton icon={trigger.isEnabled ? 'pause' : 'play_arrow'} title={trigger.isEnabled ? t('common:actions.disable') : t('common:actions.enable')} onClick={() => setEnabled(trigger, !trigger.isEnabled)} />
                      <ActionButton icon="autorenew" title={t('triggers.newAddress')} onClick={() => rotate(trigger)} />
                      <ActionButton intent="edit" icon="edit" title={t('common:actions.edit')} onClick={() => open(trigger)} />
                      <ActionButton intent="danger" icon="delete" title={t('common:actions.delete')} onClick={() => remove(trigger)} />
                    </TableActions>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {triggers?.length === 0 && <p className="wft-hint">{t('triggers.empty')}</p>}

      {form && (
        <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) setForm(null) }}>
          <div className="modal-content wft-form" role="dialog" aria-label={editing ? t('triggers.editTitle') : t('triggers.addTitle')}>
            <div className="modal-header">
              <h2>{editing ? t('triggers.editTitle') : t('triggers.addTitle')}</h2>
              <button className="modal-close-btn" onClick={() => setForm(null)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>
            <div className="modal-body">
              {formError && <div className="wft-error" role="alert"><Icon name="error" size={16} /> {formError}</div>}
              <label className="wft-label" htmlFor="wftName">{t('triggers.name')}</label>
              <input id="wftName" className="form-input" value={form.name} onChange={e => set('name', e.target.value)} maxLength={100} autoComplete="off" />

              <label className="wft-label" htmlFor="wftSecret">{t('triggers.secret')}</label>
              {secretNames ? (
                <Select id="wftSecret" value={form.secretName} onChange={e => set('secretName', e.target.value)}>
                  <option value="">{t('triggers.secretNone')}</option>
                  {secretNames.map(name => <option key={name} value={name}>{name}</option>)}
                </Select>
              ) : (
                <input id="wftSecret" className="form-input" value={form.secretName} onChange={e => set('secretName', e.target.value)} placeholder={t('triggers.secretPlaceholder')} autoComplete="off" />
              )}
              <span className="wft-hint">{t('triggers.secretHint')}</span>

              <div className="wft-row">
                <div>
                  <label className="wft-label" htmlFor="wftWait">{t('triggers.wait')}</label>
                  <input id="wftWait" className="form-input" type="number" min={1} max={60} value={form.responseTimeoutSeconds} onChange={e => set('responseTimeoutSeconds', e.target.value)} placeholder={t('triggers.waitPlaceholder')} />
                </div>
                <div>
                  <label className="wft-label" htmlFor="wftRate">{t('triggers.rate')}</label>
                  <input id="wftRate" className="form-input" type="number" min={1} max={10000} value={form.rateLimitPerMinute} onChange={e => set('rateLimitPerMinute', e.target.value)} />
                </div>
              </div>

              {editing && (
                <label className="wft-check"><input type="checkbox" checked={form.isEnabled} onChange={e => set('isEnabled', e.target.checked)} /> {t('common:values.enabled')}</label>
              )}
              {!editing && <span className="wft-hint">{t('triggers.addressOnce')}</span>}
            </div>
            <div className="modal-footer">
              <button className="wfd-btn" onClick={() => setForm(null)} disabled={busy}>{t('common:actions.cancel')}</button>
              <button className="wfd-btn wfd-btn-primary" onClick={save} disabled={busy}>{busy ? t('common:state.saving') : editing ? t('common:actions.save') : t('common:actions.add')}</button>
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

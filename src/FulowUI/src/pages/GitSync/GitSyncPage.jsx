import { useState, useEffect, useCallback, useMemo } from 'react'
import { useTranslation, Trans } from 'react-i18next'
import gitSyncService from '../../services/gitSyncService'
import secretService from '../../services/secretService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl } from '../../i18n/format'
import { userCan } from '../../utils/permissions'
import '../UserManagement/RoleList.css'
import './GitSyncPage.css'
import { PageHeader } from '../Settings/SettingsHubParts'
import Select from '../../components/Select'
import SuggestInput from '../../components/SuggestInput'
import {
  AUTH_KINDS,
  CONFLICT_POLICIES,
  changeTone,
  emptyConnection,
  fromConnection,
  initialSelection,
  isApplicable,
  shortCommit,
  splitPlan,
  statusTone,
  toConnectionPayload,
  validateConnection,
} from './gitSyncHelpers'

const messageOf = (response, fallback) => response?.messages?.map(m => m.message).filter(Boolean).join(' ') || fallback

/**
 * Git sync of the current project: its jobs, workflows and calendars kept as JSON files in a
 * branch. Push writes the project to the branch; a pull is planned first, reviewed here and then
 * applied with the commit it was planned from.
 */
function GitSyncPage() {
  const { t } = useTranslation('gitSync')
  const { modalProps, showConfirm, showSuccess, showError } = useModal()

  const [connection, setConnection] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [editing, setEditing] = useState(false)
  const [form, setForm] = useState(emptyConnection())
  const [formError, setFormError] = useState('')
  const [saving, setSaving] = useState(false)
  const [secrets, setSecrets] = useState([])

  const [plan, setPlan] = useState(null)
  const [selected, setSelected] = useState(new Set())
  const [busy, setBusy] = useState(null)
  const [showUnchanged, setShowUnchanged] = useState(false)

  const [pushOpen, setPushOpen] = useState(false)
  const [pushMessage, setPushMessage] = useState('')
  const [blocked, setBlocked] = useState(null)

  const canEdit = userCan('GitSyncManagement.Update')
  const canPush = userCan('GitSyncManagement.Push')
  const canPull = userCan('GitSyncManagement.Pull')

  const load = useCallback(async () => {
    try {
      setError(null)
      const response = await gitSyncService.getConnection()
      const data = response?.data ?? null
      setConnection(data)
      if (!data) setForm(emptyConnection())
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t])

  useEffect(() => { load() }, [load])

  // Names only: the panel never reads secret values.
  useEffect(() => {
    if (!canEdit || !userCan('SecretManagement.List')) return
    secretService.getAll()
      .then(response => setSecrets((response?.data?.data || response?.data || []).map(s => s.name)))
      .catch(() => setSecrets([]))
  }, [canEdit])

  const startEdit = () => {
    setForm(connection ? fromConnection(connection) : emptyConnection())
    setFormError('')
    setEditing(true)
  }

  const saveConnection = async () => {
    const problem = validateConnection(form)
    if (problem) {
      setFormError(t(problem))
      return
    }

    setSaving(true)
    setFormError('')
    try {
      const response = await gitSyncService.saveConnection(toConnectionPayload(form))
      if (response?.isSuccess === false) {
        setFormError(messageOf(response, t('errors.save')))
        return
      }
      reportToTour('git connection saved')
      setConnection(response?.data ?? null)
      setEditing(false)
      setPlan(null)
      await showSuccess(t('toast.saved'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('errors.save')))
    } finally {
      setSaving(false)
    }
  }

  const disconnect = async () => {
    const confirmed = await showConfirm(t('disconnect.message'), t('disconnect.title'), t('disconnect.confirm'), t('common:actions.cancel'))
    if (!confirmed) return

    try {
      const response = await gitSyncService.deleteConnection()
      if (response?.isSuccess === false) {
        await showError(messageOf(response, t('errors.save')))
        return
      }
      reportToTour('git connection removed')
      setConnection(null)
      setPlan(null)
      setForm(emptyConnection())
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.save')))
    }
  }

  const planPull = async () => {
    setBusy('plan')
    try {
      const response = await gitSyncService.planPull()
      if (response?.isSuccess === false) {
        await showError(messageOf(response, t('errors.plan')))
        return
      }
      setPlan(response.data)
      setSelected(initialSelection(response.data))
      setShowUnchanged(false)
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.plan')))
    } finally {
      setBusy(null)
      load()
    }
  }

  const applyPull = async () => {
    const confirmed = await showConfirm(t('pull.confirm', { count: selected.size }), t('pull.title'), t('pull.apply'), t('common:actions.cancel'))
    if (!confirmed) return

    setBusy('pull')
    try {
      const response = await gitSyncService.pull(plan.commit, [...selected])
      const result = response?.data
      setPlan(null)
      if (response?.isSuccess === false && !result) {
        await showError(messageOf(response, t('errors.pull')))
        return
      }
      const summary = t('pull.result', { created: result?.created ?? 0, updated: result?.updated ?? 0, deleted: result?.deleted ?? 0 })
      if (result?.failed?.length) await showError(`${summary}\n${result.failed.join('\n')}`)
      else {
        reportToTour('pull applied')
        await showSuccess(summary)
      }
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.pull')))
    } finally {
      setBusy(null)
      load()
    }
  }

  const push = async (force = false) => {
    setBusy('push')
    try {
      const response = await gitSyncService.push(pushMessage, force)
      const result = response?.data
      if (response?.isSuccess === false) {
        if (result?.blocked?.length) {
          setBlocked(result.blocked)
          return
        }
        await showError(messageOf(response, t('errors.push')))
        return
      }
      reportToTour('push finished')
      setPushOpen(false)
      setPushMessage('')
      setBlocked(null)
      setPlan(null)
      await showSuccess(result?.nothingToCommit ? t('push.nothing') : t('push.done', { commit: shortCommit(result?.commit), files: result?.files ?? 0 }))
    } catch (err) {
      await showError(getApiErrorMessage(err, t('errors.push')))
    } finally {
      setBusy(null)
      load()
    }
  }

  const forcePush = async () => {
    const confirmed = await showConfirm(t('push.forceMessage', { count: blocked?.length ?? 0 }), t('push.forceTitle'), t('push.force'), t('common:actions.cancel'))
    if (confirmed) push(true)
  }

  const toggle = (key) => setSelected(prev => {
    const next = new Set(prev)
    if (next.has(key)) next.delete(key)
    else next.add(key)
    return next
  })

  const { changes, unchanged } = useMemo(() => splitPlan(plan), [plan])

  if (loading) return <SkeletonTable rows={6} columns={3} />
  if (error) return <div className="error">{error}</div>

  const showForm = editing || !connection

  return (
    <div className="page role-list git-sync">
      <Modal {...modalProps} />

      <PageHeader icon="account_tree" title={t('title')}>
        {connection && !editing && (
          <>
            {canPull && (
              <button className="create-btn is-secondary" data-tour="git-sync.plan" onClick={planPull} disabled={!!busy}>
                <Icon name={busy === 'plan' ? 'progress_activity' : 'download'} size={18} />
                <span>{t('actions.plan')}</span>
              </button>
            )}
            {canPush && (
              <button className="create-btn" data-tour="git-sync.push" onClick={() => { setBlocked(null); setPushOpen(true) }} disabled={!!busy}>
                <Icon name="upload" size={18} />
                <span>{t('actions.push')}</span>
              </button>
            )}
          </>
        )}
      </PageHeader>

      <div className="git-sync-banner">
        <Icon name="info" size={20} />
        <span><Trans t={t} i18nKey="banner" components={{ code: <code /> }} /></span>
      </div>

      {connection && !editing && (
        <div className="git-sync-card">
          <div className="git-sync-card-head">
            <div>
              <div className="git-sync-repo"><Icon name="account_tree" size={18} /> <code>{connection.repositoryUrl}</code></div>
              <div className="mv-table-muted">
                {t('status.where', { branch: connection.branch, path: connection.path || '/' })}
                {' · '}{t(`policies.${connection.conflictPolicy}`)}
                {connection.allowDeletes && <> · {t('status.deletes')}</>}
              </div>
            </div>
            {canEdit && (
              <div className="git-sync-card-actions">
                <button className="btn-cancel" data-tour="git-sync.edit" onClick={startEdit}>{t('common:actions.edit')}</button>
                <button className="btn-cancel is-danger" data-tour="git-sync.disconnect" onClick={disconnect}>{t('disconnect.title')}</button>
              </div>
            )}
          </div>

          <dl className="git-sync-facts">
            <div>
              <dt>{t('status.last')}</dt>
              <dd>
                {connection.lastOperation
                  ? <><span className={`git-sync-badge is-${statusTone(connection.lastStatus)}`}>{t(`statuses.${connection.lastStatus}`, connection.lastStatus)}</span> {t(`operations.${connection.lastOperation}`, connection.lastOperation)} · {formatDateTimeIntl(connection.lastOperationAt)}</>
                  : t('status.never')}
              </dd>
            </div>
            <div>
              <dt>{t('status.commit')}</dt>
              <dd><code>{shortCommit(connection.lastCommit) || '—'}</code></dd>
            </div>
            <div>
              <dt>{t('status.tracked')}</dt>
              <dd>{connection.trackedItems}</dd>
            </div>
            <div>
              <dt>{t('status.schedule')}</dt>
              <dd>
                {connection.scheduledSyncEnabled
                  ? t(connection.scheduledSyncDryRun ? 'status.scheduleDryRun' : 'status.scheduleApply', { minutes: connection.scheduledSyncIntervalMinutes, at: formatDateTimeIntl(connection.nextScheduledSyncAt) })
                  : t('status.scheduleOff')}
              </dd>
            </div>
          </dl>

          {connection.lastMessage && <p className="git-sync-message">{connection.lastMessage}</p>}
        </div>
      )}

      {showForm && (canEdit ? (
        <div className="git-sync-card" data-tour-scope="git-sync.form">
          <h3>{connection ? t('form.editTitle') : t('form.createTitle')}</h3>
          {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}

          <div className="form-group">
            <label htmlFor="gitUrl">{t('form.url')} *</label>
            <input id="gitUrl" className="form-input" value={form.repositoryUrl} onChange={(e) => setForm(p => ({ ...p, repositoryUrl: e.target.value }))} placeholder="https://github.com/acme/fulow-ops.git" spellCheck={false} autoComplete="off" />
          </div>

          <div className="git-sync-grid">
            <div className="form-group">
              <label htmlFor="gitBranch">{t('form.branch')}</label>
              <input id="gitBranch" className="form-input" value={form.branch} onChange={(e) => setForm(p => ({ ...p, branch: e.target.value }))} spellCheck={false} />
            </div>
            <div className="form-group">
              <label htmlFor="gitPath"><InfoTip text={t('form.pathHint')} />{t('form.path')}</label>
              <input id="gitPath" className="form-input" value={form.path} onChange={(e) => setForm(p => ({ ...p, path: e.target.value }))} placeholder="fulow/prod" spellCheck={false} />
            </div>
          </div>

          <div className="git-sync-grid">
            <div className="form-group">
              <label htmlFor="gitAuth">{t('form.auth')}</label>
              <Select id="gitAuth" className="form-input" value={form.authKind} onChange={(e) => setForm(p => ({ ...p, authKind: e.target.value }))}>
                {AUTH_KINDS.map(kind => <option key={kind} value={kind}>{t(`auth.${kind}`)}</option>)}
              </Select>
            </div>
            {form.authKind !== 'None' && (
              <div className="form-group">
                <label htmlFor="gitSecret"><InfoTip text={t(form.authKind === 'Token' ? 'form.secretHintToken' : 'form.secretHintSsh')} />{t('form.secret')} *</label>
                <SuggestInput id="gitSecret" className="form-input" options={secrets.map(name => ({ value: name }))} value={form.secretName} onChange={(e) => setForm(p => ({ ...p, secretName: e.target.value }))} spellCheck={false} autoComplete="off" />
              </div>
            )}
          </div>

          {form.authKind === 'Token' && (
            <div className="form-group">
              <label htmlFor="gitUser"><InfoTip text={t('form.tokenUserHint')} />{t('form.tokenUser')}</label>
              <input id="gitUser" className="form-input" value={form.tokenUserName} onChange={(e) => setForm(p => ({ ...p, tokenUserName: e.target.value }))} placeholder="x-access-token" spellCheck={false} />
            </div>
          )}

          <div className="form-group">
            <label htmlFor="gitPolicy"><InfoTip text={t(`policyHints.${form.conflictPolicy}`)} />{t('form.policy')}</label>
            <Select id="gitPolicy" className="form-input" value={form.conflictPolicy} onChange={(e) => setForm(p => ({ ...p, conflictPolicy: e.target.value }))}>
              {CONFLICT_POLICIES.map(policy => <option key={policy} value={policy}>{t(`policies.${policy}`)}</option>)}
            </Select>
          </div>

          <label className="git-sync-check mv-switch">
            <input type="checkbox" checked={form.allowDeletes} onChange={(e) => setForm(p => ({ ...p, allowDeletes: e.target.checked }))} />
            <span>{t('form.allowDeletes')}</span>
          </label>

          <label className="git-sync-check mv-switch">
            <input type="checkbox" checked={form.scheduledSyncEnabled} onChange={(e) => setForm(p => ({ ...p, scheduledSyncEnabled: e.target.checked }))} />
            <span>{t('form.schedule')}</span>
          </label>

          {form.scheduledSyncEnabled && (
            <div className="git-sync-grid">
              <div className="form-group">
                <label htmlFor="gitInterval">{t('form.interval')}</label>
                <input id="gitInterval" type="number" min="5" max="10080" className="form-input" value={form.scheduledSyncIntervalMinutes} onChange={(e) => setForm(p => ({ ...p, scheduledSyncIntervalMinutes: e.target.value }))} />
              </div>
              <label className="git-sync-check mv-switch">
                <input type="checkbox" checked={form.scheduledSyncDryRun} onChange={(e) => setForm(p => ({ ...p, scheduledSyncDryRun: e.target.checked }))} />
                <span>{t('form.dryRun')}</span>
              </label>
            </div>
          )}

          <div className="git-sync-form-actions">
            {connection && <button className="btn-cancel" onClick={() => setEditing(false)}>{t('common:actions.cancel')}</button>}
            <button className="btn-submit" data-tour="git-sync.save" onClick={saveConnection} disabled={saving}>{saving ? t('common:state.saving') : t('form.save')}</button>
          </div>
        </div>
      ) : (
        <div className="empty-state-card">
          <div className="empty-icon"><Icon name="account_tree" size={64} /></div>
          <h3>{t('empty.title')}</h3>
          <p>{t('empty.text')}</p>
        </div>
      ))}

      {plan && (
        <div className="git-sync-card">
          <div className="git-sync-card-head">
            <div>
              <h3>{t('plan.title', { commit: shortCommit(plan.commit) || t('plan.emptyBranch') })}</h3>
              <div className="mv-table-muted">
                {t('plan.summary', { creates: plan.summary.creates, updates: plan.summary.updates, deletes: plan.summary.deletes, conflicts: plan.summary.conflicts, pending: plan.summary.pendingPush })}
              </div>
            </div>
            {canPull && (
              <button className="btn-submit" data-tour="git-sync.apply" onClick={applyPull} disabled={!!busy || selected.size === 0}>
                {busy === 'pull' ? t('pull.applying') : t('pull.applyCount', { count: selected.size })}
              </button>
            )}
          </div>

          {plan.errors?.length > 0 && (
            <div className="form-error git-sync-errors">
              <Icon name="error" size={16} />
              <ul>{plan.errors.map(e => <li key={e}>{e}</li>)}</ul>
            </div>
          )}

          {changes.length === 0 ? (
            <p className="mv-table-muted">{t('plan.nothing')}</p>
          ) : (
            <div className="mv-table-scroll">
              <table className="mv-table">
                <thead>
                  <tr>
                    <th aria-label={t('plan.select')} />
                    <th>{t('plan.item')}</th>
                    <th>{t('plan.change')}</th>
                    <th>{t('plan.fields')}</th>
                  </tr>
                </thead>
                <tbody>
                  {changes.map(item => (
                    <tr key={item.key} className="mv-table-row">
                      <td>
                        <input type="checkbox" checked={selected.has(item.key)} disabled={!isApplicable(item)} onChange={() => toggle(item.key)} aria-label={item.name} />
                      </td>
                      <td>
                        <span className="mv-table-primary">{item.name}</span>
                        <span className="mv-table-muted">{t(`kinds.${item.kind}`)}{item.path ? ` · ${item.path}` : ''}</span>
                      </td>
                      <td>
                        <span className={`git-sync-badge is-${changeTone(item)}`}>{t(`changes.${item.change}`)}</span>
                        {isApplicable(item) && <span className="mv-table-muted">{t(`actionsShort.${item.action}`)}</span>}
                        {item.note && <span className="mv-table-muted git-sync-note">{item.note}</span>}
                      </td>
                      <td><span className="mv-table-muted">{item.changedFields?.join(', ') || '—'}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {unchanged.length > 0 && (
            <button type="button" className="git-sync-link" onClick={() => setShowUnchanged(v => !v)}>
              {t('plan.unchanged', { count: unchanged.length })}
            </button>
          )}
          {showUnchanged && <p className="mv-table-muted">{unchanged.map(i => i.name).join(', ')}</p>}
        </div>
      )}

      {pushOpen && (
        <div className="modal-overlay" onClick={(e) => { if (e.target === e.currentTarget) setPushOpen(false) }}>
          <div className="form-modal" role="dialog" aria-modal="true" aria-label={t('push.title')}>
            <div className="form-modal-header">
              <h2>{t('push.title')}</h2>
              <button className="modal-close-btn" onClick={() => setPushOpen(false)} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
            </div>
            <div className="form-modal-body" data-tour-scope="git-sync.push-form">
              <p className="field-hint">{t('push.hint', { branch: connection?.branch })}</p>
              <div className="form-group">
                <label htmlFor="gitMessage">{t('push.message')}</label>
                <textarea id="gitMessage" className="form-input" rows={3} value={pushMessage} onChange={(e) => setPushMessage(e.target.value)} placeholder={t('push.messagePlaceholder')} />
              </div>
              {blocked && (
                <div className="form-error git-sync-errors" role="alert">
                  <Icon name="warning" size={16} />
                  <div>
                    <p>{t('push.blocked', { count: blocked.length })}</p>
                    <ul>{blocked.slice(0, 8).map(item => <li key={item.key}>{item.name} · {t(`changes.${item.change}`)}</li>)}</ul>
                  </div>
                </div>
              )}
            </div>
            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={() => setPushOpen(false)}>{t('common:actions.cancel')}</button>
              {blocked && <button className="btn-cancel is-danger" data-tour="git-sync.force-push" onClick={forcePush} disabled={!!busy}>{t('push.force')}</button>}
              <button className="btn-submit" data-tour="git-sync.push-confirm" onClick={() => push(false)} disabled={!!busy}>{busy === 'push' ? t('push.pushing') : t('push.submit')}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

export default GitSyncPage

import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import assistantService from '../../services/assistantService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { SkeletonTable } from '../../components/Skeleton'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import { PageHeader } from '../Settings/SettingsHubParts'
import { formatDateTime } from '../../utils/dateUtils'
import Select from '../../components/Select'
import useDataChanged from '../../hooks/useDataChanged'
import '../UserManagement/RoleList.css'
import '../AiUsage/AiUsage.css'
import './AiAgentPage.css'

// The order of the enums of the API.
const EVENTS = ['occurrenceFailed', 'workflowRunFailed', 'workerOffline', 'jobAutoDisabled', 'budgetReached', 'digest']
const TASK_STATUSES = ['queued', 'running', 'done', 'failed', 'skipped']
const PROPOSAL_STATUSES = ['pending', 'applied', 'rejected', 'failed']

const hourOrNull = (value) => (value === '' || value == null ? null : Number(value))

/**
 * The background agent: whether it runs, the AI connection it uses and its daily limit, which events it investigates,
 * and below, what it found and the changes it proposed, which a person applies or rejects.
 */

// "ScheduledJobManagement.List" → { label: "Scheduled Job", actions: ["List", ...] }, grouped and sorted.
const permissionGroups = (permissions = []) => {
  const groups = new Map()

  for (const permission of permissions) {
    const [name, action] = permission.split('.')
    if (!groups.has(name)) groups.set(name, { name, label: name.replace(/(Management|Administration)$/, '').replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^Ai /, 'AI ').replace(/ Ai /, ' AI ') || name, actions: [] })
    if (action) groups.get(name).actions.push(action)
  }

  return [...groups.values()].sort((a, b) => a.label.localeCompare(b.label))
}

function AiAgentPage() {
  const { t } = useTranslation('ai')
  const [settings, setSettings] = useState(null)
  const [connections, setConnections] = useState([])
  const [tasks, setTasks] = useState([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)
  const [saving, setSaving] = useState(false)
  const [formError, setFormError] = useState('')
  const [open, setOpen] = useState(null)
  const [deciding, setDeciding] = useState(null)

  const { modalProps, showConfirm, showSuccess, showError } = useModal()
  const canManage = userCan('AiAssistantManagement.ManageAgent')

  const loadTasks = useCallback(async () => {
    const response = await assistantService.getAgentTasks()
    setTasks(response?.data || [])
  }, [])

  useDataChanged(() => loadTasks())

  const load = useCallback(async () => {
    try {
      setError(null)
      const [agent, assistant] = await Promise.all([assistantService.getAgentSettings(), assistantService.getSettings()])
      setSettings(agent?.data || null)
      setConnections(assistant?.data?.connections || [])
      await loadTasks()
    } catch (err) {
      setError(getApiErrorMessage(err, t('agent.errors.load')))
    } finally {
      setLoading(false)
    }
  }, [t, loadTasks])

  useEffect(() => {
    load()
  }, [load])

  // Investigations finish in the background.
  useEffect(() => {
    if (!tasks.some(task => task.status <= 1)) return undefined
    const timer = setInterval(() => loadTasks().catch(() => {}), 10000)
    return () => clearInterval(timer)
  }, [tasks, loadTasks])

  const setField = (field, value) => setSettings(prev => ({ ...prev, [field]: value }))
  const setWatch = (event, field, value) => setSettings(prev => ({ ...prev, watches: prev.watches.map(w => (w.event === event ? { ...w, [field]: value } : w)) }))

  const save = async () => {
    setSaving(true)
    setFormError('')

    try {
      const response = await assistantService.saveAgentSettings({
        ...settings,
        connectionId: settings.connectionId || null,
        dailyLimit: settings.dailyLimit === '' || settings.dailyLimit == null ? null : Number(settings.dailyLimit),
        digestHour: hourOrNull(settings.digestHour),
        watches: settings.watches.map(w => ({ ...w, cooldownMinutes: Number(w.cooldownMinutes) || 60, quietFrom: hourOrNull(w.quietFrom), quietTo: hourOrNull(w.quietTo) }))
      })

      if (response?.isSuccess === false) {
        setFormError(response.messages?.map(m => m.message).join(' ') || t('agent.errors.save'))
        return
      }

      reportToTour('ai agent settings saved')
      setSettings(response.data)
      await showSuccess(t('agent.toast.saved'))
    } catch (err) {
      setFormError(getApiErrorMessage(err, t('agent.errors.save')))
    } finally {
      setSaving(false)
    }
  }

  const decide = async (proposal, apply) => {
    if (apply) {
      const confirmed = await showConfirm(t('agent.proposals.applyMessage', { tool: proposal.toolName }), t('agent.proposals.applyTitle'), t('agent.proposals.apply'), t('common:actions.cancel'))
      if (!confirmed) return
    }

    setDeciding(proposal.id)

    try {
      const response = await assistantService.decideAgentProposal(proposal.id, apply)
      if (response?.isSuccess === false) await showError(response.messages?.[0]?.message || t('agent.errors.decide'))
      else if (response?.data?.status === 3) await showError(response.data.result || t('agent.errors.decide'))
      else reportToTour(apply ? 'proposal applied' : 'proposal rejected')
      await loadTasks()
    } catch (err) {
      await showError(getApiErrorMessage(err, t('agent.errors.decide')))
    } finally {
      setDeciding(null)
    }
  }

  if (loading) return <SkeletonTable rows={4} columns={4} />
  if (error) return <div className="error">{error}</div>

  const pending = tasks.reduce((count, task) => count + task.proposals.filter(p => p.status === 0).length, 0)

  return (
    <div className="page role-list ai-usage ai-agent">
      <Modal {...modalProps} />

      <PageHeader icon="robot_2" title={t('agent.title')} count={pending || undefined} />

      {settings && (
        <section className="mv-table-card ai-agent-settings" data-tour-scope="ai-agent.form">
          {formError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{formError}</span></div>}
          <p className="ai-agent-intro">{t('agent.intro')}</p>

          <div className="ai-agent-grid">
            <label className="ai-usage-check mv-switch">
              <input type="checkbox" checked={settings.isEnabled} disabled={!canManage} onChange={(e) => setField('isEnabled', e.target.checked)} />
              <InfoTip text={t('agent.form.enabledHint')} />
              <span>{t('agent.form.enabled')}</span>
            </label>

            <div className="form-group">
              <label htmlFor="agentConnection"><InfoTip text={t('agent.form.connectionHint')} />{t('agent.form.connection')}</label>
              <Select id="agentConnection" className="form-input" value={settings.connectionId || ''} disabled={!canManage} onChange={(e) => setField('connectionId', e.target.value || null)}>
                <option value="">{t('agent.form.noConnection')}</option>
                {connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
              </Select>
            </div>

            <div className="form-group">
              <label htmlFor="agentLimit"><InfoTip text={t('agent.form.dailyLimitHint')} />{t('agent.form.dailyLimit')}</label>
              <input id="agentLimit" type="number" min="0" step="0.01" className="form-input" value={settings.dailyLimit ?? ''} disabled={!canManage} onChange={(e) => setField('dailyLimit', e.target.value)} />
            </div>

            <div className="form-group">
              <label htmlFor="agentDigest"><InfoTip text={t('agent.form.digestHourHint')} />{t('agent.form.digestHour')}</label>
              <Select id="agentDigest" className="form-input" value={settings.digestHour ?? ''} disabled={!canManage} onChange={(e) => setField('digestHour', e.target.value)}>
                <option value="">{t('agent.form.noDigest')}</option>
                {Array.from({ length: 24 }, (_, h) => <option key={h} value={h}>{`${String(h).padStart(2, '0')}:00 UTC`}</option>)}
              </Select>
            </div>
          </div>

          <div className="mv-table-scroll">
            <table className="mv-table ai-agent-watches">
              <thead>
                <tr>
                  <th>{t('agent.watches.event')}</th>
                  <th><InfoTip text={t('agent.watches.filterHint')} />{t('agent.watches.filter')}</th>
                  <th><InfoTip text={t('agent.watches.cooldownHint')} />{t('agent.watches.cooldown')}</th>
                  <th><InfoTip text={t('agent.watches.quietHint')} />{t('agent.watches.quiet')}</th>
                </tr>
              </thead>
              <tbody>
                {settings.watches.map(w => (
                  <tr key={w.event} className="mv-table-row">
                    <td>
                      <label className="ai-usage-check mv-switch">
                        <input type="checkbox" checked={w.isEnabled} disabled={!canManage} onChange={(e) => setWatch(w.event, 'isEnabled', e.target.checked)} />
                        <span>{t(`agent.events.${EVENTS[w.event]}`)}</span>
                      </label>
                    </td>
                    <td><input type="text" maxLength={200} className="form-input" aria-label={t('agent.watches.filter')} value={w.filter || ''} disabled={!canManage} onChange={(e) => setWatch(w.event, 'filter', e.target.value)} /></td>
                    <td><input type="number" min="1" max="10080" className="form-input" aria-label={t('agent.watches.cooldown')} value={w.cooldownMinutes} disabled={!canManage} onChange={(e) => setWatch(w.event, 'cooldownMinutes', e.target.value)} /></td>
                    <td className="ai-agent-quiet">
                      <input type="number" min="0" max="23" className="form-input" aria-label={t('agent.watches.quietFrom')} placeholder={t('agent.watches.from')} value={w.quietFrom ?? ''} disabled={!canManage} onChange={(e) => setWatch(w.event, 'quietFrom', e.target.value)} />
                      <span>–</span>
                      <input type="number" min="0" max="23" className="form-input" aria-label={t('agent.watches.quietTo')} placeholder={t('agent.watches.to')} value={w.quietTo ?? ''} disabled={!canManage} onChange={(e) => setWatch(w.event, 'quietTo', e.target.value)} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <details className="ai-agent-permissions">
            <summary>{t('agent.permissions', { count: permissionGroups(settings.permissions).length })}</summary>
            <p className="ai-agent-permissions-note">{t('agent.permissionsNote')}</p>
            <ul className="ai-agent-permission-list">
              {permissionGroups(settings.permissions).map(group => (
                <li key={group.name}>
                  <span title={group.name}>{group.label}</span>
                  <span className="ai-agent-permission-actions">
                    {group.actions.map(action => <span key={action} className="ai-agent-permission-action">{t(`agent.permissionActions.${action}`, { defaultValue: action })}</span>)}
                  </span>
                </li>
              ))}
            </ul>
          </details>

          {canManage && (
            <div className="ai-agent-actions">
              <button className="btn-submit" data-tour="ai-agent.save" onClick={save} disabled={saving}>{saving ? t('common:state.saving') : t('common:actions.save')}</button>
            </div>
          )}
        </section>
      )}

      <h3 className="ai-agent-heading">{t('agent.tasks.title')}</h3>
      <div className="mv-table-card">
        {tasks.length === 0 && <p className="ai-agent-empty">{t('agent.tasks.empty')}</p>}
        {tasks.map(task => (
          <article key={task.id} className={`ai-agent-task is-${TASK_STATUSES[task.status]}`}>
            <button type="button" className="ai-agent-task-head" aria-expanded={open === task.id} onClick={() => setOpen(open === task.id ? null : task.id)}>
              <span className="ai-agent-task-status">{t(`agent.status.${TASK_STATUSES[task.status]}`)}</span>
              <span className="ai-agent-task-subject">{task.subject}{task.count > 1 && <span className="mv-table-muted">{` ×${task.count}`}</span>}</span>
              {task.proposals.some(p => p.status === 0) && <span className="ai-agent-badge">{t('agent.proposals.waiting')}</span>}
              <span className="mv-table-muted">{formatDateTime(task.createdAt)}</span>
              <Icon name={open === task.id ? 'expand_less' : 'expand_more'} size={18} />
            </button>

            {open === task.id && (
              <div className="ai-agent-task-body">
                <p className="ai-agent-summary">{task.summary || t('agent.tasks.noSummary')}</p>

                {task.proposals.map(p => (
                  <div key={p.id} className={`ai-agent-proposal is-${PROPOSAL_STATUSES[p.status]}`}>
                    <div className="ai-agent-proposal-head">
                      <code>{p.toolName}</code>
                      <span className="ai-agent-task-status">{t(`agent.proposalStatus.${PROPOSAL_STATUSES[p.status]}`)}</span>
                      {p.decidedBy && <span className="mv-table-muted">{`${p.decidedBy} · ${formatDateTime(p.decidedAt)}`}</span>}
                    </div>
                    <p>{p.reason}</p>
                    <pre>{p.arguments}</pre>
                    {p.result && <pre className="ai-agent-result">{p.result}</pre>}
                    {p.status === 0 && (
                      <div className="ai-agent-actions">
                        <button className="btn-cancel" data-tour="ai-agent.reject-proposal" disabled={deciding === p.id} onClick={() => decide(p, false)}>{t('agent.proposals.reject')}</button>
                        <button className="btn-submit" data-tour="ai-agent.apply-proposal" disabled={deciding === p.id} onClick={() => decide(p, true)}>{t('agent.proposals.apply')}</button>
                      </div>
                    )}
                  </div>
                ))}

                {task.steps && (
                  <details>
                    <summary>{t('agent.tasks.steps')}</summary>
                    <ol className="ai-agent-steps">
                      {JSON.parse(task.steps).map((step, i) => (
                        <li key={i} className={step.error ? 'is-error' : ''}><code>{step.tool}</code> <span className="mv-table-muted">{step.arguments}</span></li>
                      ))}
                    </ol>
                  </details>
                )}
              </div>
            )}
          </article>
        ))}
      </div>
    </div>
  )
}

export default AiAgentPage

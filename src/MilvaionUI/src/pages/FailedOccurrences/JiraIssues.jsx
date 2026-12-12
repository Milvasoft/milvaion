import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import { connectorService } from '../../services/connectorService'
import { issueTrackerService, ISSUE_STATE } from '../../services/issueTrackerService'
import './JiraIssues.css'

/** The Jira setting of the project: which connection opens issues where, and how they close. */
export function JiraSettingsModal({ onClose, onSaved }) {
  const { t } = useTranslation('executions')
  const [setting, setSetting] = useState(null)
  const [connections, setConnections] = useState([])
  const [transitions, setTransitions] = useState(null)
  const [sampleIssue, setSampleIssue] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)

  useEffect(() => {
    let alive = true

    Promise.all([issueTrackerService.getSetting(), connectorService.getConnections()])
      .then(([settingResponse, connectionResponse]) => {
        if (!alive) return

        const list = connectionResponse?.data ?? []

        setSetting(settingResponse?.data ?? { issueType: 'Bug' })
        setConnections(list.filter(c => c.connectorKey === 'jira'))
      })
      .catch(e => alive && setError(e.message))

    return () => { alive = false }
  }, [])

  const set = (patch) => setSetting(current => ({ ...current, ...patch }))

  const loadTransitions = async () => {
    setError(null)

    try {
      const response = await issueTrackerService.listTransitions(sampleIssue.trim())

      setTransitions(response?.data ?? [])
    } catch (e) {
      setError(e.message)
    }
  }

  const save = async () => {
    setSaving(true)
    setError(null)

    try {
      const response = await issueTrackerService.saveSetting(setting)

      onSaved?.(response?.data)
      onClose()
    } catch (e) {
      setError(e.message)
    } finally {
      setSaving(false)
    }
  }

  const webhookUrl = setting?.webhookPath ? `${window.location.origin}${setting.webhookPath}` : ''

  return (
    <div className="modal-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget && !saving) onClose() }}>
      <div className="modal-content jira-modal" role="dialog" aria-modal="true" aria-labelledby="jira-modal-title">
        <div className="modal-header">
          <h2 id="jira-modal-title"><Icon name="bug_report" size={22} /> {t('failed.jira.title')}</h2>
          <button type="button" className="modal-close-btn" onClick={onClose} disabled={saving} aria-label={t('common:actions.close')}>
            <Icon name="close" size={20} />
          </button>
        </div>

        <div className="modal-body jira-body">
          {!setting ? (
            error ? <p className="jira-error">{error}</p> : <p className="jira-muted">{t('common:state.loading')}</p>
          ) : (<>
            <p className="jira-muted">{t('failed.jira.intro')}</p>

            <label className="jira-check">
              <input type="checkbox" checked={!!setting.isEnabled} onChange={e => set({ isEnabled: e.target.checked })} />
              {t('failed.jira.enabled')}
            </label>

            <div className="jira-field">
              <label htmlFor="jira-connection"><InfoTip text={t('failed.jira.connectionHint')} />{t('failed.jira.connection')}</label>
              {connections.length === 0 ? (
                <p className="jira-muted">
                  {t('failed.jira.noConnection')} <Link to="/settings/connectors">{t('failed.jira.addConnection')}</Link>
                </p>
              ) : (
                <Select id="jira-connection" value={setting.connectionId ?? ''} onChange={e => set({ connectionId: e.target.value || null })}>
                  <option value="">{t('failed.jira.pickConnection')}</option>
                  {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                </Select>
              )}
            </div>

            <div className="jira-row">
              <div className="jira-field">
                <label htmlFor="jira-project"><InfoTip text={t('failed.jira.projectHint')} />{t('failed.jira.project')}</label>
                <input id="jira-project" className="form-input" value={setting.jiraProject ?? ''} placeholder="OPS" onChange={e => set({ jiraProject: e.target.value.toUpperCase() })} />
              </div>
              <div className="jira-field">
                <label htmlFor="jira-type">{t('failed.jira.issueType')}</label>
                <input id="jira-type" className="form-input" value={setting.issueType ?? ''} placeholder="Bug" onChange={e => set({ issueType: e.target.value })} />
              </div>
            </div>

            <div className="jira-field">
              <label htmlFor="jira-labels"><InfoTip text={t('failed.jira.labelsHint')} />{t('failed.jira.labels')}</label>
              <input id="jira-labels" className="form-input" value={setting.labels ?? ''} placeholder="milvaion" onChange={e => set({ labels: e.target.value })} />
            </div>

            <label className="jira-check">
              <input type="checkbox" checked={!!setting.autoOpen} onChange={e => set({ autoOpen: e.target.checked })} />
              <InfoTip text={t('failed.jira.autoOpenHint')} />
              {t('failed.jira.autoOpen')}
            </label>

            <div className="jira-field">
              <label htmlFor="jira-transition"><InfoTip text={t('failed.jira.closeHint')} />{t('failed.jira.close')}</label>
              <div className="jira-inline">
                {transitions?.length > 0 ? (
                  <Select id="jira-transition" value={setting.closeTransition ?? ''} onChange={e => set({ closeTransition: e.target.value || null })}>
                    <option value="">{t('failed.jira.onlyComment')}</option>
                    {transitions.map(tr => <option key={tr.id} value={tr.id}>{tr.name} ({tr.id})</option>)}
                  </Select>
                ) : (
                  <input id="jira-transition" className="form-input" value={setting.closeTransition ?? ''} placeholder="31" onChange={e => set({ closeTransition: e.target.value })} />
                )}
              </div>
              <div className="jira-inline">
                <input className="form-input" value={sampleIssue} placeholder={t('failed.jira.sampleIssue')} onChange={e => setSampleIssue(e.target.value)} aria-label={t('failed.jira.sampleIssue')} />
                <button type="button" className="btn btn-secondary" onClick={loadTransitions} disabled={!sampleIssue.trim() || !setting.isEnabled}>
                  {t('failed.jira.findTransitions')}
                </button>
              </div>
            </div>

            <div className="jira-field">
              <label htmlFor="jira-secret"><InfoTip text={t('failed.jira.webhookHint')} />{t('failed.jira.webhookSecret')}</label>
              <input id="jira-secret" className="form-input" value={setting.webhookSecretName ?? ''} placeholder="jira-webhook" onChange={e => set({ webhookSecretName: e.target.value })} />
              {setting.webhookSecretName && webhookUrl && (
                <div className="jira-webhook">
                  <span className="jira-muted">{t('failed.jira.webhookUrl')}</span>
                  <code>{webhookUrl}</code>
                </div>
              )}
            </div>

            {error && <p className="jira-error">{error}</p>}
          </>)}
        </div>

        <div className="modal-footer">
          <button type="button" className="btn btn-secondary" onClick={onClose} disabled={saving}>{t('common:actions.cancel')}</button>
          <button type="button" className="btn btn-primary" onClick={save} disabled={saving || !setting}>
            {saving ? t('common:state.saving') : t('common:actions.save')}
          </button>
        </div>
      </div>
    </div>
  )
}

/** A failure's issue as a small link, for the list. */
export function JiraIssueBadge({ issue }) {
  const { t } = useTranslation('executions')

  if (!issue) return null

  if (issue.state === ISSUE_STATE.failed) {
    return <span className="jira-badge jira-badge--failed" title={issue.lastError}><Icon name="error" size={12} /> Jira</span>
  }

  if (!issue.issueKey) return <span className="jira-badge">{t('failed.jira.opening')}</span>

  const closed = issue.state === ISSUE_STATE.closed

  return issue.issueUrl ? (
    <a className={`jira-badge${closed ? ' jira-badge--closed' : ''}`} href={issue.issueUrl} target="_blank" rel="noreferrer" onClick={e => e.stopPropagation()}
      title={closed ? t('failed.jira.closed') : t('failed.jira.openIssue')}>
      <Icon name="bug_report" size={12} /> {issue.issueKey}
    </a>
  ) : (
    <span className={`jira-badge${closed ? ' jira-badge--closed' : ''}`}><Icon name="bug_report" size={12} /> {issue.issueKey}</span>
  )
}

/** The header button of a failure: the issue when there is one, otherwise Open in Jira. */
export function JiraIssueAction({ failedOccurrenceId, enabled }) {
  const { t } = useTranslation('executions')
  const [issue, setIssue] = useState(undefined)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)

  useEffect(() => {
    let alive = true

    issueTrackerService.getIssues([failedOccurrenceId])
      .then(r => alive && setIssue(r?.data?.[0] ?? null))
      .catch(() => alive && setIssue(null))

    return () => { alive = false }
  }, [failedOccurrenceId])

  if (issue === undefined) return null

  if (issue?.issueKey && issue.state !== ISSUE_STATE.failed) {
    return issue.issueUrl ? (
      <a className="dtl-btn dtl-btn--secondary" href={issue.issueUrl} target="_blank" rel="noreferrer" title={issue.state === ISSUE_STATE.closed ? t('failed.jira.closed') : undefined}>
        <Icon name="bug_report" size={17} /> {issue.issueKey}
      </a>
    ) : (
      <span className="dtl-btn dtl-btn--secondary"><Icon name="bug_report" size={17} /> {issue.issueKey}</span>
    )
  }

  if (!enabled) return null

  const open = async () => {
    setBusy(true)
    setError(null)

    try {
      const response = await issueTrackerService.open(failedOccurrenceId)

      setIssue(response?.data ?? null)
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <button type="button" className="dtl-btn dtl-btn--secondary" onClick={open} disabled={busy} title={error ?? issue?.lastError ?? undefined}>
      <Icon name={error || issue?.state === ISSUE_STATE.failed ? 'error' : 'bug_report'} size={17} />
      {busy ? t('failed.jira.opening') : (error || issue?.state === ISSUE_STATE.failed) ? t('failed.jira.retry') : t('failed.jira.openInJira')}
    </button>
  )
}

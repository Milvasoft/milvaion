import { useEffect, useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import Select from '../../components/Select'
import { SkeletonCard } from '../../components/Skeleton'
import { connectorService } from '../../services/connectorService'
import { issueTrackerService } from '../../services/issueTrackerService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import { SettingsActions } from './SettingsHubParts'
import './Settings.css'
import '../FailedOccurrences/JiraIssues.css'

/**
 * Jira issues of failed executions, switched on and off per project. Switched off, nothing goes to Jira and the
 * fields stay as they were, so switching on again needs no new setup.
 */
function JiraSettings() {
  const { t } = useTranslation('executions')
  const canEdit = userCan('ConnectorManagement.Update')

  const [saved, setSaved] = useState(null)
  const [form, setForm] = useState(null)
  const [connections, setConnections] = useState([])
  const [transitions, setTransitions] = useState(null)
  const [sampleIssue, setSampleIssue] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)
  const [result, setResult] = useState(null)

  useEffect(() => {
    let alive = true

    Promise.all([issueTrackerService.getSetting(), connectorService.getConnections().catch(() => null)])
      .then(([settingResponse, connectionResponse]) => {
        if (!alive) return

        const setting = settingResponse?.data ?? { issueType: 'Bug' }

        setSaved(setting)
        setForm(setting)
        setConnections((connectionResponse?.data ?? []).filter(c => c.connectorKey === 'jira'))
      })
      .catch(e => alive && setError(getApiErrorMessage(e, t('failed.jira.loadFailed'))))

    return () => { alive = false }
  }, [t])

  const dirty = useMemo(() => JSON.stringify(form) !== JSON.stringify(saved), [form, saved])

  const set = (patch) => {
    setForm(current => ({ ...current, ...patch }))
    setResult(null)
  }

  const loadTransitions = async () => {
    setError(null)

    try {
      const response = await issueTrackerService.listTransitions(sampleIssue.trim())

      setTransitions(response?.data ?? [])
    } catch (e) {
      setError(getApiErrorMessage(e, t('failed.jira.saveFailed')))
    }
  }

  const save = async (e) => {
    e?.preventDefault()
    setSaving(true)
    setError(null)
    setResult(null)

    try {
      const response = await issueTrackerService.saveSetting(form)
      const next = response?.data ?? form

      setSaved(next)
      setForm(next)
      reportToTour('jira settings saved')
      setResult(next.isEnabled ? t('failed.jira.savedOn') : t('failed.jira.savedOff'))
    } catch (err) {
      setError(getApiErrorMessage(err, t('failed.jira.saveFailed')))
    } finally {
      setSaving(false)
    }
  }

  if (!form) {
    return error
      ? <div className="settings-result settings-result--error" role="alert"><Icon name="error" size={18} /><span>{error}</span></div>
      : <SkeletonCard lines={5} />
  }

  const busy = saving || !canEdit
  const webhookUrl = form.webhookPath ? `${window.location.origin}${form.webhookPath}` : ''

  return (
    <form id="jira-settings-form" data-tour-scope="jira.form" className="settings-hub-cards" onSubmit={save}>
      {canEdit && (
        <SettingsActions>
          <button type="button" className="ds-btn-secondary" onClick={() => { setForm(saved); setError(null); setResult(null) }} disabled={!dirty || saving}>
            {t('common:actions.cancel')}
          </button>
          <button type="submit" form="jira-settings-form" data-tour="jira.save" className="ds-btn-primary" disabled={!dirty || saving}>
            {saving ? <><Icon name="progress_activity" size={18} className="settings-spin" /> {t('common:state.saving')}</> : t('common:actions.saveChanges')}
          </button>
        </SettingsActions>
      )}

      <section className="settings-hub-card">
        <div className="jira-switch-head">
          <div className="settings-hub-card-head">
            <h3>{t('failed.jira.enabled')}</h3>
            <p>{t('failed.jira.intro')}</p>
          </div>
          <label className="settings-switch" data-tour="jira.enable" title={form.isEnabled ? t('common:values.on') : t('common:values.off')}>
            <input type="checkbox" role="switch" checked={!!form.isEnabled} onChange={e => set({ isEnabled: e.target.checked })} disabled={busy}
              aria-label={t('failed.jira.enabled')} />
            <span className="settings-switch-track" />
          </label>
        </div>
      </section>

      {form.isEnabled && (<>
        <section className="settings-hub-card">
          <div className="settings-hub-card-head">
            <h3>{t('failed.jira.whereTitle')}</h3>
          </div>

          <div className="jira-body">
            <div className="jira-field">
              <label htmlFor="jira-connection"><InfoTip text={t('failed.jira.connectionHint')} />{t('failed.jira.connection')}</label>
              {connections.length === 0 ? (
                <p className="jira-muted">
                  {t('failed.jira.noConnection')} <Link to="/settings/connectors">{t('failed.jira.addConnection')}</Link>
                </p>
              ) : (
                <Select id="jira-connection" value={form.connectionId ?? ''} disabled={busy} onChange={e => set({ connectionId: e.target.value || null })}>
                  <option value="">{t('failed.jira.pickConnection')}</option>
                  {connections.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                </Select>
              )}
            </div>

            <div className="jira-row">
              <div className="jira-field">
                <label htmlFor="jira-project"><InfoTip text={t('failed.jira.projectHint')} />{t('failed.jira.project')}</label>
                <input id="jira-project" className="form-input" value={form.jiraProject ?? ''} placeholder="OPS" disabled={busy}
                  onChange={e => set({ jiraProject: e.target.value.toUpperCase() })} />
              </div>
              <div className="jira-field">
                <label htmlFor="jira-type">{t('failed.jira.issueType')}</label>
                <input id="jira-type" className="form-input" value={form.issueType ?? ''} placeholder="Bug" disabled={busy}
                  onChange={e => set({ issueType: e.target.value })} />
              </div>
            </div>

            <div className="jira-field">
              <label htmlFor="jira-labels"><InfoTip text={t('failed.jira.labelsHint')} />{t('failed.jira.labels')}</label>
              <input id="jira-labels" className="form-input" value={form.labels ?? ''} placeholder="fulow" disabled={busy}
                onChange={e => set({ labels: e.target.value })} />
            </div>

            <label className="jira-check mv-switch">
              <input type="checkbox" checked={!!form.autoOpen} disabled={busy} onChange={e => set({ autoOpen: e.target.checked })} />
              <InfoTip text={t('failed.jira.autoOpenHint')} />
              {t('failed.jira.autoOpen')}
            </label>
          </div>
        </section>

        <section className="settings-hub-card">
          <div className="settings-hub-card-head">
            <h3>{t('failed.jira.closingTitle')}</h3>
          </div>

          <div className="jira-body">
            <div className="jira-field">
              <label htmlFor="jira-transition"><InfoTip text={t('failed.jira.closeHint')} />{t('failed.jira.close')}</label>
              <div className="jira-inline">
                {transitions?.length > 0 ? (
                  <Select id="jira-transition" value={form.closeTransition ?? ''} disabled={busy} onChange={e => set({ closeTransition: e.target.value || null })}>
                    <option value="">{t('failed.jira.onlyComment')}</option>
                    {transitions.map(tr => <option key={tr.id} value={tr.id}>{tr.name} ({tr.id})</option>)}
                  </Select>
                ) : (
                  <input id="jira-transition" className="form-input" value={form.closeTransition ?? ''} placeholder="31" disabled={busy}
                    onChange={e => set({ closeTransition: e.target.value })} />
                )}
              </div>
              <div className="jira-inline">
                <input className="form-input" value={sampleIssue} placeholder={t('failed.jira.sampleIssue')} aria-label={t('failed.jira.sampleIssue')}
                  onChange={e => setSampleIssue(e.target.value)} />
                <button type="button" className="ds-btn-secondary" data-tour="jira.find-transitions" onClick={loadTransitions} disabled={!sampleIssue.trim() || !saved?.isEnabled}
                  title={!saved?.isEnabled ? t('failed.jira.saveFirst') : undefined}>
                  {t('failed.jira.findTransitions')}
                </button>
              </div>
            </div>

            <div className="jira-field">
              <label htmlFor="jira-secret"><InfoTip text={t('failed.jira.webhookHint')} />{t('failed.jira.webhookSecret')}</label>
              <input id="jira-secret" className="form-input" value={form.webhookSecretName ?? ''} placeholder="jira-webhook" disabled={busy}
                onChange={e => set({ webhookSecretName: e.target.value })} />
              {form.webhookSecretName && webhookUrl && (
                <div className="jira-webhook">
                  <span className="jira-muted">{t('failed.jira.webhookUrl')}</span>
                  <code>{webhookUrl}</code>
                </div>
              )}
            </div>
          </div>
        </section>
      </>)}

      {!canEdit && <p className="settings-hint">{t('failed.jira.readOnly')}</p>}

      {error && (
        <div className="settings-result settings-result--error" role="alert">
          <Icon name="error" size={18} />
          <span>{error}</span>
        </div>
      )}

      {result && !error && (
        <div className="settings-result settings-result--success" role="status">
          <Icon name="check_circle" size={18} />
          <span>{result}</span>
        </div>
      )}
    </form>
  )
}

export default JiraSettings

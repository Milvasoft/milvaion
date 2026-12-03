import { useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import Icon from '../../components/Icon'
import { SkeletonCard } from '../../components/Skeleton'
import settingsService from '../../services/settingsService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { userCan } from '../../utils/permissions'
import { SettingsActions } from './SettingsHubParts'
import { settingsPath } from './settingsSections'
import './Settings.css'

/**
 * Turn a PascalCase alert type name into readable words, e.g.
 * "JobExecutionFailed" -> "Job Execution Failed".
 */
function humanize(name) {
  if (!name) return ''
  return name
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/([A-Z]+)([A-Z][a-z])/g, '$1 $2')
}

const sameRules = (a, b) => JSON.stringify(a) === JSON.stringify(b)

/**
 * Per alert: on or off, and the channels it is sent to. The channels themselves - where an
 * alert can go - are set up under Notification channels and in the configuration file; this
 * page only picks among them.
 */
function AlertRuleSettings() {
  const canEdit = userCan('SystemAdministration.Update')
  const canSeeChannels = userCan('NotificationChannelManagement.List')

  const [savedRules, setSavedRules] = useState([])
  const [rules, setRules] = useState([])
  const [channels, setChannels] = useState([])
  const [availableChannels, setAvailableChannels] = useState([])

  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)
  const [result, setResult] = useState(null)

  useEffect(() => {
    let cancelled = false

    settingsService.getSettings()
      .then(data => {
        if (cancelled) return
        setSavedRules(data?.notifications || [])
        setRules(data?.notifications || [])
        setChannels(data?.channels || [])
        setAvailableChannels(data?.availableChannels || [])
      })
      .catch(err => { if (!cancelled) setError(getApiErrorMessage(err, 'Failed to load the alert rules')) })
      .finally(() => { if (!cancelled) setLoading(false) })

    return () => { cancelled = true }
  }, [])

  // Which channels are configured and on - used to flag routes that will not deliver.
  const channelEnabled = useMemo(() => {
    const map = {}
    for (const c of channels) map[c.name] = c.enabled
    return map
  }, [channels])

  const dirty = !sameRules(rules, savedRules)
  const busy = loading || saving
  const locked = busy || !canEdit

  function update(next) {
    setRules(next)
    setResult(null)
  }

  function toggleEnabled(alertType) {
    update(rules.map(n => n.alertType === alertType ? { ...n, enabled: !n.enabled } : n))
  }

  function toggleChannel(alertType, channel) {
    update(rules.map(n => {
      if (n.alertType !== alertType) return n
      const has = n.channels.includes(channel)
      return { ...n, channels: has ? n.channels.filter(c => c !== channel) : [...n.channels, channel] }
    }))
  }

  function handleCancel() {
    setRules(savedRules)
    setError(null)
    setResult(null)
  }

  async function handleSubmit(e) {
    e?.preventDefault()
    setSaving(true)
    setError(null)
    setResult(null)

    try {
      // Only the notification section is sent; the branding stays as it is.
      await settingsService.updateSettings({
        notifications: {
          rules: rules.map(n => ({ alertType: n.alertType, enabled: n.enabled, channels: n.channels })),
        },
      })
      setSavedRules(rules)
      setResult('Saved. Changes apply at runtime, across all instances.')
    } catch (err) {
      setError(getApiErrorMessage(err, 'Failed to save the alert rules'))
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <SkeletonCard lines={8} />

  return (
    <form id="alert-rules-form" className="settings-hub-cards" onSubmit={handleSubmit}>
      {canEdit && (
        <SettingsActions>
          <button type="button" className="ds-btn-secondary" onClick={handleCancel} disabled={!dirty || busy}>Cancel</button>
          <button type="submit" form="alert-rules-form" className="ds-btn-primary" disabled={!dirty || busy}>
            {saving ? <><Icon name="progress_activity" size={18} className="settings-spin" /> Saving...</> : 'Save changes'}
          </button>
        </SettingsActions>
      )}

      <section className="settings-hub-card">
        <div className="settings-hub-card-head alert-rules-channels-head">
          <div>
            <h3>Channels</h3>
            <p>The destinations an alert can be sent to.</p>
          </div>
          {canSeeChannels && (
            <Link to={settingsPath('notification-channels')} className="alert-rules-link">
              Manage channels <Icon name="arrow_forward" size={16} />
            </Link>
          )}
        </div>

        <div className="settings-hub-cards">
          <div className="settings-channels" role="list" aria-label="Channel status">
            {channels.map(ch => (
              <span key={ch.name} role="listitem" className={'settings-channel ' + (ch.enabled ? 'is-on' : 'is-off')}
                title={ch.enabled ? (ch.sendOnlyInProduction ? 'On (production only)' : 'On') : 'Not configured'}>
                <span className="settings-channel-dot" />
                {ch.name}
              </span>
            ))}
          </div>
          <p className="settings-hint">
            Channels come from Notification channels and the configuration file. Dashboard notifications are always on.
            A rule that picks a channel that is off delivers nothing there until the channel is turned on.
          </p>
        </div>
      </section>

      <section className="settings-hub-card">
        <div className="settings-hub-card-head">
          <h3>Rules</h3>
          <p>Turn each alert on or off, and pick the channels it goes to.</p>
        </div>

        <div className="settings-notif-list">
          {rules.map(n => (
            <div key={n.alertType} className={'settings-notif' + (n.enabled ? '' : ' is-disabled')}>
              <div className="settings-notif-main">
                <label className="settings-switch" title={n.enabled ? 'On' : 'Off'}>
                  <input type="checkbox" checked={n.enabled} onChange={() => toggleEnabled(n.alertType)} disabled={locked}
                    aria-label={humanize(n.alertTypeName)} />
                  <span className="settings-switch-track" />
                </label>
                <span className="settings-notif-name">{humanize(n.alertTypeName)}</span>
              </div>

              <div className="settings-chip-row">
                {availableChannels.map(c => {
                  const active = n.channels.includes(c)
                  const off = channelEnabled[c] === false
                  return (
                    <button key={c} type="button"
                      className={'settings-chip' + (active ? ' is-active' : '') + (off ? ' is-muted' : '')}
                      onClick={() => toggleChannel(n.alertType, c)}
                      disabled={!n.enabled || locked}
                      aria-pressed={active}
                      title={off ? `${c} is not on` : c}>
                      {active && <Icon name="check" size={14} />}
                      {c}
                    </button>
                  )
                })}
              </div>
            </div>
          ))}
        </div>
      </section>

      {!canEdit && (
        <p className="settings-hint">You can see the rules but not change them: that needs the SystemAdministration.Update permission.</p>
      )}

      {error && (
        <div className="settings-result settings-result--error">
          <Icon name="error" size={18} />
          <span>{error}</span>
        </div>
      )}

      {result && !error && (
        <div className="settings-result settings-result--success">
          <Icon name="check_circle" size={18} />
          <span>{result}</span>
        </div>
      )}
    </form>
  )
}

export default AlertRuleSettings

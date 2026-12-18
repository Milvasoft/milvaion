import { useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import Icon from '../../components/Icon'
import { SkeletonCard } from '../../components/Skeleton'
import settingsService from '../../services/settingsService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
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
  const { t } = useTranslation('settings')
  const alertName = (name) => t(`alertTypes.${name}`, { defaultValue: humanize(name) })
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
      .catch(err => { if (!cancelled) setError(getApiErrorMessage(err, translate('settings:alertRules.loadFailed'))) })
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
      reportToTour('alert rules saved')
      setResult(t('alertRules.saved'))
    } catch (err) {
      setError(getApiErrorMessage(err, t('alertRules.saveFailed')))
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <SkeletonCard lines={8} />

  return (
    <form id="alert-rules-form" data-tour-scope="alert-rules.form" className="settings-hub-cards" onSubmit={handleSubmit}>
      {canEdit && (
        <SettingsActions>
          <button type="button" className="ds-btn-secondary" onClick={handleCancel} disabled={!dirty || busy}>{t('common:actions.cancel')}</button>
          <button type="submit" form="alert-rules-form" data-tour="alert-rules.save" className="ds-btn-primary" disabled={!dirty || busy}>
            {saving ? <><Icon name="progress_activity" size={18} className="settings-spin" /> {t('common:state.saving')}</> : t('common:actions.saveChanges')}
          </button>
        </SettingsActions>
      )}

      <section className="settings-hub-card">
        <div className="settings-hub-card-head alert-rules-channels-head">
          <div>
            <h3>{t('alertRules.channels.title')}</h3>
            <p>{t('alertRules.channels.subtitle')}</p>
          </div>
          {canSeeChannels && (
            <Link to={settingsPath('notification-channels')} className="alert-rules-link">
              {t('alertRules.channels.manage')} <Icon name="arrow_forward" size={16} />
            </Link>
          )}
        </div>

        <div className="settings-hub-cards">
          <div className="settings-channels" role="list" aria-label={t('alertRules.channels.statusLabel')}>
            {channels.map(ch => (
              <span key={ch.name} role="listitem" className={'settings-channel ' + (ch.enabled ? 'is-on' : 'is-off')}
                title={ch.enabled ? (ch.sendOnlyInProduction ? t('alertRules.channels.onProductionOnly') : t('common:values.on')) : t('alertRules.channels.notConfigured')}>
                <span className="settings-channel-dot" />
                {ch.name}
              </span>
            ))}
          </div>
          <p className="settings-hint">
            {t('alertRules.channels.hint')}
          </p>
        </div>
      </section>

      <section className="settings-hub-card">
        <div className="settings-hub-card-head">
          <h3>{t('alertRules.rules.title')}</h3>
          <p>{t('alertRules.rules.subtitle')}</p>
        </div>

        <div className="settings-notif-list">
          {rules.map(n => (
            <div key={n.alertType} className={'settings-notif' + (n.enabled ? '' : ' is-disabled')}>
              <div className="settings-notif-main">
                <label className="settings-switch" title={n.enabled ? t('common:values.on') : t('common:values.off')}>
                  <input type="checkbox" checked={n.enabled} onChange={() => toggleEnabled(n.alertType)} disabled={locked}
                    aria-label={alertName(n.alertTypeName)} />
                  <span className="settings-switch-track" />
                </label>
                <span className="settings-notif-name">{alertName(n.alertTypeName)}</span>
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
                      aria-label={`${alertName(n.alertTypeName)}: ${c}`}
                      title={off ? t('alertRules.rules.channelOff', { channel: c }) : c}>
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
        <p className="settings-hint">{t('alertRules.readOnly')}</p>
      )}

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

export default AlertRuleSettings

import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { t as translate } from '../../i18n'
import Icon from '../../components/Icon'
import { SkeletonCard } from '../../components/Skeleton'
import settingsService from '../../services/settingsService'
import { useBranding } from '../../contexts/BrandingContext'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { userCan } from '../../utils/permissions'
import { SettingsActions } from './SettingsHubParts'
import './Settings.css'

const EMPTY = { title: '', subtitle: '' }

/**
 * The product name in the tab, the sidebar and on the login page. The logo and favicon are
 * static files and set from configuration, so only the text is here.
 */
function BrandingSettings() {
  const { t } = useTranslation('settings')
  const { refresh: refreshBranding } = useBranding()
  const canEdit = userCan('SystemAdministration.Update')

  const [saved, setSaved] = useState(EMPTY)
  const [form, setForm] = useState(EMPTY)
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState(null)
  const [result, setResult] = useState(null)

  useEffect(() => {
    let cancelled = false

    settingsService.getSettings()
      .then(data => {
        if (cancelled) return
        const branding = { title: data?.branding?.title || '', subtitle: data?.branding?.subtitle || '' }
        setSaved(branding)
        setForm(branding)
      })
      .catch(err => { if (!cancelled) setError(getApiErrorMessage(err, translate('settings:branding.loadFailed'))) })
      .finally(() => { if (!cancelled) setLoading(false) })

    return () => { cancelled = true }
  }, [])

  const dirty = form.title !== saved.title || form.subtitle !== saved.subtitle
  const busy = loading || saving

  const setField = (field, value) => {
    setForm(prev => ({ ...prev, [field]: value }))
    setResult(null)
  }

  const handleCancel = () => {
    setForm(saved)
    setError(null)
    setResult(null)
  }

  async function handleSubmit(e) {
    e?.preventDefault()
    setSaving(true)
    setError(null)
    setResult(null)

    try {
      const branding = { title: form.title.trim(), subtitle: form.subtitle.trim() }

      // Only the branding section is sent; the alert rules stay as they are.
      await settingsService.updateSettings({ branding })
      await refreshBranding()
      setSaved(branding)
      setForm(branding)
      reportToTour('branding saved')
      setResult(t('branding.saved'))
    } catch (err) {
      setError(getApiErrorMessage(err, t('branding.saveFailed')))
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <SkeletonCard lines={4} />

  return (
    <form id="branding-form" data-tour-scope="branding.form" className="settings-hub-cards" onSubmit={handleSubmit}>
      {canEdit && (
        <SettingsActions>
          <button type="button" className="ds-btn-secondary" onClick={handleCancel} disabled={!dirty || busy}>{t('common:actions.cancel')}</button>
          <button type="submit" form="branding-form" data-tour="branding.save" className="ds-btn-primary" disabled={!dirty || busy}>
            {saving ? <><Icon name="progress_activity" size={18} className="settings-spin" /> {t('common:state.saving')}</> : t('common:actions.saveChanges')}
          </button>
        </SettingsActions>
      )}

      <section className="settings-hub-card">
        <div className="settings-hub-card-head">
          <h3>{t('branding.name.title')}</h3>
          <p>{t('branding.name.subtitle')}</p>
        </div>

        <div className="settings-hub-grid">
          <div className="settings-field">
            <label htmlFor="brandingTitle">{t('branding.fields.title')}</label>
            <input id="brandingTitle" type="text" value={form.title} maxLength={100} placeholder="Fulow"
              onChange={(e) => setField('title', e.target.value)} disabled={busy || !canEdit} />
          </div>

          <div className="settings-field">
            <label htmlFor="brandingSubtitle">{t('branding.fields.subtitle')}</label>
            <input id="brandingSubtitle" type="text" value={form.subtitle} maxLength={200} placeholder="Job Scheduler & Workflow Engine"
              onChange={(e) => setField('subtitle', e.target.value)} disabled={busy || !canEdit} />
          </div>
        </div>
      </section>

      <section className="settings-hub-card">
        <div className="settings-hub-card-head">
          <h3>{t('branding.preview.title')}</h3>
          <p>{t('branding.preview.subtitle')}</p>
        </div>

        <div className="branding-preview">
          <img src={`${import.meta.env.BASE_URL}logo.png`} alt="" className="branding-preview-logo" />
          <div className="branding-preview-text">
            <strong>{form.title.trim() || 'Fulow'}</strong>
            <span>{form.subtitle.trim() || 'Job Scheduler & Workflow Engine'}</span>
          </div>
        </div>
      </section>

      {!canEdit && (
        <p className="settings-hint">{t('branding.readOnly')}</p>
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

export default BrandingSettings

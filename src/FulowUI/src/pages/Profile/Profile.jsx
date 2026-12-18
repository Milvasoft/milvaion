import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import LanguagePicker from '../../components/LanguagePicker'
import accountService from '../../services/accountService'
import authService from '../../services/authService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import TwoFactorCard from './TwoFactorCard'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { useTheme, THEME_PREFERENCES } from '../../contexts/ThemeContext'
import useWorkflowViewMode from '../../hooks/useWorkflowViewMode'
import { WORKFLOW_VIEW_MODES } from '../../utils/workflowViewMode'
import './Profile.css'
import { SkeletonCard } from '../../components/Skeleton'

// Maps the ExternalProvider enum (number or name, depending on serialization) to a label and whether the
// account is externally managed. Unknown/undefined is treated as Local.
function providerMeta(p) {
  const map = {
    0: 'local', Local: 'local',
    1: 'oidc', Oidc: 'oidc',
    2: 'ldap', Ldap: 'ldap'
  }
  const kind = map[p] ?? 'local'
  return { kind, external: kind !== 'local' }
}

const THEME_OPTIONS = [
  { value: THEME_PREFERENCES.LIGHT, icon: 'light_mode' },
  { value: THEME_PREFERENCES.DARK, icon: 'dark_mode' },
  { value: THEME_PREFERENCES.SYSTEM, icon: 'computer' },
]

const WORKFLOW_VIEW_OPTIONS = [
  { value: WORKFLOW_VIEW_MODES.WORKSPACE, icon: 'dashboard_customize' },
  { value: WORKFLOW_VIEW_MODES.CLASSIC, icon: 'view_list' },
]

function Profile() {
  const { t } = useTranslation('profile')
  const { preference: themePreference, setPreference: setThemePreference } = useTheme()
  const [workflowViewMode, setWorkflowViewMode] = useWorkflowViewMode()
  const [profile, setProfile] = useState(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState(null)

  const [passwordData, setPasswordData] = useState({ oldPassword: '', newPassword: '', confirmPassword: '' })
  const [passwordLoading, setPasswordLoading] = useState(false)
  const [passwordError, setPasswordError] = useState('')

  const { modalProps, showSuccess } = useModal()

  const currentUser = authService.getCurrentUser()

  const loadProfile = useCallback(async () => {
    try {
      setLoading(true)
      setError(null)
      const response = await accountService.getDetail(currentUser?.id)
      const data = response?.data || response
      setProfile(data)
    } catch (err) {
      setError(getApiErrorMessage(err, t('loadFailed')))
      console.error(err)
    } finally {
      setLoading(false)
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps -- t only changes with the language, which remounts the page
  }, [currentUser?.id])

  useEffect(() => {
    loadProfile()
  }, [loadProfile])

  const handlePasswordChange = async () => {
    if (!passwordData.oldPassword.trim()) { setPasswordError(t('password.currentRequired')); return }
    if (!passwordData.newPassword.trim()) { setPasswordError(t('password.newRequired')); return }
    if (passwordData.newPassword !== passwordData.confirmPassword) { setPasswordError(t('password.mismatch')); return }

    setPasswordLoading(true)
    setPasswordError('')

    try {
      const response = await accountService.changePassword(
        profile?.userName || currentUser?.username,
        passwordData.oldPassword,
        passwordData.newPassword
      )

      if (response?.isSuccess === false) {
        setPasswordError(response.messages?.[0]?.message || t('password.failed'))
        setPasswordLoading(false)
        return
      }

      reportToTour('password changed')
      setPasswordData({ oldPassword: '', newPassword: '', confirmPassword: '' })
      await showSuccess(t('password.changed'))
    } catch (err) {
      setPasswordError(err.response?.data?.messages?.[0]?.message || t('password.failed'))
      console.error(err)
    } finally {
      setPasswordLoading(false)
    }
  }

  if (loading) {
    return (
      <div className="page profile-page">
        <div className="page-header">
          <h1><Icon name="person" size={24} /> {t('title')}</h1>
        </div>
        <SkeletonCard lines={3} />
        <div className="profile-cols">
          <SkeletonCard lines={5} />
          <SkeletonCard lines={4} />
        </div>
      </div>
    )
  }

  if (error) {
    return (
      <div className="page profile-page">
        <div className="profile-error" role="alert">
          <Icon name="error" size={18} />
          <span>{error}</span>
        </div>
      </div>
    )
  }

  const getInitials = (p) => {
    if (!p) return '?'
    const n = (p.name?.trim()?.[0] || '').toUpperCase()
    const s = (p.surname?.trim()?.[0] || '').toUpperCase()
    return n + s || p.userName?.[0]?.toUpperCase() || '?'
  }

  const displayName = [profile?.name, profile?.surname].filter(Boolean).join(' ') || profile?.userName || '—'
  const { kind: providerKind, external: isExternal } = providerMeta(profile?.provider)
  const providerLabel = t(`providers.${providerKind}`)

  const passwordMismatch = passwordData.confirmPassword && passwordData.newPassword !== passwordData.confirmPassword

  return (
    <div className="page profile-page">
      <Modal {...modalProps} />

      <div className="page-header">
        <div className="page-title page-title--stacked">
          <h1>
            <Icon name="person" size={24} />
            {t('title')}
          </h1>
          <p className="page-subtitle">{t('subtitle')}</p>
        </div>
      </div>

      {/* Identity */}
      <section className="profile-hero-card" aria-label={t('account')}>
        <div className="profile-avatar" aria-hidden="true">
          <span className="avatar-initials">{getInitials(profile)}</span>
        </div>
        <div className="profile-hero-info">
          <div className="profile-hero-name">{displayName}</div>
          <div className="profile-hero-meta">
            <span>@{profile?.userName}</span>
            {profile?.email && <span>{profile.email}</span>}
            <span className="profile-provider-chip">
              <Icon name={isExternal ? 'key' : 'person'} size={13} />
              {providerLabel}
            </span>
          </div>
          {profile?.roles?.length > 0 && (
            <div className="roles-badges">
              {profile.roles.map(role => (
                <span key={role.id} className="role-badge">
                  <Icon name="shield" size={12} />
                  {role.name}
                </span>
              ))}
            </div>
          )}
        </div>
      </section>

      <div className="profile-cols">
        <div className="profile-col">
          {/* Account */}
          <section className="profile-card">
            <div className="profile-card-h">
              <Icon name="badge" size={18} />
              <h2>{t('account')}</h2>
            </div>
            <div className="profile-card-b">
              <dl className="info-list">
                <div className="info-item">
                  <dt className="info-label">{t('username')}</dt>
                  <dd className="info-value">{profile?.userName || '—'}</dd>
                </div>
                <div className="info-item">
                  <dt className="info-label">{t('email')}</dt>
                  <dd className="info-value">{profile?.email || '—'}</dd>
                </div>
                <div className="info-item">
                  <dt className="info-label">{t('name')}</dt>
                  <dd className="info-value">{profile?.name || '—'}</dd>
                </div>
                <div className="info-item">
                  <dt className="info-label">{t('surname')}</dt>
                  <dd className="info-value">{profile?.surname || '—'}</dd>
                </div>
                <div className="info-item">
                  <dt className="info-label">{t('managedBy')}</dt>
                  <dd className="info-value">{providerLabel}</dd>
                </div>
              </dl>
            </div>
          </section>

          {/* Security */}
          <section className="profile-card">
            <div className="profile-card-h">
              <Icon name="lock" size={18} />
              <h2>{t('password.title')}</h2>
            </div>
            <div className="profile-card-b">
              {isExternal ? (
                <div className="profile-note">
                  <Icon name="info" size={16} />
                  <span>{t('password.external', { provider: providerLabel })}</span>
                </div>
              ) : (
                <form
                  className="profile-password-form"
                  data-tour-scope="profile.password"
                  onSubmit={(e) => { e.preventDefault(); handlePasswordChange() }}
                >
                  {passwordError && (
                    <div className="form-error" role="alert">
                      <Icon name="error" size={16} />
                      <span>{passwordError}</span>
                    </div>
                  )}

                  <div className="form-group">
                    <label htmlFor="oldPassword">{t('password.current')}</label>
                    <input
                      id="oldPassword"
                      type="password"
                      autoComplete="current-password"
                      value={passwordData.oldPassword}
                      onChange={(e) => setPasswordData(prev => ({ ...prev, oldPassword: e.target.value }))}
                      placeholder={t('password.currentPlaceholder')}
                      className="form-input"
                    />
                  </div>

                  <div className="profile-password-pair">
                    <div className="form-group">
                      <label htmlFor="newPassword">{t('password.new')}</label>
                      <input
                        id="newPassword"
                        type="password"
                        autoComplete="new-password"
                        value={passwordData.newPassword}
                        onChange={(e) => setPasswordData(prev => ({ ...prev, newPassword: e.target.value }))}
                        placeholder={t('password.newPlaceholder')}
                        className="form-input"
                      />
                    </div>

                    <div className="form-group">
                      <label htmlFor="confirmNewPassword">{t('password.confirm')}</label>
                      <input
                        id="confirmNewPassword"
                        type="password"
                        autoComplete="new-password"
                        value={passwordData.confirmPassword}
                        onChange={(e) => setPasswordData(prev => ({ ...prev, confirmPassword: e.target.value }))}
                        placeholder={t('password.confirmPlaceholder')}
                        className={`form-input${passwordMismatch ? ' input-error' : ''}`}
                      />
                      {passwordMismatch && (
                        <span className="field-error">{t('password.mismatch')}</span>
                      )}
                    </div>
                  </div>

                  <div className="profile-form-actions">
                    <button type="submit" className="btn btn-primary" data-tour="profile.change-password" disabled={passwordLoading}>
                      <Icon name="lock_reset" size={18} />
                      {passwordLoading ? t('password.changing') : t('password.change')}
                    </button>
                  </div>
                </form>
              )}
            </div>
          </section>

          {/* The provider of an external account asks for the second step itself. */}
          {!isExternal && <TwoFactorCard />}
        </div>

        <div className="profile-col">
          {/* Preferences */}
          <section className="profile-card">
            <div className="profile-card-h">
              <Icon name="tune" size={18} />
              <h2>{t('preferences')}</h2>
            </div>
            <div className="profile-card-b profile-prefs">
              <div className="profile-pref">
                <div className="profile-pref-head">
                  <h3 id="profile-theme-label">{t('theme.label')}</h3>
                  <p className="profile-pref-hint">{t('theme.hint')}</p>
                </div>
                <div className="profile-seg" role="radiogroup" aria-labelledby="profile-theme-label" data-tour="profile.theme">
                  {THEME_OPTIONS.map(option => (
                    <button
                      key={option.value}
                      type="button"
                      role="radio"
                      aria-checked={themePreference === option.value}
                      aria-label={t(`theme.${option.value}`)}
                      className={`profile-seg-btn${themePreference === option.value ? ' is-on' : ''}`}
                      onClick={(e) => setThemePreference(option.value, e)}
                    >
                      <Icon name={option.icon} size={16} />
                      <span>{t(`theme.${option.value}`)}</span>
                    </button>
                  ))}
                </div>
              </div>

              <div className="profile-pref">
                <div className="profile-pref-head">
                  <h3 id="profile-workflow-view-label">{t('workflowView.label')}</h3>
                  <p className="profile-pref-hint">{t('workflowView.hint')}</p>
                </div>
                <div className="profile-seg" role="radiogroup" aria-labelledby="profile-workflow-view-label" data-tour="profile.workflow-view">
                  {WORKFLOW_VIEW_OPTIONS.map(option => (
                    <button
                      key={option.value}
                      type="button"
                      role="radio"
                      aria-checked={workflowViewMode === option.value}
                      className={`profile-seg-btn${workflowViewMode === option.value ? ' is-on' : ''}`}
                      onClick={() => setWorkflowViewMode(option.value)}
                    >
                      <Icon name={option.icon} size={16} />
                      <span>{t(`workflowView.${option.value}`)}</span>
                    </button>
                  ))}
                </div>
              </div>

              <div className="profile-pref" data-tour="profile.language">
                <div className="profile-pref-head">
                  <h3>{t('language')}</h3>
                  <p className="profile-pref-hint">{t('languageHint')}</p>
                </div>
                <LanguagePicker variant="list" className="profile-language-list" />
              </div>
            </div>
          </section>
        </div>
      </div>
    </div>
  )
}

export default Profile

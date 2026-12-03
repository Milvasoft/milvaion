import { useState, useEffect, useCallback } from 'react'
import { useTranslation } from 'react-i18next'
import LanguagePicker from '../../components/LanguagePicker'
import accountService from '../../services/accountService'
import authService from '../../services/authService'
import Icon from '../../components/Icon'
import Modal from '../../components/Modal'
import { useModal } from '../../hooks/useModal'
import { getApiErrorMessage } from '../../utils/errorUtils'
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

function Profile() {
  const { t } = useTranslation('profile')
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
          <h1><Icon name="person" size={28} /> {t('title')}</h1>
        </div>
        <SkeletonCard lines={4} />
        <div className="profile-grid" style={{ marginTop: '1.5rem' }}>
          <SkeletonCard lines={5} />
          <SkeletonCard lines={4} />
        </div>
      </div>
    )
  }

  if (error) return <div className="error">{error}</div>

  const getInitials = (p) => {
    if (!p) return '?'
    const n = (p.name?.trim()?.[0] || '').toUpperCase()
    const s = (p.surname?.trim()?.[0] || '').toUpperCase()
    return n + s || p.userName?.[0]?.toUpperCase() || '?'
  }

  const displayName = [profile?.name, profile?.surname].filter(Boolean).join(' ') || profile?.userName || '—'
  const { kind: providerKind, external: isExternal } = providerMeta(profile?.provider)
  const providerLabel = t(`providers.${providerKind}`)

  return (
    <div className="profile-page">
      <Modal {...modalProps} />

      <div className="page-header">
        <h1>
          <Icon name="person" size={24} />
          {t('title')}
        </h1>
      </div>

      {/* Hero Card */}
      <div className="profile-hero-card">
        <div className="profile-avatar">
          <span className="avatar-initials">{getInitials(profile)}</span>
        </div>
        <div className="profile-hero-info">
          <div className="profile-hero-name">{displayName}</div>
          <div className="profile-hero-username">@{profile?.userName}</div>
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
      </div>

      <div className="profile-grid">
        {/* Account Info Card */}
        <div className="profile-card">
          <div className="card-header">
            <Icon name="badge" size={18} />
            <h2>{t('account')}</h2>
          </div>
          <div className="card-body">
            <div className="info-list">
              <div className="info-item">
                <span className="info-label">{t('username')}</span>
                <span className="info-value">{profile?.userName || '—'}</span>
              </div>
              <div className="info-item">
                <span className="info-label">{t('email')}</span>
                <span className="info-value">{profile?.email || '—'}</span>
              </div>
              <div className="info-item">
                <span className="info-label">{t('name')}</span>
                <span className="info-value">{profile?.name || '—'}</span>
              </div>
              <div className="info-item">
                <span className="info-label">{t('surname')}</span>
                <span className="info-value">{profile?.surname || '—'}</span>
              </div>
              <div className="info-item">
                <span className="info-label">{t('managedBy')}</span>
                <span className="info-value">{providerLabel}</span>
              </div>
            </div>
          </div>
        </div>

        {/* Language Card */}
        <div className="profile-card">
          <div className="card-header">
            <Icon name="translate" size={18} />
            <h2>{t('language')}</h2>
          </div>
          <div className="card-body">
            <p className="profile-language-hint">{t('languageHint')}</p>
            <LanguagePicker variant="list" />
          </div>
        </div>

        {/* Change Password Card */}
        <div className="profile-card">
          <div className="card-header">
            <Icon name="lock" size={18} />
            <h2>{t('password.title')}</h2>
          </div>
          {isExternal ? (
            <div className="card-body">
              <div className="form-error" style={{ background: 'transparent', color: 'var(--text-muted, #888)' }}>
                <Icon name="info" size={16} />
                <span>{t('password.external', { provider: providerLabel })}</span>
              </div>
            </div>
          ) : (
          <div className="card-body">
            {passwordError && (
              <div className="form-error">
                <Icon name="error" size={16} />
                <span>{passwordError}</span>
              </div>
            )}

            <div className="form-group">
              <label htmlFor="oldPassword">{t('password.current')}</label>
              <input
                id="oldPassword"
                type="password"
                value={passwordData.oldPassword}
                onChange={(e) => setPasswordData(prev => ({ ...prev, oldPassword: e.target.value }))}
                placeholder={t('password.currentPlaceholder')}
                className="form-input"
              />
            </div>

            <div className="form-group">
              <label htmlFor="newPassword">{t('password.new')}</label>
              <input
                id="newPassword"
                type="password"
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
                value={passwordData.confirmPassword}
                onChange={(e) => setPasswordData(prev => ({ ...prev, confirmPassword: e.target.value }))}
                placeholder={t('password.confirmPlaceholder')}
                className={`form-input${passwordData.confirmPassword && passwordData.newPassword !== passwordData.confirmPassword ? ' input-error' : ''}`}
              />
              {passwordData.confirmPassword && passwordData.newPassword !== passwordData.confirmPassword && (
                <span className="field-error">{t('password.mismatch')}</span>
              )}
            </div>

            <button
              className="btn-change-password"
              onClick={handlePasswordChange}
              disabled={passwordLoading}
            >
              <Icon name="lock_reset" size={18} />
              {passwordLoading ? t('password.changing') : t('password.change')}
            </button>
          </div>
          )}
        </div>
      </div>
    </div>
  )
}

export default Profile

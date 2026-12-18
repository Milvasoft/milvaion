import { useState, useCallback, useEffect } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import LanguagePicker from '../../components/LanguagePicker'
import authService from '../../services/authService'
import settingsService from '../../services/settingsService'
import setupService from '../../services/setupService'
import { startOidcSignIn } from '../../services/oidcClient'
import { afterSignInPath } from '../../services/approvalLinkService'
import Icon from '../../components/Icon'
import { useBranding } from '../../contexts/BrandingContext'
import './Login.css'

function Login() {
  const navigate = useNavigate()
  const { t } = useTranslation('login')
  const location = useLocation()
  const { title: brandingTitle, subtitle: brandingSubtitle } = useBranding()
  const [formData, setFormData] = useState({
    username: '',
    password: '',
    code: ''
  })
  // The password was right and the account needs a code too.
  const [codeNeeded, setCodeNeeded] = useState(false)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [showPassword, setShowPassword] = useState(false)
  const [oidcProviders, setOidcProviders] = useState([])
  const [directory, setDirectory] = useState(null)

  // Redirect authenticated users away from login page
  useEffect(() => {
    if (authService.isAuthenticated()) {
      navigate(afterSignInPath('/dashboard'), { replace: true })
    }
  }, [navigate])

  // A new installation has no administrator yet.
  useEffect(() => {
    let active = true
    setupService.isRequired()
      .then(required => { if (active && required) navigate('/setup', { replace: true }) })
      .catch(() => { /* the sign-in form stays */ })
    return () => { active = false }
  }, [navigate])

  // Load SSO availability so the login page can offer a redirect sign-in.
  useEffect(() => {
    let active = true
    settingsService.getPublicSettings()
      .then(settings => {
        if (!active) return
        setOidcProviders(settings?.oidcProviders || [])
        setDirectory(settings?.ldap?.enabled ? settings.ldap : null)
      })
      .catch(() => { /* SSO simply stays hidden when this fails */ })
    return () => { active = false }
  }, [])

  const handleSsoLogin = async (provider) => {
    try {
      await startOidcSignIn(provider)
    } catch (err) {
      console.error('SSO error:', err)
      setError(t('errors.ssoUnreachable', { provider: provider.name }))
    }
  }

  const handleChange = useCallback((e) => {
    setFormData(prev => ({
      ...prev,
      [e.target.name]: e.target.value
    }))
    if (error) setError('')
  }, [error])

  const backToPassword = () => {
    setCodeNeeded(false)
    setError('')
    setFormData(prev => ({ ...prev, password: '', code: '' }))
  }

  const handleSubmit = async (e) => {
    e.preventDefault()
    setError('')

    // Validation
    if (!formData.username.trim()) {
      setError(t('errors.usernameRequired'))
      return
    }

    if (!formData.password) {
      setError(t('errors.passwordRequired'))
      return
    }

    if (codeNeeded && !formData.code.trim()) {
      setError(t('errors.codeRequired'))
      return
    }

    setLoading(true)

    try {
      const result = await authService.login(formData.username, formData.password, codeNeeded ? formData.code.trim() : undefined)

      if (result.success) {
        // Back to the page that sent the user here, so a deep link survives the login.
        navigate(afterSignInPath(location.state?.from ?? '/dashboard'), { replace: true })
      } else if (result.twoFactorRequired) {
        setCodeNeeded(true)
      } else {
        setError(result.message || t('errors.failed'))
      }
    } catch (err) {
      setError(t('errors.unexpected'))
      console.error('Login error:', err)
    } finally {
      setLoading(false)
    }
  }

  return (
    <div className="login-page">
      <div className="login-container">
        <div className="login-card">

          {/* ── Brand Panel (left) ── */}
          <div className="login-brand-panel">
            <div className="login-brand-content">
              <img src={`${import.meta.env.BASE_URL}logo.png`} alt={t('logoAlt')} className="login-logo" />
              <h1 className="login-brand-title">{brandingTitle}</h1>
              <p className="login-brand-subtitle">{brandingSubtitle}</p>
              <div className="login-brand-features">
                <div className="login-brand-feature">
                  <Icon name="schedule" size={14} />
                  <span>{t('features.scheduling')}</span>
                </div>
                <div className="login-brand-feature">
                  <Icon name="account_tree" size={14} />
                  <span>{t('features.workflows')}</span>
                </div>
                <div className="login-brand-feature">
                  <Icon name="computer" size={14} />
                  <span>{t('features.workers')}</span>
                </div>
              </div>
            </div>
          </div>

          {/* ── Form Panel (right) ── */}
          <div className="login-form-panel">
            <div className="login-form-header">
              <h2>{t('welcome')}</h2>
              <p>{codeNeeded ? t('codeText') : directory ? t('signInWithDirectory', { directory: directory.name }) : t('signInToContinue')}</p>
            </div>

            <form onSubmit={handleSubmit} className="login-form">
              {error && (
                <div className="error-message" role="alert">
                  <Icon name="error" size={16} />
                  <span>{error}</span>
                </div>
              )}

              {codeNeeded ? (
              <div className="form-group">
                <label htmlFor="code">{t('code')}</label>
                <input
                  type="text"
                  id="code"
                  name="code"
                  value={formData.code}
                  onChange={handleChange}
                  placeholder="123 456"
                  disabled={loading}
                  autoComplete="one-time-code"
                  maxLength={20}
                  autoFocus
                />
              </div>
              ) : (
              <>
              <div className="form-group">
                <label htmlFor="username">{t('username')}</label>
                <input
                  type="text"
                  id="username"
                  name="username"
                  value={formData.username}
                  onChange={handleChange}
                  placeholder={t('usernamePlaceholder')}
                  disabled={loading}
                  autoComplete="username"
                  autoFocus
                />
              </div>

              <div className="form-group">
                <label htmlFor="password">{t('password')}</label>
                <div className="password-input-wrapper">
                  <input
                    type={showPassword ? 'text' : 'password'}
                    id="password"
                    name="password"
                    value={formData.password}
                    onChange={handleChange}
                    placeholder={t('passwordPlaceholder')}
                    disabled={loading}
                    autoComplete="current-password"
                  />
                  <button
                    type="button"
                    className="password-toggle"
                    onClick={() => setShowPassword(!showPassword)}
                    tabIndex={-1}
                    aria-label={showPassword ? t('hidePassword') : t('showPassword')}
                    title={showPassword ? t('hidePassword') : t('showPassword')}
                  >
                    <Icon name={showPassword ? 'visibility_off' : 'visibility'} size={18} />
                  </button>
                </div>
              </div>

              </>
              )}

              <button
                type="submit"
                className="login-button"
                disabled={loading}
              >
                {loading ? (
                  <>
                    <Icon name="sync" size={18} className="spinning" />
                    {t('signingIn')}
                  </>
                ) : (
                  <>
                    <Icon name="login" size={18} />
                    {t('signIn')}
                  </>
                )}
              </button>
            </form>

            {codeNeeded && (
              <button type="button" className="login-back" onClick={backToPassword}>{t('back')}</button>
            )}

            {!codeNeeded && oidcProviders.length > 0 && (
              <div className="login-sso">
                <div className="login-divider"><span>{t('or')}</span></div>
                {oidcProviders.map(provider => (
                  <button key={provider.name} type="button" className="login-sso-button" onClick={() => handleSsoLogin(provider)}>
                    <Icon name="shield" size={18} />
                    {t('signInWith', { provider: provider.name })}
                  </button>
                ))}
              </div>
            )}

            <div className="login-footer">
              <p>{t('poweredBy')}</p>
              <LanguagePicker className="login-language" />
            </div>
          </div>

        </div>
      </div>
    </div>
  )
}

export default Login

import { useEffect, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { Trans, useTranslation } from 'react-i18next'
import authService from '../../services/authService'
import setupService from '../../services/setupService'
import Icon from '../../components/Icon'
import { useBranding } from '../../contexts/BrandingContext'
import { getApiErrorMessage } from '../../utils/errorUtils'
import '../Login/Login.css'
import './Setup.css'

const STEPS = ['administrator', 'basics', 'nextSteps']

const LINKS = [
  { to: '/settings/single-sign-on', icon: 'shield', key: 'sso' },
  { to: '/settings/notification-channels', icon: 'notifications', key: 'notificationChannels' },
  { to: '/settings/ai-connections', icon: 'smart_toy', key: 'aiConnections' },
]

/**
 * The first-run setup. Nothing is sent before the second step is confirmed; the token is used up then.
 */
export default function Setup() {
  const { t } = useTranslation('setup')
  const navigate = useNavigate()
  const { refresh: refreshBranding } = useBranding()
  const [open, setOpen] = useState(false)
  const [step, setStep] = useState(0)
  const [form, setForm] = useState({ token: '', password: '', repeat: '', title: '', subtitle: '' })
  const [sending, setSending] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true

    setupService.isRequired()
      .then(required => {
        if (!active) return
        if (required) setOpen(true)
        else navigate('/login', { replace: true })
      })
      .catch(() => { if (active) navigate('/login', { replace: true }) })

    return () => { active = false }
  }, [navigate])

  const change = (e) => {
    setForm(prev => ({ ...prev, [e.target.name]: e.target.value }))
    setError('')
  }

  const toBasics = (e) => {
    e.preventDefault()

    if (!form.token.trim()) setError(t('errors.tokenRequired'))
    else if (!form.password) setError(t('errors.passwordRequired'))
    else if (form.password !== form.repeat) setError(t('errors.passwordMismatch'))
    else setStep(1)
  }

  const complete = async (e) => {
    e.preventDefault()
    setSending(true)
    setError('')

    try {
      await setupService.complete(form)
    } catch (err) {
      // Both the token and the password are on the first step.
      setError(err?.response?.status === 429 ? t('errors.tooManyAttempts') : getApiErrorMessage(err, t('errors.failed')))
      setStep(0)
      setSending(false)
      return
    }

    refreshBranding?.()

    const signedIn = await authService.login('rootuser', form.password)

    setForm(prev => ({ ...prev, token: '', password: '', repeat: '' }))
    setSending(false)

    if (signedIn.success) setStep(2)
    else navigate('/login', { replace: true })
  }

  if (!open) return null

  return (
    <div className="login-page">
      <div className="login-container setup-container">
        <div className="login-card">
          <div className="login-form-panel">
            <div className="login-form-header">
              <h2>{t('title')}</h2>
            </div>

            <ol className="setup-steps">
              {STEPS.map((name, i) => (
                <li key={name} className={i <= step ? 'active' : ''} aria-current={i === step ? 'step' : undefined}>{t(`steps.${name}`)}</li>
              ))}
            </ol>

            {error && (
              <div className="error-message" role="alert">
                <Icon name="error" size={16} />
                <span>{error}</span>
              </div>
            )}

            {step === 0 && (
              <form onSubmit={toBasics} className="login-form">
                <div className="form-group">
                  <label htmlFor="setupToken">{t('admin.token')}</label>
                  <input id="setupToken" name="token" type="text" value={form.token} onChange={change} autoComplete="off" spellCheck={false} autoFocus />
                  <p className="setup-hint"><Trans t={t} i18nKey="admin.tokenHint" components={{ code: <code /> }} /></p>
                </div>
                <div className="form-group">
                  <label htmlFor="setupPassword"><Trans t={t} i18nKey="admin.password" components={{ code: <code /> }} /></label>
                  <input id="setupPassword" name="password" type="password" value={form.password} onChange={change} autoComplete="new-password" />
                </div>
                <div className="form-group">
                  <label htmlFor="setupRepeat">{t('admin.repeat')}</label>
                  <input id="setupRepeat" name="repeat" type="password" value={form.repeat} onChange={change} autoComplete="new-password" />
                </div>
                <button type="submit" className="login-button">{t('admin.continue')}</button>
              </form>
            )}

            {step === 1 && (
              <form onSubmit={complete} className="login-form">
                <div className="form-group">
                  <label htmlFor="setupTitle">{t('basics.title')}</label>
                  <input id="setupTitle" name="title" type="text" maxLength={100} value={form.title} onChange={change} placeholder="Milvaion" disabled={sending} />
                </div>
                <div className="form-group">
                  <label htmlFor="setupSubtitle">{t('basics.subtitle')}</label>
                  <input id="setupSubtitle" name="subtitle" type="text" maxLength={200} value={form.subtitle} onChange={change} placeholder={t('shared:branding.defaultSubtitle')} disabled={sending} />
                </div>
                <button type="submit" className="login-button" disabled={sending}>{t('basics.finish')}</button>
                <button type="button" className="login-sso-button" onClick={() => setStep(0)} disabled={sending}>{t('common:actions.back')}</button>
              </form>
            )}

            {step === 2 && (
              <>
                <p>{t('next.intro')}</p>
                <div className="setup-links">
                  {LINKS.map(link => (
                    <Link key={link.to} to={link.to} className="setup-link">
                      <Icon name={link.icon} size={20} />
                      <span>{t(`next.links.${link.key}.title`)}<small>{t(`next.links.${link.key}.text`)}</small></span>
                    </Link>
                  ))}
                </div>
                <button type="button" className="login-button" onClick={() => navigate('/dashboard', { replace: true })}>{t('next.toDashboard')}</button>
              </>
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

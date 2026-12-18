import { useCallback, useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { QRCodeSVG } from 'qrcode.react'
import accountService from '../../services/accountService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'

/** A base32 secret in groups of four, easier to type into an app. */
const groupSecret = (secret) => (secret || '').match(/.{1,4}/g)?.join(' ') ?? ''

/**
 * Two-step sign-in of a local account. One form at a time: the password first, then the QR code with the first code,
 * then the recovery codes. Renewing the codes and turning it off ask for the password and a code.
 */
export default function TwoFactorCard() {
  const { t } = useTranslation('profile')
  const [status, setStatus] = useState(null)
  const [step, setStep] = useState('idle')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [setup, setSetup] = useState(null)
  const [recoveryCodes, setRecoveryCodes] = useState([])
  const [copied, setCopied] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const load = useCallback(async () => {
    try {
      const response = await accountService.getTwoFactor()
      setStatus(response?.data || null)
    } catch (err) {
      setError(getApiErrorMessage(err, t('twoFactor.failed')))
    }
  // eslint-disable-next-line react-hooks/exhaustive-deps -- t only changes with the language, which remounts the page
  }, [])

  useEffect(() => { load() }, [load])

  const go = (next) => {
    setStep(next)
    setPassword('')
    setCode('')
    setError('')
    setCopied(false)
  }

  // Runs one call and gives its data, or undefined when it was refused.
  const run = async (call) => {
    setBusy(true)
    setError('')
    try {
      const response = await call()
      if (response?.isSuccess === false) {
        setError(response.messages?.[0]?.message || t('twoFactor.failed'))
        return undefined
      }
      return response?.data ?? null
    } catch (err) {
      setError(getApiErrorMessage(err, t('twoFactor.failed')))
      return undefined
    } finally {
      setBusy(false)
    }
  }

  const showCodes = (data) => {
    go('codes')
    setRecoveryCodes(data.recoveryCodes)
    setSetup(null)
    load()
  }

  const submit = async (e) => {
    e.preventDefault()

    if (step === 'password') {
      const data = await run(() => accountService.setupTwoFactor(password))
      if (data) { go('confirm'); setSetup(data) }
    } else if (step === 'confirm') {
      const data = await run(() => accountService.enableTwoFactor(code))
      if (data) { showCodes(data); reportToTour('two-step sign-in turned on') }
    } else if (step === 'renew') {
      const data = await run(() => accountService.renewRecoveryCodes(password, code))
      if (data) { showCodes(data); reportToTour('recovery codes renewed') }
    } else if (step === 'disable') {
      const data = await run(() => accountService.disableTwoFactor(password, code))
      if (data !== undefined) { go('idle'); load(); reportToTour('two-step sign-in turned off') }
    }
  }

  const copyCodes = async () => {
    try {
      await navigator.clipboard.writeText(recoveryCodes.join('\n'))
      setCopied(true)
    } catch {
      setError(t('twoFactor.copyFailed'))
    }
  }

  if (!status) return error ? <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{error}</span></div> : null

  const submitKey = { password: 'continue', confirm: 'turnOn', renew: 'renew', disable: 'turnOff' }[step]
  const needsPassword = step === 'password' || step === 'renew' || step === 'disable'
  const needsCode = step === 'confirm' || step === 'renew' || step === 'disable'

  return (
    <section className="profile-card">
      <div className="profile-card-h">
        <Icon name="verified_user" size={18} />
        <h2>{t('twoFactor.title')}</h2>
        <InfoTip text={t('twoFactor.hint')} />
        <span className={`two-factor-state${status.enabled ? ' is-on' : ''}`} data-tour-state={status.enabled ? 'two-factor-on' : 'two-factor-off'}>
          {t(status.enabled ? 'twoFactor.on' : 'twoFactor.off')}
        </span>
      </div>
      <div className="profile-card-b">
        {error && (
          <div className="form-error" role="alert">
            <Icon name="error" size={16} />
            <span>{error}</span>
          </div>
        )}

        {step === 'idle' && !status.enabled && (
          status.available ? (
            <div className="profile-form-actions">
              <button type="button" className="btn btn-primary" data-tour="profile.two-factor-on" onClick={() => go('password')}>
                <Icon name="verified_user" size={18} />
                {t('twoFactor.setUp')}
              </button>
            </div>
          ) : (
            <div className="profile-note">
              <Icon name="info" size={16} />
              <span>{t('twoFactor.unavailable')}</span>
            </div>
          )
        )}

        {step === 'idle' && status.enabled && (
          <>
            <div className="profile-note">
              <Icon name={status.recoveryCodesLeft > 2 ? 'info' : 'warning'} size={16} />
              <span>{t('twoFactor.codesLeft', { count: status.recoveryCodesLeft })}</span>
            </div>
            <div className="profile-form-actions">
              <button type="button" className="btn btn-secondary" data-tour="profile.recovery-codes" onClick={() => go('renew')}>{t('twoFactor.renew')}</button>
              <button type="button" className="btn btn-secondary" data-tour="profile.two-factor-off" onClick={() => go('disable')}>{t('twoFactor.turnOff')}</button>
            </div>
          </>
        )}

        {step === 'codes' && (
          <div role="status">
            <p className="two-factor-text">{t('twoFactor.codesText')}</p>
            <ul className="two-factor-codes">
              {recoveryCodes.map(item => <li key={item}>{item}</li>)}
            </ul>
            <div className="profile-form-actions">
              <button type="button" className="btn btn-secondary" onClick={copyCodes}>
                <Icon name={copied ? 'check' : 'content_copy'} size={16} />
                {t(copied ? 'twoFactor.copied' : 'twoFactor.copy')}
              </button>
              <button type="button" className="btn btn-primary" onClick={() => { go('idle'); setRecoveryCodes([]) }}>{t('twoFactor.saved')}</button>
            </div>
          </div>
        )}

        {submitKey && (
          <form data-tour-scope="profile.two-factor" onSubmit={submit}>
            {step === 'confirm' && setup && (
              <div className="two-factor-setup">
                <div className="two-factor-qr"><QRCodeSVG value={setup.uri} size={148} title={t('twoFactor.qr')} /></div>
                <div>
                  <p className="two-factor-text">{t('twoFactor.scan')}</p>
                  <code className="two-factor-secret">{groupSecret(setup.secret)}</code>
                </div>
              </div>
            )}

            {needsPassword && (
              <div className="form-group">
                <label htmlFor="twoFactorPassword">{t('password.current')}</label>
                <input id="twoFactorPassword" type="password" autoComplete="current-password" className="form-input" required autoFocus
                  value={password} onChange={(e) => setPassword(e.target.value)} />
              </div>
            )}

            {needsCode && (
              <div className="form-group">
                <label htmlFor="twoFactorCode">{t(step === 'confirm' ? 'twoFactor.code' : 'twoFactor.codeOrRecovery')}</label>
                <input id="twoFactorCode" type="text" autoComplete="one-time-code" className="form-input" required maxLength={20} autoFocus={step === 'confirm'}
                  inputMode={step === 'confirm' ? 'numeric' : 'text'} value={code} onChange={(e) => setCode(e.target.value)} />
              </div>
            )}

            <div className="profile-form-actions">
              <button type="button" className="btn btn-secondary" onClick={() => { go('idle'); setSetup(null) }}>{t('common:actions.cancel')}</button>
              <button type="submit" className={`btn ${step === 'disable' ? 'btn-danger' : 'btn-primary'}`} data-tour="profile.two-factor-submit" disabled={busy}>
                {t(`twoFactor.${submitKey}`)}
              </button>
            </div>
          </form>
        )}
      </div>
    </section>
  )
}

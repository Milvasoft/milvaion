import { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import approvalLinkService from '../../services/approvalLinkService'
import authService from '../../services/authService'
import Icon from '../../components/Icon'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { formatDateTimeIntl } from '../../i18n/format'
import { t as translate } from '../../i18n'
import '../Login/Login.css'
import './ApprovalLink.css'

/**
 * Page of an approval link. The token is in the fragment, which browsers do not send to servers; it is removed from the
 * address as soon as it is read. Nothing is answered, and the link is not used up, until a button is pressed.
 */
export default function ApprovalLink() {
  const { t } = useTranslation('approvals')
  const navigate = useNavigate()
  const [token] = useState(() => window.location.hash.slice(1) || approvalLinkService.getPending() || '')
  const [approval, setApproval] = useState(null)
  const [asUser, setAsUser] = useState(false)
  const [comment, setComment] = useState('')
  const [loading, setLoading] = useState(true)
  const [sending, setSending] = useState(false)
  const [answer, setAnswer] = useState(null)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true

    async function load() {
      try {
        const view = (await approvalLinkService.view(token))?.data ?? null
        if (!active) return

        if (!view?.signInRequired || !authService.isAuthenticated()) {
          setApproval(view)
          return
        }

        // An ended session sends the browser to the login page, which comes back here.
        approvalLinkService.keepPending(token)

        const opened = (await approvalLinkService.open(token))?.data ?? null
        if (!active) return

        setAsUser(true)
        setApproval(opened)
      } catch (err) {
        if (!active) return
        // Refused by the API: the link does not work, or this user may not answer it. An ended session keeps it.
        if (err?.isValidationError) approvalLinkService.clearPending()
        setError(getApiErrorMessage(err, translate('approvals:link.unusable')))
      } finally {
        if (active) setLoading(false)
      }
    }

    window.history.replaceState(null, '', window.location.pathname)
    load()

    return () => { active = false }
  }, [token])

  const signIn = () => {
    approvalLinkService.keepPending(token)
    navigate('/login')
  }

  const respond = async (approved) => {
    setSending(true)
    setError('')
    try {
      const send = asUser ? approvalLinkService.respond : approvalLinkService.respondAsLink
      await send(token, approved, comment.trim() || null)
      approvalLinkService.clearPending()
      setAnswer(approved ? 'approved' : 'rejected')
    } catch (err) {
      setError(getApiErrorMessage(err, t('link.unusable')))
    } finally {
      setSending(false)
    }
  }

  return (
    <div className="login-page">
      <div className="login-container approval-link">
        <div className="login-card">
          <div className="login-form-panel">
            {loading && <p>{t('common:state.loading')}</p>}

            {answer && (
              <div className="login-form-header">
                <h2>{answer === 'approved' ? t('link.approved') : t('link.rejected')}</h2>
                <p>{t('link.recorded')}</p>
              </div>
            )}

            {!loading && !answer && approval?.signInRequired && (
              <>
                <div className="login-form-header">
                  <h2>{t('link.title')}</h2>
                  <p>{t('link.signInPrompt')}</p>
                </div>
                <button type="button" className="login-button" onClick={signIn}>
                  <Icon name="login" size={18} />
                  {t('link.signIn')}
                </button>
              </>
            )}

            {!loading && !answer && approval && !approval.signInRequired && (
              <>
                <div className="login-form-header">
                  <h2>{approval.title}</h2>
                  <p>
                    {asUser && (authService.getCurrentUser()?.username
                      ? t('link.answeringAs', { name: authService.getCurrentUser().username })
                      : t('link.answeringAsSignedIn'))}
                    {asUser && ' '}
                    {t('link.expires', { date: formatDateTimeIntl(approval.expiresAt) })}
                  </p>
                </div>

                {approval.message && <p className="approval-message">{approval.message}</p>}
                {approval.requiresForm && <p className="approval-message">{t('link.requiresForm')}</p>}

                <div className="form-group">
                  <label htmlFor="approvalComment">{t('decision.comment')}</label>
                  <input
                    id="approvalComment"
                    type="text"
                    maxLength={2000}
                    value={comment}
                    onChange={(e) => setComment(e.target.value)}
                    disabled={sending}
                    autoComplete="off"
                  />
                </div>

                <div className="approval-actions">
                  {!approval.requiresForm && (
                    <button type="button" className="login-button" onClick={() => respond(true)} disabled={sending}>
                      <Icon name="check" size={18} />
                      {t('decision.approve')}
                    </button>
                  )}
                  <button type="button" className="login-sso-button" onClick={() => respond(false)} disabled={sending}>
                    <Icon name="close" size={18} />
                    {t('decision.reject')}
                  </button>
                </div>
              </>
            )}

            {error && (
              <div className="error-message" role="alert">
                <Icon name="error" size={16} />
                <span>{error}</span>
              </div>
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

import { useEffect, useState } from 'react'
import approvalLinkService from '../../services/approvalLinkService'
import Icon from '../../components/Icon'
import { getApiErrorMessage } from '../../utils/errorUtils'
import '../Login/Login.css'
import './ApprovalLink.css'

const UNUSABLE = 'This link cannot be used (any more).'

/**
 * Confirmation page of an approval link. The token is in the fragment, which browsers do not send to servers; it is
 * removed from the address as soon as it is read. Nothing is answered until a button is pressed.
 */
export default function ApprovalLink() {
  const [token] = useState(() => window.location.hash.slice(1))
  const [approval, setApproval] = useState(null)
  const [comment, setComment] = useState('')
  const [loading, setLoading] = useState(true)
  const [sending, setSending] = useState(false)
  const [answer, setAnswer] = useState(null)
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true

    window.history.replaceState(null, '', window.location.pathname)

    approvalLinkService.view(token)
      .then(response => { if (active) setApproval(response?.data ?? null) })
      .catch(err => { if (active) setError(getApiErrorMessage(err, UNUSABLE)) })
      .finally(() => { if (active) setLoading(false) })

    return () => { active = false }
  }, [token])

  const respond = async (approved) => {
    setSending(true)
    setError('')
    try {
      await approvalLinkService.respond(token, approved, comment.trim() || null)
      setAnswer(approved ? 'Approved' : 'Rejected')
    } catch (err) {
      setError(getApiErrorMessage(err, UNUSABLE))
    } finally {
      setSending(false)
    }
  }

  return (
    <div className="login-page">
      <div className="login-container approval-link">
        <div className="login-card">
          <div className="login-form-panel">
            {loading && <p>Loading…</p>}

            {answer && (
              <div className="login-form-header">
                <h2>{answer}</h2>
                <p>Your answer was recorded. You can close this page.</p>
              </div>
            )}

            {!loading && !answer && approval && (
              <>
                <div className="login-form-header">
                  <h2>{approval.title}</h2>
                  <p>
                    {approval.responder && `For ${approval.responder}. `}
                    Expires {new Date(approval.expiresAt).toLocaleString()}.
                  </p>
                </div>

                {approval.message && <p className="approval-message">{approval.message}</p>}
                {approval.requiresForm && <p className="approval-message">Approving needs a form. Sign in to Milvaion to approve; you can reject it here.</p>}

                <div className="form-group">
                  <label htmlFor="approvalComment">Comment</label>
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
                      Approve
                    </button>
                  )}
                  <button type="button" className="login-sso-button" onClick={() => respond(false)} disabled={sending}>
                    <Icon name="close" size={18} />
                    Reject
                  </button>
                </div>
              </>
            )}

            {error && (
              <div className="error-message">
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

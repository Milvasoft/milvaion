import { useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import RunInputForm from '../../components/RunInputForm'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { decisionRequest } from '../Workflows/approvals'
import '../../components/TriggerWorkflowModal.css'
import './Approvals.css'

/**
 * Approve or reject one approval as the signed-in user. The form, when the approval has one,
 * is filled in to approve; rejecting needs none.
 */
function ApprovalDecision({ approval, onAnswered }) {
  const [comment, setComment] = useState('')
  const [formState, setFormState] = useState(null)
  const [busy, setBusy] = useState(null)
  const [error, setError] = useState('')

  const answer = async (approved) => {
    const request = decisionRequest({ approval, approved, comment, formState })

    if (request.error) {
      setError(request.error)
      return
    }

    setBusy(approved ? 'approve' : 'reject')
    setError('')

    try {
      const result = await workflowService.respondToApproval(request.body)

      if (result?.isSuccess === false) throw new Error(result?.messages?.[0]?.message || 'The answer was not recorded.')

      onAnswered(approved)
    } catch (err) {
      setError(getApiErrorMessage(err, err?.message || 'The answer was not recorded.'))
      setBusy(null)
    }
  }

  const id = `approval-${approval.approvalId}`

  return (
    <div className="apv-decision">
      {approval.form && (
        <div className="apv-form">
          <span className="apv-label">Form to approve</span>
          <RunInputForm schema={approval.form} onChange={setFormState} disabled={!!busy} />
        </div>
      )}

      <label className="apv-label" htmlFor={`${id}-comment`}>Comment</label>
      <textarea
        id={`${id}-comment`}
        className="form-input apv-comment"
        rows={2}
        maxLength={2000}
        value={comment}
        onChange={e => setComment(e.target.value)}
        placeholder="Optional; it is in the step's result"
        disabled={!!busy}
      />

      {error && <p className="apv-error" role="alert">{error}</p>}

      <div className="apv-actions">
        <button type="button" className="dtl-btn dtl-btn--success" onClick={() => answer(true)} disabled={!!busy || (approval.form && formState?.error != null)}>
          <Icon name="check" size={16} /> {busy === 'approve' ? 'Approving…' : 'Approve'}
        </button>
        <button type="button" className="dtl-btn dtl-btn--danger" onClick={() => answer(false)} disabled={!!busy}>
          <Icon name="close" size={16} /> {busy === 'reject' ? 'Rejecting…' : 'Reject'}
        </button>
      </div>
    </div>
  )
}

ApprovalDecision.propTypes = {
  approval: PropTypes.shape({
    approvalId: PropTypes.string.isRequired,
    form: PropTypes.object,
  }).isRequired,
  onAnswered: PropTypes.func.isRequired,
}

export default ApprovalDecision

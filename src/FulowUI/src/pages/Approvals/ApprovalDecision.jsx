import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import RunInputForm from '../../components/RunInputForm'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { decisionRequest } from '../Workflows/approvals'
import '../../components/TriggerWorkflowModal.css'
import './Approvals.css'

/**
 * Approve or reject one approval as the signed-in user. The form, when the approval has one,
 * is filled in to approve; rejecting needs none.
 */
function ApprovalDecision({ approval, onAnswered }) {
  const { t } = useTranslation('approvals')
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

      if (result?.isSuccess === false) throw new Error(result?.messages?.[0]?.message || t('decision.notRecorded'))

      reportToTour(approved ? 'approval approved' : 'approval rejected')
      onAnswered(approved)
    } catch (err) {
      setError(getApiErrorMessage(err, err?.message || t('decision.notRecorded')))
      setBusy(null)
    }
  }

  const id = `approval-${approval.approvalId}`

  return (
    <div className="apv-decision" data-tour-scope="approvals.form">
      {approval.form && (
        <div className="apv-form">
          <span className="apv-label">{t('decision.form')}</span>
          <RunInputForm schema={approval.form} onChange={setFormState} disabled={!!busy} />
        </div>
      )}

      <label className="apv-label" htmlFor={`${id}-comment`}>{t('decision.comment')}</label>
      <textarea
        id={`${id}-comment`}
        className="form-input apv-comment"
        rows={2}
        maxLength={2000}
        value={comment}
        onChange={e => setComment(e.target.value)}
        placeholder={t('decision.commentPlaceholder')}
        disabled={!!busy}
      />

      {error && <p className="apv-error" role="alert">{error}</p>}

      <div className="apv-actions">
        <button type="button" className="dtl-btn dtl-btn--success" data-tour="approvals.approve" onClick={() => answer(true)} disabled={!!busy || (approval.form && formState?.error != null)}>
          <Icon name="check" size={16} /> {busy === 'approve' ? t('decision.approving') : t('decision.approve')}
        </button>
        <button type="button" className="dtl-btn dtl-btn--danger" data-tour="approvals.reject" onClick={() => answer(false)} disabled={!!busy}>
          <Icon name="close" size={16} /> {busy === 'reject' ? t('decision.rejecting') : t('decision.reject')}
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

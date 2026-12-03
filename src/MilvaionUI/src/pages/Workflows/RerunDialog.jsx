import { useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'

/**
 * Runs a finished run again as a new run, with its input and step data. From a step, the
 * completed and skipped steps that do not depend on it keep their results.
 */
function RerunDialog({ run, fromStep, onClose, onDone }) {
  // From a step the run's own version is the default: the kept results belong to it.
  const [useOriginalVersion, setUseOriginalVersion] = useState(!!fromStep)
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const submit = async () => {
    setBusy(true)
    setError('')

    try {
      const result = await workflowService.rerun({
        runId: run.id,
        fromStepId: fromStep?.id ?? null,
        useOriginalVersion,
        reason: reason.trim() || (fromStep ? `Rerun from ${fromStep.stepName}` : 'Rerun'),
      })

      onDone(result?.data?.id ?? result?.data)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The run could not be started again.'))
      setBusy(false)
    }
  }

  return (
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) onClose() }}>
      <div className="modal-content wfr-rerun" role="dialog" aria-label="Run again">
        <div className="modal-header">
          <h2><Icon name="replay" size={22} /> {fromStep ? `Run again from ${fromStep.stepName}` : 'Run again'}</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={busy} aria-label="Close"><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wfr-rerun-text">
            {fromStep
              ? `A new run starts at ${fromStep.stepName}. Steps that completed or were skipped keep their results, unless they depend on it or on a step that did not complete.`
              : 'A new run starts with the same input and step data.'}
          </p>

          <fieldset className="wfr-rerun-choice">
            <legend>Version</legend>
            <label>
              <input type="radio" name="rerunVersion" checked={useOriginalVersion} onChange={() => setUseOriginalVersion(true)} />
              Version {run.workflowVersion}, as this run used
            </label>
            <label>
              <input type="radio" name="rerunVersion" checked={!useOriginalVersion} onChange={() => setUseOriginalVersion(false)} />
              The published version
            </label>
          </fieldset>

          <label className="wfr-rerun-label" htmlFor="rerunReason">Reason</label>
          <input id="rerunReason" className="form-input" value={reason} onChange={e => setReason(e.target.value)} placeholder={fromStep ? `Rerun from ${fromStep.stepName}` : 'Rerun'} disabled={busy} />

          {error && <p className="wfr-rerun-error" role="alert">{error}</p>}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button className="wfd-btn wfd-btn-primary" onClick={submit} disabled={busy}>
            <Icon name="replay" size={16} /> {busy ? 'Starting…' : 'Run again'}
          </button>
        </div>
      </div>
    </div>
  )
}

RerunDialog.propTypes = {
  run: PropTypes.object.isRequired,
  fromStep: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onDone: PropTypes.func.isRequired,
}

export default RerunDialog

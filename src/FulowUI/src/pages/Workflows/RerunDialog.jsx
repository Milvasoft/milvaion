import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import ModalPortal from '../../components/ModalPortal'

/**
 * Runs a finished run again as a new run, with its input and step data. From a step, the
 * completed and skipped steps that do not depend on it keep their results.
 */
function RerunDialog({ run, fromStep, onClose, onDone }) {
  const { t } = useTranslation('workflows')
  const defaultReason = fromStep ? t('rerun.reasonFrom', { step: fromStep.stepName }) : t('rerun.reasonDefault')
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
        reason: reason.trim() || defaultReason,
      })

      reportToTour('workflow run started')
      onDone(result?.data?.id ?? result?.data)
    } catch (err) {
      setError(getApiErrorMessage(err, t('rerun.failed')))
      setBusy(false)
    }
  }

  return (
    <ModalPortal>
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) onClose() }}>
      <div className="modal-content wfr-rerun" role="dialog" aria-modal="true" aria-label={t('rerun.title')}>
        <div className="modal-header">
          <h2><Icon name="replay" size={22} /> {fromStep ? t('rerun.titleFrom', { step: fromStep.stepName }) : t('rerun.title')}</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={busy} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wfr-rerun-text">
            {fromStep
              ? t('rerun.textFrom', { step: fromStep.stepName })
              : t('rerun.text')}
          </p>

          <fieldset className="wfr-rerun-choice">
            <legend>{t('rerun.version')}</legend>
            <label>
              <input type="radio" name="rerunVersion" checked={useOriginalVersion} onChange={() => setUseOriginalVersion(true)} />
              {t('rerun.originalVersion', { version: run.workflowVersion })}
            </label>
            <label>
              <input type="radio" name="rerunVersion" checked={!useOriginalVersion} onChange={() => setUseOriginalVersion(false)} />
              {t('rerun.publishedVersion')}
            </label>
          </fieldset>

          <label className="wfr-rerun-label" htmlFor="rerunReason">{t('rerun.reason')}</label>
          <input id="rerunReason" className="form-input" value={reason} onChange={e => setReason(e.target.value)} placeholder={defaultReason} disabled={busy} />

          {error && <p className="wfr-rerun-error" role="alert">{error}</p>}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn" onClick={onClose} disabled={busy}>{t('common:actions.cancel')}</button>
          <button className="wfd-btn wfd-btn-primary" data-tour="runs.rerun-start" onClick={submit} disabled={busy}>
            <Icon name="replay" size={16} /> {busy ? t('rerun.starting') : t('rerun.title')}
          </button>
        </div>
      </div>
    </div>
    </ModalPortal>
  )
}

RerunDialog.propTypes = {
  run: PropTypes.object.isRequired,
  fromStep: PropTypes.object,
  onClose: PropTypes.func.isRequired,
  onDone: PropTypes.func.isRequired,
}

export default RerunDialog

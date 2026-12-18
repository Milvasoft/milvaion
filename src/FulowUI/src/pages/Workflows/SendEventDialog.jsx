import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { eventRequest } from './workflowEvents'
import ModalPortal from '../../components/ModalPortal'

/**
 * Sends the event a waiting WaitForEvent node waits for. The API delivers it to every node of
 * the project that waits for that name and correlation, not only to this one.
 */
function SendEventDialog({ stepRun, onClose, onSent }) {
  const { t } = useTranslation('workflows')
  const [eventName, setEventName] = useState(stepRun.eventName ?? '')
  const [correlation, setCorrelation] = useState(stepRun.correlation ?? '')
  const [payloadText, setPayloadText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const request = eventRequest({ eventName, correlation, payloadText })

  const submit = async () => {
    if (request.error) {
      setError(request.error)
      return
    }

    setBusy(true)
    setError('')

    try {
      const result = await workflowService.sendEvent(request.body)

      reportToTour('event sent')
      onSent(result?.data ?? 0)
    } catch (err) {
      setError(getApiErrorMessage(err, t('sendEvent.failed')))
      setBusy(false)
    }
  }

  return (
    <ModalPortal>
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) onClose() }}>
      <div className="modal-content wfr-rerun" role="dialog" aria-modal="true" aria-label={t('sendEvent.title')}>
        <div className="modal-header">
          <h2><Icon name="send" size={22} /> {t('sendEvent.title')}</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={busy} aria-label={t('common:actions.close')}><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body" data-tour-scope="runs.event-form">
          <p className="wfr-rerun-text">
            {t('sendEvent.intro')}
          </p>

          <label className="wfr-rerun-label" htmlFor="eventName">{t('sendEvent.eventName')}</label>
          <input id="eventName" className="form-input" value={eventName} maxLength={100} onChange={e => setEventName(e.target.value)} disabled={busy} />

          <label className="wfr-rerun-label" htmlFor="eventCorrelation">{t('run.wait.correlation')}</label>
          <input
            id="eventCorrelation"
            className="form-input"
            value={correlation}
            maxLength={200}
            onChange={e => setCorrelation(e.target.value)}
            placeholder={stepRun.correlation ? '' : t('sendEvent.anyCorrelation')}
            disabled={busy}
          />

          <label className="wfr-rerun-label" htmlFor="eventPayload">{t('sendEvent.payload')}</label>
          <textarea
            id="eventPayload"
            className="form-input wfr-event-payload"
            rows={6}
            value={payloadText}
            onChange={e => setPayloadText(e.target.value)}
            placeholder={'{ "amount": 50 }'}
            spellCheck={false}
            disabled={busy}
          />
          <span className="wfr-event-hint">{t('sendEvent.payloadHint')}</span>

          {(error || (payloadText && request.error)) && <p className="wfr-rerun-error" role="alert">{error || request.error}</p>}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn" onClick={onClose} disabled={busy}>{t('common:actions.cancel')}</button>
          <button className="wfd-btn wfd-btn-primary" data-tour="runs.event-submit" onClick={submit} disabled={busy || !!request.error}>
            <Icon name="send" size={16} /> {busy ? t('sendEvent.sending') : t('sendEvent.send')}
          </button>
        </div>
      </div>
    </div>
    </ModalPortal>
  )
}

SendEventDialog.propTypes = {
  stepRun: PropTypes.object.isRequired,
  onClose: PropTypes.func.isRequired,
  onSent: PropTypes.func.isRequired,
}

export default SendEventDialog

import { useState } from 'react'
import PropTypes from 'prop-types'
import Icon from '../../components/Icon'
import workflowService from '../../services/workflowService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { eventRequest } from './workflowEvents'

/**
 * Sends the event a waiting WaitForEvent node waits for. The API delivers it to every node of
 * the project that waits for that name and correlation, not only to this one.
 */
function SendEventDialog({ stepRun, onClose, onSent }) {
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

      onSent(result?.data ?? 0)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The event could not be sent.'))
      setBusy(false)
    }
  }

  return (
    <div className="modal-overlay" onClick={e => { if (e.target === e.currentTarget && !busy) onClose() }}>
      <div className="modal-content wfr-rerun" role="dialog" aria-label="Send event">
        <div className="modal-header">
          <h2><Icon name="send" size={22} /> Send event</h2>
          <button className="modal-close-btn" onClick={onClose} disabled={busy} aria-label="Close"><Icon name="close" size={20} /></button>
        </div>
        <div className="modal-body">
          <p className="wfr-rerun-text">
            Every step of this project that waits for this event and correlation receives it, in any run, not only this one.
            An event nobody waits for is dropped.
          </p>

          <label className="wfr-rerun-label" htmlFor="eventName">Event name</label>
          <input id="eventName" className="form-input" value={eventName} maxLength={100} onChange={e => setEventName(e.target.value)} disabled={busy} />

          <label className="wfr-rerun-label" htmlFor="eventCorrelation">Correlation</label>
          <input
            id="eventCorrelation"
            className="form-input"
            value={correlation}
            maxLength={200}
            onChange={e => setCorrelation(e.target.value)}
            placeholder={stepRun.correlation ? '' : 'The step waits for any correlation'}
            disabled={busy}
          />

          <label className="wfr-rerun-label" htmlFor="eventPayload">Payload (JSON)</label>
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
          <span className="wfr-event-hint">The step&apos;s result, readable in the steps after it. Empty sends none.</span>

          {(error || (payloadText && request.error)) && <p className="wfr-rerun-error" role="alert">{error || request.error}</p>}
        </div>
        <div className="modal-footer">
          <button className="wfd-btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button className="wfd-btn wfd-btn-primary" onClick={submit} disabled={busy || !!request.error}>
            <Icon name="send" size={16} /> {busy ? 'Sending…' : 'Send'}
          </button>
        </div>
      </div>
    </div>
  )
}

SendEventDialog.propTypes = {
  stepRun: PropTypes.object.isRequired,
  onClose: PropTypes.func.isRequired,
  onSent: PropTypes.func.isRequired,
}

export default SendEventDialog

import { useState } from 'react'
import PropTypes from 'prop-types'
import aiFailureAnalysisService from '../../services/aiFailureAnalysisService'
import Icon from '../../components/Icon'
import Select from '../../components/Select'
import { getApiErrorMessage } from '../../utils/errorUtils'
import './FailureAnalysis.css'

/**
 * AI analysis of a failed execution. The user first sees exactly what would be sent, picks a connection and then sends it.
 * The answer is rendered as plain text: the model read untrusted logs, so its output is not treated as markup.
 */
function FailureAnalysis({ occurrenceId }) {
  const [preview, setPreview] = useState(null)
  const [connectionId, setConnectionId] = useState('')
  const [answer, setAnswer] = useState(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const firstMessage = (response, fallback) => response?.messages?.map(m => m.message).join(' ') || fallback

  const loadPreview = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await aiFailureAnalysisService.preview(occurrenceId)
      if (response?.isSuccess === false || !response?.data) {
        setError(firstMessage(response, 'The execution cannot be analysed.'))
        return
      }

      const connections = response.data.connections || []
      setPreview(response.data)
      setConnectionId(current => (connections.some(c => c.id === current) ? current : connections.length === 1 ? connections[0].id : ''))
    } catch (err) {
      setError(getApiErrorMessage(err, 'The execution cannot be analysed.'))
    } finally {
      setBusy(false)
    }
  }

  const send = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await aiFailureAnalysisService.analyze(occurrenceId, connectionId, preview.hash)
      if (response?.isSuccess === false || !response?.data) {
        setError(firstMessage(response, 'The analysis failed.'))
        return
      }

      setAnswer(response.data)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The analysis failed.'))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="ox-card">
      <div className="ox-card-head">
        <div className="ox-card-title"><Icon name="smart_toy" size={19} />Failure analysis</div>
        <div className="ox-spacer" />
        <button type="button" className="ox-btn" onClick={loadPreview} disabled={busy}>
          <Icon name="troubleshoot" size={18} />{preview ? 'Refresh what will be sent' : 'Analyze with AI'}
        </button>
      </div>

      {(preview || error) && (
        <div className="fa-body">
          {error && <p className="fa-error" role="alert">{error}</p>}

          {answer && (
            <>
              <div className="fa-answer">{answer.text}</div>
              <p className="fa-note">
                {answer.model} · {(answer.inputTokens ?? 0).toLocaleString()} input, {(answer.outputTokens ?? 0).toLocaleString()} output tokens.
                {answer.cutOff ? ' The answer was cut off at the token limit.' : ''} An AI answer can be wrong; check it against the logs.
              </p>
            </>
          )}

          {preview && (
            <>
              <p className="fa-note">
                This is everything that will be sent to the provider. Known secrets are replaced by their names; anything else in the logs or the job
                data is sent as it is.{preview.truncated ? ' Long parts are cut.' : ''} The provider may charge for the call.
              </p>
              <pre className="fa-sent" tabIndex={0} aria-label="Text that will be sent">{`${preview.systemPrompt}\n\n${preview.prompt}`}</pre>

              {preview.connections?.length > 0 ? (
                <div className="fa-row">
                  <Select className="form-input fa-select" value={connectionId} onChange={(e) => setConnectionId(e.target.value)} aria-label="AI connection">
                    <option value="">Choose a connection</option>
                    {preview.connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
                  </Select>
                  <button type="button" className="ox-btn" onClick={send} disabled={busy || !connectionId}>
                    <Icon name="send" size={18} />{busy ? 'Working…' : 'Send'}
                  </button>
                </div>
              ) : (
                <p className="fa-note">This project has no enabled AI connection.</p>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}

FailureAnalysis.propTypes = { occurrenceId: PropTypes.string.isRequired }

export default FailureAnalysis

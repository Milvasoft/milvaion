import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from './Icon'
import Select from './Select'
import { getApiErrorMessage } from '../utils/errorUtils'
import { formatNumber } from '../i18n/format'
import './AiSendCard.css'

/**
 * An AI call about data of the project. The user first sees exactly what would be sent, picks a connection and then sends it.
 * The answer is rendered as plain text: the model read untrusted data, so its output is not treated as markup.
 *
 * @param {() => Promise} onPreview Reads what would be sent.
 * @param {(preview, connectionId) => Promise} onSend Sends it.
 */
function AiSendCard({ title, action, onPreview, onSend }) {
  const { t } = useTranslation('components')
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
      const response = await onPreview()
      if (response?.isSuccess === false || !response?.data) {
        setError(firstMessage(response, t('aiSend.prepareFailed')))
        return
      }

      const connections = response.data.connections || []
      setPreview(response.data)
      setConnectionId(current => (connections.some(c => c.id === current) ? current : connections.length === 1 ? connections[0].id : ''))
    } catch (err) {
      setError(getApiErrorMessage(err, t('aiSend.prepareFailed')))
    } finally {
      setBusy(false)
    }
  }

  const send = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await onSend(preview, connectionId)
      if (response?.isSuccess === false || !response?.data) {
        setError(firstMessage(response, t('aiSend.callFailed')))
        return
      }

      setAnswer(response.data)
    } catch (err) {
      setError(getApiErrorMessage(err, t('aiSend.callFailed')))
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="fa-card">
      <div className="fa-head">
        <div className="fa-title"><Icon name="smart_toy" size={19} />{title}</div>
        <div className="fa-space" />
        <button type="button" className="fa-btn" onClick={loadPreview} disabled={busy}>
          <Icon name="troubleshoot" size={18} />{preview ? t('aiSend.refresh') : action}
        </button>
      </div>

      {(preview || error) && (
        <div className="fa-body">
          {error && <p className="fa-error" role="alert">{error}</p>}

          {answer && (
            <>
              <div className="fa-answer">{answer.text}</div>
              <p className="fa-note">
                {t(answer.cutOff ? 'aiSend.answerNoteCutOff' : 'aiSend.answerNote', {
                  model: answer.model,
                  input: formatNumber(answer.inputTokens ?? 0),
                  output: formatNumber(answer.outputTokens ?? 0),
                })}
              </p>
            </>
          )}

          {preview && (
            <>
              <p className="fa-note">
                {t(preview.truncated ? 'aiSend.previewNoteTruncated' : 'aiSend.previewNote')}
              </p>
              <pre className="fa-sent" tabIndex={0} aria-label={t('aiSend.sentText')}>{`${preview.systemPrompt}\n\n${preview.prompt}`}</pre>

              {preview.connections?.length > 0 ? (
                <div className="fa-row">
                  <Select className="form-input fa-select" value={connectionId} onChange={(e) => setConnectionId(e.target.value)} aria-label={t('aiSend.connection')}>
                    <option value="">{t('aiSend.chooseConnection')}</option>
                    {preview.connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
                  </Select>
                  <button type="button" className="fa-btn" onClick={send} disabled={busy || !connectionId}>
                    <Icon name="send" size={18} />{busy ? t('aiSend.working') : t('aiSend.send')}
                  </button>
                </div>
              ) : (
                <p className="fa-note">{t('aiSend.noConnection')}</p>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}

AiSendCard.propTypes = {
  title: PropTypes.string.isRequired,
  action: PropTypes.string.isRequired,
  onPreview: PropTypes.func.isRequired,
  onSend: PropTypes.func.isRequired
}

export default AiSendCard

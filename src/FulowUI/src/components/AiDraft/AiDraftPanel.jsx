import { useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import Icon from '../Icon'
import InfoTip from '../InfoTip'
import Select from '../Select'
import aiDraftService from '../../services/aiDraftService'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { formatNumber } from '../../i18n/format'
import './AiDraftPanel.css'

const messageOf = (response, fallback) => response?.messages?.map(m => m.message).filter(Boolean).join(' ') || fallback

/**
 * Drafting with AI, for any editor: the user writes what they want, sees exactly what will be sent, picks a connection
 * and sends it. The editor reads the draft (`onDraft`), adds the problems its own checks find and shows the draft as a
 * diff; the draft is applied only when the user accepts it, and never when it has problems. A draft with problems can
 * be sent back with them for a corrected one.
 *
 * @param {'workflow'|'fix'|'form'|'app'} kind What is drafted.
 * @param {() => string} getCurrent What is being edited, as the API takes it (YAML or JSON).
 * @param {(draft) => Promise<{ errors?: string[], summary?: import('react').ReactNode }>} onDraft Reads a draft.
 * @param {() => void} onAccept Applies the draft the editor holds.
 * @param {() => void} onDiscard Drops it.
 */
function AiDraftPanel({ kind, getCurrent, occurrenceId = null, stepKey = null, onDraft, onAccept, onDiscard, intro = null }) {
  const { t } = useTranslation('aiDraft')
  const [instruction, setInstruction] = useState('')
  const [request, setRequest] = useState(null)
  const [preview, setPreview] = useState(null)
  const [connectionId, setConnectionId] = useState('')
  const [result, setResult] = useState(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const fix = kind === 'fix'
  const kindValue = { workflow: 0, fix: 1, form: 2, app: 3 }[kind]

  const prepare = async (retry = null) => {
    const next = {
      kind: kindValue,
      instruction: instruction.trim() || null,
      current: getCurrent() || null,
      occurrenceId,
      stepKey,
      previousDraft: retry?.content ?? null,
      problems: retry?.errors ?? null,
    }

    setBusy(true)
    setError('')

    try {
      const response = await aiDraftService.preview(next)

      if (response?.isSuccess === false || !response?.data) {
        setError(messageOf(response, t('prepareFailed')))
        return
      }

      const connections = response.data.connections ?? []

      setRequest(next)
      setPreview(response.data)
      setConnectionId(current => (connections.some(c => c.id === current) ? current : connections.length === 1 ? connections[0].id : ''))
    } catch (err) {
      setError(getApiErrorMessage(err, t('prepareFailed')))
    } finally {
      setBusy(false)
    }
  }

  const send = async () => {
    setBusy(true)
    setError('')

    try {
      const response = await aiDraftService.draft(request, connectionId, preview.hash)

      if (response?.isSuccess === false || !response?.data) {
        setError(messageOf(response, t('callFailed')))
        return
      }

      const draft = response.data
      const read = draft.content ? await onDraft(draft) : {}
      const errors = [...(draft.errors ?? []), ...(read?.errors ?? [])]

      setResult({ ...draft, errors, summary: read?.summary ?? null })
      setPreview(null)
    } catch (err) {
      setError(getApiErrorMessage(err, t('callFailed')))
    } finally {
      setBusy(false)
    }
  }

  const discard = () => {
    setResult(null)
    onDiscard()
  }

  const accept = () => {
    setResult(null)
    setInstruction('')
    onAccept()
  }

  const canPrepare = fix || instruction.trim().length > 0

  return (
    <div className="aid-panel">
      {intro && <p className="aid-note">{intro}</p>}

      <div className="aid-field">
        <label htmlFor={`aid-instruction-${kind}`}>
          <InfoTip text={t(`hints.${fix ? 'fixNote' : 'instruction'}`)} />
          {t(fix ? 'fixNote' : `instruction.${kind}`)}
        </label>
        <textarea
          id={`aid-instruction-${kind}`}
          className="form-input aid-textarea"
          rows={fix ? 2 : 4}
          maxLength={4000}
          value={instruction}
          placeholder={t(`placeholder.${kind}`)}
          onChange={e => setInstruction(e.target.value)}
          disabled={busy}
        />
      </div>

      <div className="aid-row">
        <button type="button" className="aid-btn" onClick={() => prepare()} disabled={busy || !canPrepare}>
          <Icon name="visibility" size={17} />{preview ? t('refresh') : t('prepare')}
        </button>
      </div>

      {error && <p className="aid-error" role="alert">{error}</p>}

      {preview && (
        <div className="aid-preview">
          <p className="aid-note">{t(preview.truncated ? 'previewNoteTruncated' : 'previewNote')}</p>
          <details className="aid-sent">
            <summary>{t('sentText')}</summary>
            <pre tabIndex={0}>{`${preview.systemPrompt}\n\n${preview.prompt}`}</pre>
          </details>

          {preview.connections?.length > 0 ? (
            <div className="aid-row">
              <Select className="form-input aid-select" value={connectionId} onChange={e => setConnectionId(e.target.value)} aria-label={t('connection')}>
                <option value="">{t('chooseConnection')}</option>
                {preview.connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
              </Select>
              <button type="button" className="aid-btn aid-btn--primary" onClick={send} disabled={busy || !connectionId}>
                <Icon name={busy ? 'progress_activity' : 'auto_awesome'} size={17} />{busy ? t('working') : t('send')}
              </button>
            </div>
          ) : (
            <p className="aid-note">{t('noConnection')}</p>
          )}
        </div>
      )}

      {result && (
        <div className="aid-result">
          {result.explanation && <div className="aid-explanation">{result.explanation}</div>}

          {result.summary}

          {result.errors.length > 0 ? (
            <div className="aid-problems" role="alert">
              <div className="aid-problems-head"><Icon name="error" size={16} />{t('problems', { count: result.errors.length })}</div>
              <ul>{result.errors.map((problem, index) => <li key={index}>{problem}</li>)}</ul>
              {result.content && (
                <button type="button" className="aid-btn" onClick={() => prepare(result)} disabled={busy}>
                  <Icon name="build" size={17} />{t('askToCorrect')}
                </button>
              )}
            </div>
          ) : (
            <p className="aid-ok"><Icon name="check_circle" size={16} />{t('valid')}</p>
          )}

          <p className="aid-note">
            {t(result.cutOff ? 'answerNoteCutOff' : 'answerNote', {
              model: result.model,
              input: formatNumber(result.inputTokens ?? 0),
              output: formatNumber(result.outputTokens ?? 0),
            })}
          </p>

          <div className="aid-row aid-row--end">
            <button type="button" className="aid-btn" onClick={discard}>
              <Icon name="close" size={17} />{t('discard')}
            </button>
            <button type="button" className="aid-btn aid-btn--primary" onClick={accept} disabled={!result.content || result.errors.length > 0} title={result.errors.length > 0 ? t('acceptBlocked') : undefined}>
              <Icon name="check" size={17} />{t('accept')}
            </button>
          </div>
        </div>
      )}
    </div>
  )
}

AiDraftPanel.propTypes = {
  kind: PropTypes.oneOf(['workflow', 'fix', 'form', 'app']).isRequired,
  getCurrent: PropTypes.func.isRequired,
  occurrenceId: PropTypes.string,
  stepKey: PropTypes.string,
  onDraft: PropTypes.func.isRequired,
  onAccept: PropTypes.func.isRequired,
  onDiscard: PropTypes.func.isRequired,
  intro: PropTypes.node,
}

export default AiDraftPanel

/** A list of changes: what changed, and how, coloured like the canvas. */
export function AiChangeList({ items }) {
  const { t } = useTranslation('aiDraft')

  if (items.length === 0) return <p className="aid-note">{t('noChanges')}</p>

  return (
    <ul className="aid-changes">
      {items.map(item => (
        <li key={`${item.change}:${item.id}`} className={`aid-change aid-change--${item.change}`}>
          <span className="aid-change-tag">{t(`change.${item.change}`)}</span>
          <span className="aid-change-name">{item.label}</span>
        </li>
      ))}
    </ul>
  )
}

AiChangeList.propTypes = {
  items: PropTypes.arrayOf(PropTypes.shape({ id: PropTypes.string.isRequired, label: PropTypes.node, change: PropTypes.string.isRequired })).isRequired,
}

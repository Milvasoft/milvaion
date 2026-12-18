import { useState, useEffect, useCallback } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import occurrenceService from '../../services/occurrenceService'
import workflowService from '../../services/workflowService'
import Icon from '../../components/Icon'
import InfoTip from '../../components/InfoTip'
import { getApiErrorMessage } from '../../utils/errorUtils'
import { reportToTour } from '../../utils/tour'
import { formatDateTimeIntl } from '../../i18n/format'
import { formatSpan } from '../Workflows/workflowEvents'
import { KIND, checkpointState, eventPayloadProblem, pendingWait } from './durableHelpers'
import './DurableTimeline.css'

const KIND_ICON = { [KIND.step]: 'check_box', [KIND.sleep]: 'bedtime', [KIND.event]: 'notifications' }

/**
 * What the durable code of an occurrence recorded (StepAsync, SleepAsync, WaitForEventAsync), and while it is suspended
 * at a wait, the event it waits for, sent from a panel on the right. Shows nothing for an occurrence whose code made no
 * durable call.
 */
function DurableTimeline({ occurrenceId, status, onChanged }) {
  const { t } = useTranslation('executions')
  const [timeline, setTimeline] = useState(null)
  const [expanded, setExpanded] = useState(null)
  const [panel, setPanel] = useState(null)
  const [sending, setSending] = useState(false)
  const [panelError, setPanelError] = useState(null)
  const [sentNote, setSentNote] = useState(null)

  const load = useCallback(async () => {
    try {
      const response = await occurrenceService.getDurableTimeline(occurrenceId)
      setTimeline(response?.data ?? null)
    } catch {
      // The page works without it.
      setTimeline(null)
    }
  }, [occurrenceId])

  // Again whenever the status changes: a suspension or a resume changes the checkpoints.
  useEffect(() => { load() }, [load, status])

  if (!timeline) return null

  const wait = pendingWait(timeline)
  const suspended = status === 8 && timeline.suspended
  const checkpoints = timeline.checkpoints ?? []

  const openPanel = () => {
    setPanelError(null)
    setPanel({ eventName: wait?.name ?? timeline.waitEvent ?? '', correlation: wait?.correlation ?? timeline.waitCorrelation ?? '', payload: '' })
  }

  const closePanel = () => { if (!sending) setPanel(null) }

  const send = async () => {
    const problem = !panel.eventName.trim() ? t('durable.send.nameRequired') : eventPayloadProblem(panel.payload)

    if (problem) {
      setPanelError(problem)
      return
    }

    setSending(true)
    setPanelError(null)

    try {
      const response = await workflowService.sendEvent({
        eventName: panel.eventName.trim(),
        correlation: panel.correlation.trim() || null,
        payload: panel.payload.trim() ? JSON.parse(panel.payload) : null,
      })

      if (response?.isSuccess === false) {
        setPanelError(response.messages?.[0]?.message || t('durable.send.failed'))
        return
      }

      reportToTour('event sent')
      setSentNote(response?.messages?.[0]?.message || t('durable.send.sent'))
      setPanel(null)
      await load()
      onChanged?.()
    } catch (err) {
      setPanelError(getApiErrorMessage(err, t('durable.send.failed')))
    } finally {
      setSending(false)
    }
  }

  const waitText = () => {
    if (!suspended) return null

    const until = timeline.suspendedUntil ? new Date(timeline.suspendedUntil) : null
    const left = until ? until.getTime() - Date.now() : null

    if (wait) {
      return left != null && left > 0
        ? t('durable.waitsForEventUntil', { name: wait.name, span: formatSpan(left) })
        : t('durable.waitsForEvent', { name: wait.name })
    }

    return left != null && left > 0 ? t('durable.sleepsFor', { span: formatSpan(left) }) : t('durable.resuming')
  }

  return (
    <section className="ov-card dur">
      <div className="ov-card-h">
        <h3>
          <Icon name="history" size={18} />
          <span>{t('durable.title')}</span>
          <InfoTip text={t('durable.hint')} />
        </h3>
        <span className="ov-muted ov-small">
          {t('durable.runs', { count: timeline.resume + 1 })}
        </span>
      </div>

      {suspended && (
        <div className="dur-wait">
          <Icon name={wait ? 'notifications_paused' : 'bedtime'} size={18} />
          <span>{waitText()}</span>
          {wait && (
            <button type="button" className="dtl-btn dtl-btn--primary ov-sm" data-tour="executions.send-event" onClick={openPanel}>
              <Icon name="send" size={15} />{t('durable.send.button')}
            </button>
          )}
        </div>
      )}

      {sentNote && <p className="dur-note"><Icon name="check_circle" size={16} />{sentNote}</p>}

      {checkpoints.length === 0
        ? <p className="ov-card-b ov-muted">{t('durable.empty')}</p>
        : (
          <ol className="dur-list">
            {checkpoints.map(checkpoint => {
              const state = checkpointState(checkpoint)
              const open = expanded === checkpoint.seq

              return (
                <li key={checkpoint.seq} className={`dur-item is-${state}`}>
                  <span className="dur-ico"><Icon name={KIND_ICON[checkpoint.kind] ?? 'radio_button_unchecked'} size={16} /></span>
                  <div className="dur-body">
                    <div className="dur-head">
                      <span className="ov-mono dur-seq">#{checkpoint.seq}</span>
                      <span className="dur-name">{checkpoint.kind === KIND.sleep ? t('durable.kind.sleep') : checkpoint.name}</span>
                      <span className={`dur-state is-${state}`}>{t(`durable.state.${state}`)}</span>
                      {checkpoint.result != null && checkpoint.result !== '' && (
                        <button type="button" className="dur-toggle" onClick={() => setExpanded(open ? null : checkpoint.seq)} aria-expanded={open}>
                          <Icon name={open ? 'expand_less' : 'expand_more'} size={16} />{t('durable.result')}
                        </button>
                      )}
                    </div>
                    <div className="dur-meta ov-muted ov-small">
                      {t(`durable.kind.${checkpoint.kind === KIND.step ? 'step' : checkpoint.kind === KIND.sleep ? 'sleep' : 'event'}`)}
                      {checkpoint.correlation && <> · <span className="ov-mono">{checkpoint.correlation}</span></>}
                      {checkpoint.createdAt && <> · {formatDateTimeIntl(checkpoint.createdAt)}</>}
                      {checkpoint.until && !checkpoint.done && <> · {t('durable.until', { time: formatDateTimeIntl(checkpoint.until) })}</>}
                    </div>
                    {open && <pre className="dur-result ov-mono">{checkpoint.result}</pre>}
                  </div>
                </li>
              )
            })}
          </ol>
        )}

      {panel && (
        <div className="dur-panel-overlay" onClick={(e) => { if (e.target === e.currentTarget) closePanel() }}>
          <aside className="dur-panel" role="dialog" aria-modal="true" aria-labelledby="durPanelTitle">
            <div className="form-modal-header">
              <h2 id="durPanelTitle">{t('durable.send.title')}</h2>
              <button className="modal-close-btn" onClick={closePanel} aria-label={t('common:actions.close')}>
                <Icon name="close" size={20} />
              </button>
            </div>

            <div className="form-modal-body" data-tour-scope="executions.event-form">
              {panelError && <div className="form-error" role="alert"><Icon name="error" size={16} /><span>{panelError}</span></div>}

              <div className="form-group">
                <label htmlFor="durEventName"><InfoTip text={t('durable.send.nameHint')} />{t('durable.send.name')} *</label>
                <input id="durEventName" type="text" className="form-input ov-mono" value={panel.eventName} maxLength={100} autoComplete="off" spellCheck={false}
                  onChange={e => setPanel(p => ({ ...p, eventName: e.target.value }))} />
              </div>

              <div className="form-group">
                <label htmlFor="durCorrelation"><InfoTip text={t('durable.send.correlationHint')} />{t('durable.send.correlation')}</label>
                <input id="durCorrelation" type="text" className="form-input ov-mono" value={panel.correlation} maxLength={200} autoComplete="off" spellCheck={false}
                  onChange={e => setPanel(p => ({ ...p, correlation: e.target.value }))} />
              </div>

              <div className="form-group">
                <label htmlFor="durPayload"><InfoTip text={t('durable.send.payloadHint')} />{t('durable.send.payload')}</label>
                <textarea id="durPayload" className="form-input ov-mono" rows={8} spellCheck={false} placeholder={'{\n  "approved": true\n}'}
                  value={panel.payload} onChange={e => setPanel(p => ({ ...p, payload: e.target.value }))} />
              </div>

              <div className="dur-help">
                <Icon name="lightbulb" size={16} />
                <span>{t('durable.send.help')}</span>
              </div>
            </div>

            <div className="form-modal-footer">
              <button className="btn-cancel" onClick={closePanel} disabled={sending}>{t('common:actions.cancel')}</button>
              <button className="btn-submit" data-tour="executions.event-submit" onClick={send} disabled={sending}>
                {sending ? t('durable.send.sending') : t('durable.send.button')}
              </button>
            </div>
          </aside>
        </div>
      )}
    </section>
  )
}

DurableTimeline.propTypes = {
  occurrenceId: PropTypes.string.isRequired,
  status: PropTypes.number,
  onChanged: PropTypes.func,
}

export default DurableTimeline

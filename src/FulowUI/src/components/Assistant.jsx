import { useState, useEffect, useRef, useCallback } from 'react'
import PropTypes from 'prop-types'
import { Trans, useTranslation } from 'react-i18next'
import assistantService from '../services/assistantService'
import Icon from './Icon'
import Select from './Select'
import { getApiErrorMessage } from '../utils/errorUtils'
import { formatDateTimeIntl } from '../i18n/format'
import { diffLines, visible } from '../utils/assistantText'
import { useNavigate } from 'react-router-dom'
import appService from '../services/appService'
import { ChartBlock, KvBlock, TableBlock } from '../pages/Apps/AppView'
import './Assistant.css'

// AiToolCallStatus on the API.
// `name` is the CSS modifier; `key` names the label under toolStatus.
const STATUS = {
  0: { icon: 'schedule', name: 'queued', key: 'queued' },
  1: { icon: 'help', name: 'waits-for-you', key: 'waitsForYou' },
  2: { icon: 'progress_activity', name: 'running', key: 'running' },
  3: { icon: 'check_circle', name: 'done', key: 'done' },
  4: { icon: 'error', name: 'failed', key: 'failed' },
  5: { icon: 'block', name: 'refused', key: 'refused' },
  6: { icon: 'do_not_disturb_on', name: 'not-run', key: 'notRun' }
}

const AWAITING = 1

// Reasons a turn ended that are worth a note, keyed by the reason the API sends.
const DONE_NOTES = {
  max_tokens: 'doneNotes.maxTokens',
  turns: 'doneNotes.turns'
}

// Prompts offered on an empty conversation; each key has a label and the text it puts in the box.
const STARTS = ['draftJob', 'draftWorkflow', 'failedToday']

const SIGN = { kept: ' ', removed: '-', added: '+' }

function Changes({ changes }) {
  const { t } = useTranslation('assistant')

  if (changes.length === 0) return <p>{t('confirm.noChanges')}</p>

  return changes.map(change => (
    <div key={change.field} className="as-change">
      <b>{visible(change.field)}</b>
      <div className="as-diff">
        {diffLines(visible(change.before), visible(change.after)).map((line, index) => (
          <div key={index} className={`is-${line.kind}`}><span aria-label={line.kind}>{SIGN[line.kind]}</span>{line.text}</div>
        ))}
      </div>
    </div>
  ))
}

Changes.propTypes = { changes: PropTypes.array.isRequired }

function ToolCall({ call, onDecide, busy }) {
  const { t } = useTranslation('assistant')
  const status = STATUS[call.status] || STATUS[0]

  if (call.status !== AWAITING) {
    return (
      <div className={`as-tool is-${status.name}`}>
        <Icon name={status.icon} size={16} className={call.status === 2 ? 'mv-spin' : ''} />
        <span><Trans t={t} i18nKey={`toolStatus.${status.key}`} values={{ tool: visible(call.tool) }} components={{ b: <b /> }} /></span>
      </div>
    )
  }

  return (
    <div className="as-confirm" role="group" aria-label={t('confirm.label', { tool: call.tool })}>
      <div className="as-confirm-title"><Icon name="gpp_maybe" size={18} /><span><Trans t={t} i18nKey="confirm.title" values={{ tool: visible(call.tool) }} components={{ b: <b /> }} /></span></div>
      {call.changes && <Changes changes={call.changes} />}
      {call.changes ? (
        <details open><summary>{t('confirm.arguments')}</summary><pre>{visible(call.arguments)}</pre></details>
      ) : (
        <pre>{visible(call.arguments)}</pre>
      )}
      <p>{t('confirm.warning')}</p>
      <div className="as-confirm-actions">
        <button type="button" className="as-btn" onClick={() => onDecide(call, false)} disabled={busy}>{t('confirm.refuse')}</button>
        <button type="button" className="as-btn is-primary" onClick={() => onDecide(call, true)} disabled={busy}>{t('confirm.run')}</button>
      </div>
    </div>
  )
}

ToolCall.propTypes = { call: PropTypes.object.isRequired, onDecide: PropTypes.func.isRequired, busy: PropTypes.bool.isRequired }

// The part of the data a dot path names, as an app component reads it.
const walk = (data, path) => (path ? path.split('.').reduce((node, key) => (node == null ? node : node[key]), data) : data)

/** Data the assistant showed, drawn like an app component, with a way to pin it to an app where it stays live. */
function ResultCard({ result }) {
  const { t } = useTranslation('assistant')
  const navigate = useNavigate()
  const [apps, setApps] = useState(null)
  const [appId, setAppId] = useState('')
  const data = walk(result.data, result.path)
  const component = { columns: [], chartType: result.chartType || 'bar', xField: result.xField || '', yFields: result.yFields || [], autoHeight: true }

  const choose = () => {
    appService.getAll({ rowCount: 200 })
      .then(r => {
        const list = r?.data?.data ?? r?.data ?? []
        setApps(list)
        setAppId(list[0]?.id ?? '')
      })
      .catch(() => setApps([]))
  }

  const pin = () => {
    navigate(`/apps/${appId}`, { state: { pin: { ...result, data: undefined } } })
  }

  return (
    <div className="as-result">
      <b>{result.title}</b>
      <div className="as-result-body">
        {result.kind === 'chart' ? <ChartBlock component={component} data={data} /> : result.kind === 'kv' ? <KvBlock data={data} /> : <TableBlock component={component} data={data} />}
      </div>
      {apps === null ? (
        <button type="button" className="as-btn" onClick={choose}><Icon name="push_pin" size={16} />{t('pinToApp')}</button>
      ) : apps.length === 0 ? (
        <p className="as-note">{t('noApps')}</p>
      ) : (
        <div className="as-compose">
          <Select className="form-input" value={appId} onChange={(e) => setAppId(e.target.value)} aria-label={t('chooseApp')}>
            {apps.map(app => <option key={app.id} value={app.id}>{app.name}</option>)}
          </Select>
          <button type="button" className="as-btn is-primary" onClick={pin} disabled={!appId}><Icon name="push_pin" size={16} />{t('pin')}</button>
        </div>
      )}
    </div>
  )
}

ResultCard.propTypes = { result: PropTypes.object.isRequired }

/** The page the user is on, as its path and title: the assistant reads "this job" from it. */
const currentPage = () => `${window.location.pathname}${window.location.search} — ${document.title}`.slice(0, 300)

// Widths of the dock the user can drag it to.
export const DOCK_MIN = 360
export const DOCK_MAX = 640

/**
 * The assistant. Docked next to the sidebar (`variant="dock"`) it pushes the page aside; on its own page
 * (`variant="page"`) it lists the conversations beside the open one. Answers are rendered as plain text: the model reads
 * untrusted data, so its output is never treated as markup and cannot load anything.
 */
function Assistant({ variant = 'dock', conversationId: requestedId = null, onClose, width, onResize, onNavigate }) {
  const { t } = useTranslation('assistant')
  const navigate = useNavigate()
  const isPage = variant === 'page'
  const [settings, setSettings] = useState(null)
  const [showHistory, setShowHistory] = useState(false)
  const [conversations, setConversations] = useState([])
  const [conversationId, setConversationId] = useState(null)
  const [connectionId, setConnectionId] = useState('')
  const [messages, setMessages] = useState([])
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const [resizing, setResizing] = useState(false)
  const abortRef = useRef(null)
  const listRef = useRef(null)
  const inputRef = useRef(null)

  const loadSettings = useCallback(() => (
    assistantService.getSettings().then(response => {
      const data = response?.data
      if (!data) return

      const connections = data.connections || []
      setSettings(data)
      setConnectionId(current => (connections.some(c => c.id === current) ? current : connections[0]?.id ?? ''))
    })
  ), [])

  useEffect(() => {
    loadSettings().catch(() => setSettings(null))
    inputRef.current?.focus()

    return () => abortRef.current?.abort()
  }, [loadSettings])

  useEffect(() => {
    if (listRef.current) listRef.current.scrollTop = listRef.current.scrollHeight
  }, [messages, note, error])

  const loadConversations = useCallback(() => {
    assistantService.getConversations().then(response => setConversations(response?.data || [])).catch(() => setConversations([]))
  }, [])

  useEffect(() => {
    if (isPage) loadConversations()
  }, [isPage, loadConversations])

  const conversationIdRef = useRef(null)
  useEffect(() => { conversationIdRef.current = conversationId }, [conversationId])

  // A page the assistant opened: the dock goes on beside it; from the assistant's own page the conversation moves into
  // the dock, so it stays in view on the page it opened.
  const openPage = useCallback((path) => {
    if (isPage) onNavigate?.(conversationIdRef.current)
    navigate(path)
  }, [isPage, navigate, onNavigate])

  const apply = useCallback((event) => {
    if (event.type === 'conversation') {
      setConversationId(event.conversationId)
      if (isPage) window.history.replaceState(window.history.state, '', `/assistant/${event.conversationId}`)
    } else if (event.type === 'error') setError(event.text)
    // A note of this turn (the conversation was summarized) stays unless the end of the turn has one of its own.
    else if (event.type === 'done') setNote(note => (DONE_NOTES[event.reason] ? t(DONE_NOTES[event.reason]) : note))
    else if (event.type === 'summary') setNote(t('doneNotes.summarized'))
    // What the pre-layer understood goes under the user's message; its question waits for an answer.
    else if (event.type === 'refined') {
      setMessages(list => {
        const at = list.map(m => m.role).lastIndexOf(0)
        return at < 0 ? list : list.map((m, i) => (i === at ? { ...m, understood: event.text, intent: event.reason } : m))
      })
    } else if (event.type === 'result') {
      let result = null
      try { result = JSON.parse(event.text) } catch { /* not drawn */ }
      if (result) {
        setMessages(list => {
          const last = list[list.length - 1]
          return last?.role === 1
            ? [...list.slice(0, -1), { ...last, results: [...(last.results || []), result] }]
            : [...list, { role: 1, text: '', toolCalls: [], results: [result] }]
        })
      }
    } else if (event.type === 'clarify') setMessages(list => [...list, { role: 1, text: event.text, toolCalls: [], options: event.options || [] }])
    else if (event.type === 'ui' && event.reason === 'navigate' && typeof event.text === 'string' && event.text.startsWith('/') && !event.text.startsWith('//')) openPage(event.text)
    else if (event.type === 'text') {
      setMessages(list => {
        const last = list[list.length - 1]
        // Text after tool calls is a new message.
        return last?.role === 1 && last.toolCalls.length === 0
          ? [...list.slice(0, -1), { ...last, text: last.text + event.text }]
          : [...list, { role: 1, text: event.text, toolCalls: [] }]
      })
    } else if (event.type === 'tool' || event.type === 'confirm') {
      setMessages(list => {
        const at = list.findIndex(m => m.toolCalls.some(c => c.id === event.call.id))
        if (at >= 0) return list.map((m, i) => (i === at ? { ...m, toolCalls: m.toolCalls.map(c => (c.id === event.call.id ? event.call : c)) } : m))

        const last = list[list.length - 1]
        return last?.role === 1
          ? [...list.slice(0, -1), { ...last, toolCalls: [...last.toolCalls, event.call] }]
          : [...list, { role: 1, text: '', toolCalls: [event.call] }]
      })
    }
  }, [t, isPage, openPage])

  const run = async (start) => {
    const controller = new AbortController()
    abortRef.current = controller
    setShowHistory(false)
    setBusy(true)
    setError('')
    setNote('')

    try {
      for await (const event of start(controller.signal)) {
        if (abortRef.current !== controller) return
        apply(event)
      }
    } catch (err) {
      // Aborted by opening another conversation: that one was not stopped.
      if (controller.signal.aborted) { if (abortRef.current === controller) setNote(t('stopped')) }
      else setError(err.message || t('errors.failed'))
    } finally {
      if (abortRef.current === controller) setBusy(false)
      if (isPage) loadConversations()
    }
  }

  // Ends a running answer for good: nothing that still arrives belongs to what is shown next.
  const leave = () => {
    abortRef.current?.abort()
    abortRef.current = null
    setBusy(false)
  }

  const send = (answer) => {
    const value = (typeof answer === 'string' ? answer : text).trim()
    if (!value || busy || !connectionId) return

    if (typeof answer !== 'string') setText('')
    // Whatever still waited for a decision is dropped by the server.
    setMessages(list => [
      ...list.map(m => ({ ...m, toolCalls: m.toolCalls.map(c => (c.status === AWAITING ? { ...c, status: 6 } : c)) })),
      { role: 0, text: value, toolCalls: [] }
    ])
    run(signal => assistantService.send({ conversationId, connectionId, text: value, page: currentPage() }, signal))
  }

  const decide = (call, approve) => {
    run(signal => assistantService.decide({ conversationId, connectionId, callId: call.id, hash: call.hash, approve }, signal))
  }

  const startNew = () => {
    leave()
    setConversationId(null)
    setMessages([])
    setNote('')
    setError('')
    setShowHistory(false)
    if (isPage) window.history.replaceState(window.history.state, '', '/assistant')
    inputRef.current?.focus()
  }

  const openConversation = useCallback(async (id) => {
    abortRef.current?.abort()
    abortRef.current = null
    setBusy(false)
    try {
      const response = await assistantService.getConversation(id)
      setConversationId(id)
      setMessages(response?.data?.messages || [])
      setNote('')
      setError('')
      setShowHistory(false)
      if (isPage) window.history.replaceState(window.history.state, '', `/assistant/${id}`)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.openFailed')))
    }
  }, [isPage, t])

  // A conversation asked for from outside: the address of the page, or the page handing it to the dock.
  useEffect(() => {
    if (requestedId) openConversation(requestedId)
  }, [requestedId, openConversation])

  const deleteConversation = async (id) => {
    try {
      await assistantService.deleteConversation(id)
      if (id === conversationId) startNew()
      loadConversations()
      if (!isPage) setShowHistory(true)
    } catch (err) {
      setError(getApiErrorMessage(err, t('errors.deleteFailed')))
    }
  }

  // Dragging the right edge sets the dock's width, within bounds; the page follows.
  const startResize = (event) => {
    if (!onResize) return
    event.preventDefault()
    const startX = event.clientX
    const startWidth = width
    setResizing(true)

    const move = (e) => onResize(Math.min(DOCK_MAX, Math.max(DOCK_MIN, startWidth + e.clientX - startX)))
    const up = () => {
      setResizing(false)
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', up)
    }

    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', up)
  }

  const resizeWithKeys = (event) => {
    if (!onResize) return
    if (event.key === 'ArrowLeft') onResize(Math.max(DOCK_MIN, width - 20))
    else if (event.key === 'ArrowRight') onResize(Math.min(DOCK_MAX, width + 20))
  }

  if (!settings) return isPage ? <p className="as-note">{t('errors.notAllowed')}</p> : null

  const history = (
    <div className="as-list">
      {conversations.length === 0 && <p className="as-note">{t('noConversations')}</p>}
      {conversations.map(c => (
        <div key={c.id} className={`as-history${c.id === conversationId ? ' is-current' : ''}`}>
          <button type="button" className="as-history-open" onClick={() => openConversation(c.id)}>
            <span>{c.title}</span>
            <small>{formatDateTimeIntl(c.updatedAt)}</small>
          </button>
          <button type="button" className="as-icon" onClick={() => deleteConversation(c.id)} title={t('common:actions.delete')} aria-label={t('deleteConversation', { title: c.title })}><Icon name="delete" size={18} /></button>
        </div>
      ))}
    </div>
  )

  const panel = (
    <section className={`as-panel${isPage ? '' : ' as-dock'}`} aria-label={t('title')}>
      <header className="as-head">
        <Icon name="smart_toy" size={20} />
        <b>{t('title')}</b>
        <div className="as-space" />
        <button type="button" className="as-icon" onClick={startNew} title={t('newConversation')} aria-label={t('newConversation')}><Icon name="add_comment" size={18} /></button>
        {!isPage && (
          <>
            <button type="button" className="as-icon" onClick={() => { loadConversations(); setShowHistory(v => !v) }} title={t('conversations')} aria-label={t('conversations')} aria-pressed={showHistory}><Icon name="history" size={18} /></button>
            <button type="button" className="as-icon" onClick={() => { navigate(conversationId ? `/assistant/${conversationId}` : '/assistant'); onClose?.() }} title={t('openPage')} aria-label={t('openPage')}><Icon name="open_in_full" size={18} /></button>
            <button type="button" className="as-icon" onClick={onClose} title={t('closeShortcut')} aria-label={t('common:actions.close')}><Icon name="close" size={18} /></button>
          </>
        )}
      </header>

      {showHistory ? history : (
        <div className="as-list" ref={listRef} aria-live="polite">
          {messages.length === 0 && <p className="as-note">{t('intro')}</p>}
          {messages.length === 0 && (
            <div className="as-starts">
              {STARTS.map(start => <button key={start} type="button" className="as-btn" onClick={() => setText(t(`starts.${start}.text`))}>{t(`starts.${start}.label`)}</button>)}
            </div>
          )}
          {messages.map((message, index) => (
            <div key={index} className={`as-message is-${message.role === 0 ? 'user' : 'assistant'}`}>
              {message.text && <div className="as-text">{message.text}</div>}
              {message.understood && (
                <details className="as-understood" open={message.intent === 'build'}>
                  <summary>{t('understood')}</summary>
                  <p>{message.understood}</p>
                </details>
              )}
              {message.options?.length > 0 && index === messages.length - 1 && (
                <div className="as-starts" role="group" aria-label={t('answers')}>
                  {message.options.map(option => <button key={option} type="button" className="as-btn" onClick={() => send(option)} disabled={busy}>{option}</button>)}
                </div>
              )}
              {message.toolCalls.map(call => <ToolCall key={call.id} call={call} onDecide={decide} busy={busy} />)}
              {message.results?.map((result, i) => <ResultCard key={i} result={result} />)}
            </div>
          ))}
          {busy && <p className="as-note"><Icon name="progress_activity" size={16} className="mv-spin" /> {t('working')}</p>}
          {note && <p className="as-note">{note}</p>}
          {error && <p className="as-error" role="alert">{error}</p>}
        </div>
      )}

      <footer className="as-foot">
        {settings.connections.length === 0 ? (
          <p className="as-note">{t('noConnection')}</p>
        ) : (
          <>
            <Select className="form-input" value={connectionId} onChange={(e) => setConnectionId(e.target.value)} aria-label={t('connection')} disabled={busy}>
              {settings.connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
            </Select>
            <div className="as-compose">
              <textarea
                ref={inputRef}
                value={text}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send() } }}
                placeholder={t('placeholder')}
                aria-label={t('message')}
                rows={2}
                maxLength={settings.maxMessageLength}
              />
              {busy
                ? <button type="button" className="as-btn" onClick={() => abortRef.current?.abort()}><Icon name="stop" size={18} />{t('common:actions.stop')}</button>
                : <button type="button" className="as-btn is-primary" onClick={send} disabled={!text.trim()} aria-label={t('send')}><Icon name="send" size={18} /></button>}
            </div>
          </>
        )}
      </footer>

      {!isPage && onResize && (
        <div
          className={`as-resize${resizing ? ' is-active' : ''}`}
          role="separator"
          aria-orientation="vertical"
          aria-label={t('resize')}
          aria-valuemin={DOCK_MIN}
          aria-valuemax={DOCK_MAX}
          aria-valuenow={width}
          tabIndex={0}
          onPointerDown={startResize}
          onKeyDown={resizeWithKeys}
        />
      )}
    </section>
  )

  if (!isPage) return panel

  return (
    <div className="as-page">
      <aside className="as-page-side" aria-label={t('conversations')}>
        <header className="as-head"><Icon name="history" size={20} /><b>{t('conversations')}</b></header>
        {history}
      </aside>
      {panel}
    </div>
  )
}

Assistant.propTypes = {
  variant: PropTypes.oneOf(['dock', 'page']),
  conversationId: PropTypes.string,
  onClose: PropTypes.func,
  width: PropTypes.number,
  onResize: PropTypes.func,
  onNavigate: PropTypes.func
}

export default Assistant

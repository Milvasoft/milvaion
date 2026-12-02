import { useState, useEffect, useRef, useCallback } from 'react'
import PropTypes from 'prop-types'
import assistantService from '../services/assistantService'
import Icon from './Icon'
import Select from './Select'
import { getApiErrorMessage } from '../utils/errorUtils'
import './Assistant.css'

// AiToolCallStatus on the API.
const STATUS = {
  0: { icon: 'schedule', label: 'queued' },
  1: { icon: 'help', label: 'waits for you' },
  2: { icon: 'progress_activity', label: 'running' },
  3: { icon: 'check_circle', label: 'done' },
  4: { icon: 'error', label: 'failed' },
  5: { icon: 'block', label: 'refused' },
  6: { icon: 'do_not_disturb_on', label: 'not run' }
}

const AWAITING = 1

const DONE_NOTES = {
  max_tokens: 'The answer was cut off at the token limit.',
  turns: 'The assistant reached its limit of steps. Write to let it go on.'
}

/** Control and formatting characters can hide or reorder text, so they are shown as escapes. */
const visible = (text) => (text || '').replace(/[\p{Cf}\p{Co}\p{Cn}\p{Zl}\p{Zp}]|(?![\n\t])\p{Cc}/gu, c => `\\u{${c.codePointAt(0).toString(16)}}`)

function ToolCall({ call, onDecide, busy }) {
  const status = STATUS[call.status] || STATUS[0]

  if (call.status !== AWAITING) {
    return (
      <div className={`as-tool is-${status.label.replace(/ /g, '-')}`}>
        <Icon name={status.icon} size={16} className={call.status === 2 ? 'mv-spin' : ''} />
        <span><b>{visible(call.tool)}</b> {status.label}</span>
      </div>
    )
  }

  return (
    <div className="as-confirm" role="group" aria-label={`Confirm ${call.tool}`}>
      <div className="as-confirm-title"><Icon name="gpp_maybe" size={18} /><span>The assistant wants to run <b>{visible(call.tool)}</b></span></div>
      <pre>{visible(call.arguments)}</pre>
      <p>Exactly this runs, once, with your permissions. The request may come from text in a job or a log, so check it.</p>
      <div className="as-confirm-actions">
        <button type="button" className="as-btn" onClick={() => onDecide(call, false)} disabled={busy}>Refuse</button>
        <button type="button" className="as-btn is-primary" onClick={() => onDecide(call, true)} disabled={busy}>Run it</button>
      </div>
    </div>
  )
}

ToolCall.propTypes = { call: PropTypes.object.isRequired, onDecide: PropTypes.func.isRequired, busy: PropTypes.bool.isRequired }

/**
 * The assistant, on every page. Answers are rendered as plain text: the model reads untrusted data, so its output is
 * never treated as markup and cannot load anything.
 */
function Assistant() {
  const [settings, setSettings] = useState(null)
  const [open, setOpen] = useState(false)
  const [showHistory, setShowHistory] = useState(false)
  const [conversations, setConversations] = useState([])
  const [conversationId, setConversationId] = useState(null)
  const [connectionId, setConnectionId] = useState('')
  const [messages, setMessages] = useState([])
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const abortRef = useRef(null)
  const listRef = useRef(null)

  useEffect(() => {
    // Without the permission the panel is not there.
    assistantService.getSettings()
      .then(response => {
        const data = response?.data
        if (!data) return
        setSettings(data)
        if (data.connections?.length > 0) setConnectionId(data.connections[0].id)
      })
      .catch(() => setSettings(null))

    return () => abortRef.current?.abort()
  }, [])

  useEffect(() => {
    if (listRef.current) listRef.current.scrollTop = listRef.current.scrollHeight
  }, [messages, note, error, open])

  const loadConversations = useCallback(() => {
    assistantService.getConversations().then(response => setConversations(response?.data || [])).catch(() => setConversations([]))
  }, [])

  const apply = useCallback((event) => {
    if (event.type === 'conversation') setConversationId(event.conversationId)
    else if (event.type === 'error') setError(event.text)
    else if (event.type === 'done') setNote(DONE_NOTES[event.reason] || '')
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
  }, [])

  const run = async (start) => {
    const controller = new AbortController()
    abortRef.current = controller
    setBusy(true)
    setError('')
    setNote('')

    try {
      for await (const event of start(controller.signal)) apply(event)
    } catch (err) {
      if (controller.signal.aborted) setNote('Stopped.')
      else setError(err.message || 'The assistant failed.')
    } finally {
      setBusy(false)
    }
  }

  const send = () => {
    const value = text.trim()
    if (!value || busy || !connectionId) return

    setText('')
    // Whatever still waited for a decision is dropped by the server.
    setMessages(list => [
      ...list.map(m => ({ ...m, toolCalls: m.toolCalls.map(c => (c.status === AWAITING ? { ...c, status: 6 } : c)) })),
      { role: 0, text: value, toolCalls: [] }
    ])
    run(signal => assistantService.send({ conversationId, connectionId, text: value }, signal))
  }

  const decide = (call, approve) => {
    run(signal => assistantService.decide({ conversationId, connectionId, callId: call.id, hash: call.hash, approve }, signal))
  }

  const startNew = () => {
    abortRef.current?.abort()
    setConversationId(null)
    setMessages([])
    setNote('')
    setError('')
    setShowHistory(false)
  }

  const openConversation = async (id) => {
    abortRef.current?.abort()
    try {
      const response = await assistantService.getConversation(id)
      setConversationId(id)
      setMessages(response?.data?.messages || [])
      setNote('')
      setError('')
      setShowHistory(false)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The conversation could not be opened.'))
    }
  }

  const deleteConversation = async (id) => {
    try {
      await assistantService.deleteConversation(id)
      if (id === conversationId) startNew()
      loadConversations()
      setShowHistory(true)
    } catch (err) {
      setError(getApiErrorMessage(err, 'The conversation could not be deleted.'))
    }
  }

  if (!settings) return null

  if (!open) {
    return (
      <button type="button" className="as-open" onClick={() => setOpen(true)} title="Assistant" aria-label="Open the assistant">
        <Icon name="smart_toy" size={24} />
      </button>
    )
  }

  return (
    <aside className="as-panel" aria-label="Assistant">
      <header className="as-head">
        <Icon name="smart_toy" size={20} />
        <b>Assistant</b>
        <div className="as-space" />
        <button type="button" className="as-icon" onClick={startNew} title="New conversation" aria-label="New conversation"><Icon name="add_comment" size={18} /></button>
        <button type="button" className="as-icon" onClick={() => { loadConversations(); setShowHistory(v => !v) }} title="Conversations" aria-label="Conversations" aria-pressed={showHistory}><Icon name="history" size={18} /></button>
        <button type="button" className="as-icon" onClick={() => setOpen(false)} title="Close" aria-label="Close"><Icon name="close" size={18} /></button>
      </header>

      {showHistory ? (
        <div className="as-list">
          {conversations.length === 0 && <p className="as-note">No conversations in this project.</p>}
          {conversations.map(c => (
            <div key={c.id} className="as-history">
              <button type="button" className="as-history-open" onClick={() => openConversation(c.id)}>
                <span>{c.title}</span>
                <small>{new Date(c.updatedAt).toLocaleString()}</small>
              </button>
              <button type="button" className="as-icon" onClick={() => deleteConversation(c.id)} title="Delete" aria-label={`Delete ${c.title}`}><Icon name="delete" size={18} /></button>
            </div>
          ))}
        </div>
      ) : (
        <div className="as-list" ref={listRef} aria-live="polite">
          {messages.length === 0 && (
            <p className="as-note">
              Ask about jobs, executions, logs and workflows of this project. What you write and the data it looks up go to the AI connection you choose.
              Anything that changes something is shown to you first.
            </p>
          )}
          {messages.map((message, index) => (
            <div key={index} className={`as-message is-${message.role === 0 ? 'user' : 'assistant'}`}>
              {message.text && <div className="as-text">{message.text}</div>}
              {message.toolCalls.map(call => <ToolCall key={call.id} call={call} onDecide={decide} busy={busy} />)}
            </div>
          ))}
          {busy && <p className="as-note"><Icon name="progress_activity" size={16} className="mv-spin" /> Working…</p>}
          {note && <p className="as-note">{note}</p>}
          {error && <p className="as-error" role="alert">{error}</p>}
        </div>
      )}

      <footer className="as-foot">
        {settings.connections.length === 0 ? (
          <p className="as-note">This project has no enabled AI connection.</p>
        ) : (
          <>
            <Select className="form-input" value={connectionId} onChange={(e) => setConnectionId(e.target.value)} aria-label="AI connection" disabled={busy}>
              {settings.connections.map(c => <option key={c.id} value={c.id}>{`${c.name} (${c.defaultModel})`}</option>)}
            </Select>
            <div className="as-compose">
              <textarea
                value={text}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send() } }}
                placeholder="Write a message"
                aria-label="Message"
                rows={2}
                maxLength={settings.maxMessageLength}
              />
              {busy
                ? <button type="button" className="as-btn" onClick={() => abortRef.current?.abort()}><Icon name="stop" size={18} />Stop</button>
                : <button type="button" className="as-btn is-primary" onClick={send} disabled={!text.trim()} aria-label="Send"><Icon name="send" size={18} /></button>}
            </div>
          </>
        )}
      </footer>
    </aside>
  )
}

export default Assistant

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
import AiDraftCard from './AiDraft/AiDraftCard'
import AssistantMarkdown from './AssistantMarkdown'
import AssistantFiles from './AssistantFiles'
import { ACCEPT, MAX_FILES, formatSize, limitFor, toBase64 } from '../utils/assistantFiles'
import { startTour } from '../utils/tour'
import AssistantSubject from './AssistantSubject'
import { announceDataChange, isChangingTool } from '../utils/dataChanges'
import { SUBJECT_TYPES, isSubject } from '../utils/assistantSubject'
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
const DONE = 3

// How many changes a conversation has made.
const changesIn = (messages) => messages.reduce((n, m) => n + (m.toolCalls || []).filter(c => c.status === DONE && isChangingTool(c.tool)).length, 0)

// The events that end a stream.
const STREAM_ENDS = ['done', 'stopped', 'error']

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
const APPROVAL_KEY = 'fulow.assistant.approval'

export const DOCK_MIN = 360
export const DOCK_MAX = 640

/**
 * The assistant. Docked next to the sidebar (`variant="dock"`) it pushes the page aside; on its own page
 * (`variant="page"`) it lists the conversations beside the open one. Answers are rendered as plain text: the model reads
 * untrusted data, so its output is never treated as markup and cannot load anything.
 */
function Assistant({ variant = 'dock', conversationId: requestedId = null, onClose, width, onResize, onNavigate, editor = null, onDetachEditor, rememberKey = null, ask = null, onAsked }) {
  const { t } = useTranslation('assistant')
  const navigate = useNavigate()
  const isPage = variant === 'page'
  const [settings, setSettings] = useState(null)
  const [showHistory, setShowHistory] = useState(false)
  const [conversations, setConversations] = useState([])
  const [conversationId, setConversationId] = useState(null)
  const [connectionId, setConnectionId] = useState('')
  // Which changes wait for the user: ask (every one), auto (only deleting) or all (none). Kept for the next visit.
  const [approval, setApproval] = useState(() => { try { return localStorage.getItem(APPROVAL_KEY) || 'ask' } catch { return 'ask' } })
  useEffect(() => { try { localStorage.setItem(APPROVAL_KEY, approval) } catch { /* private mode */ } }, [approval])
  const [messages, setMessages] = useState([])
  const [text, setText] = useState('')
  // Files waiting to go with the next message: { key, file, name, mediaType, size, url }.
  const [files, setFiles] = useState([])
  const [dropping, setDropping] = useState(false)
  const fileInputRef = useRef(null)
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState('')
  const [error, setError] = useState('')
  const [resizing, setResizing] = useState(false)
  const abortRef = useRef(null)
  // A conversation the assistant works on without this panel watching its stream: it is read again until the work ends.
  const followRef = useRef(null)
  const conversationIdRef = useRef(null)
  // The conversation open when the panel was last closed, to open again.
  const [rememberedId] = useState(() => { try { return rememberKey ? localStorage.getItem(rememberKey) : null } catch { return null } })
  const listRef = useRef(null)
  const inputRef = useRef(null)
  // The attached editor, and what of it the conversation has seen: its content goes along only when it changed.
  const editorRef = useRef(editor)
  const sentContentRef = useRef(null)
  const draftSeqRef = useRef(0)
  useEffect(() => { editorRef.current = editor }, [editor])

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
  }, [loadSettings])

  useEffect(() => {
    conversationIdRef.current = conversationId
    if (rememberKey && conversationId) {
      try { localStorage.setItem(rememberKey, conversationId) } catch { /* private mode */ }
    }
  }, [conversationId, rememberKey])

  const forget = useCallback(() => {
    if (!rememberKey) return
    try { localStorage.removeItem(rememberKey) } catch { /* private mode */ }
  }, [rememberKey])

  const stopFollowing = () => {
    clearTimeout(followRef.current)
    followRef.current = null
  }

  // Reads the conversation again every few seconds while the assistant still works on it.
  const follow = useCallback((id) => {
    clearTimeout(followRef.current)
    setBusy(true)
    let seen = -1

    const tick = async () => {
      try {
        const response = await assistantService.getConversation(id)
        if (conversationIdRef.current !== id) return

        const data = response?.data
        if (data) {
          const changes = changesIn(data.messages || [])
          if (changes > seen && changes > 0) announceDataChange()
          seen = changes
          setMessages(data.messages || [])
        }
        if (data?.busy) followRef.current = setTimeout(tick, 2000)
        else {
          followRef.current = null
          setBusy(false)
        }
      } catch {
        if (conversationIdRef.current === id) followRef.current = setTimeout(tick, 5000)
      }
    }

    followRef.current = setTimeout(tick, 2000)
  }, [])

  // Leaving does not stop the assistant: the server finishes the work and keeps it in the conversation. When the panel
  // stays and only this effect runs again (React does that when the code is replaced while the page is open), what it
  // was working on is followed, otherwise the answer would never appear.
  const leftRef = useRef(false)
  useEffect(() => {
    if (leftRef.current && conversationIdRef.current) follow(conversationIdRef.current)
    leftRef.current = false

    return () => {
      leftRef.current = !!(abortRef.current || followRef.current)
      abortRef.current?.abort()
      abortRef.current = null
      clearTimeout(followRef.current)
      followRef.current = null
    }
  }, [follow])

  useEffect(() => {
    if (listRef.current) listRef.current.scrollTop = listRef.current.scrollHeight
  }, [messages, note, error])

  // The message field grows with what is written, up to a few lines.
  useEffect(() => {
    const input = inputRef.current
    if (!input) return

    input.style.height = 'auto'
    input.style.height = `${Math.min(input.scrollHeight, 200)}px`
    // The field appears only once the connections are known, so it is sized again then.
  }, [text, settings])

  const loadConversations = useCallback(() => {
    assistantService.getConversations().then(response => setConversations(response?.data || [])).catch(() => setConversations([]))
  }, [])

  useEffect(() => {
    if (isPage) loadConversations()
  }, [isPage, loadConversations])

  // A page the assistant opened: the dock goes on beside it; from the assistant's own page the conversation moves into
  // the dock, so it stays in view on the page it opened.
  const openPage = useCallback((path) => {
    if (isPage) onNavigate?.(conversationIdRef.current)
    navigate(path)
  }, [isPage, navigate, onNavigate])

  const updateDraft = useCallback((key, change) => {
    setMessages(list => list.map(m => (m.drafts?.some(d => d.key === key)
      ? { ...m, drafts: m.drafts.map(d => (d.key === key ? { ...d, ...(typeof change === 'function' ? change(d) : change) } : d)) }
      : m)))
  }, [])

  // A draft the assistant proposed: the attached editor reads and checks it and shows it as its changes. A newer draft
  // replaces the ones still open.
  const showDraft = useCallback((text) => {
    let draft = null
    try { draft = JSON.parse(text) } catch { return }

    const target = editorRef.current
    const key = ++draftSeqRef.current
    const card = { key, status: target ? 'checking' : 'closed', label: target?.label ?? '', explanation: draft.explanation || '' }

    setMessages(list => {
      const closed = list.map(m => (m.drafts?.some(d => d.status === 'ready' || d.status === 'checking')
        ? { ...m, drafts: m.drafts.map(d => (d.status === 'ready' || d.status === 'checking' ? { ...d, status: 'replaced' } : d)) }
        : m))
      const last = closed[closed.length - 1]

      return last?.role === 1
        ? [...closed.slice(0, -1), { ...last, drafts: [...(last.drafts || []), card] }]
        : [...closed, { role: 1, text: '', toolCalls: [], drafts: [card] }]
    })

    if (!target) return

    Promise.resolve(target.onDraft({ content: draft.content, explanation: draft.explanation }))
      .then(result => ({ errors: result?.errors || [], summary: result?.summary ?? null }))
      .catch(err => ({ errors: [err?.message || t('errors.failed')], summary: null }))
      .then(result => updateDraft(key, d => (d.status === 'checking' ? { ...result, status: 'ready' } : {})))
  }, [t, updateDraft])

  const acceptDraft = (draft) => {
    editorRef.current?.onAccept()
    updateDraft(draft.key, { status: 'accepted' })
  }

  const discardDraft = (draft) => {
    editorRef.current?.onDiscard()
    updateDraft(draft.key, { status: 'discarded' })
  }

  // An editor that is closed or detached can take no draft any more.
  useEffect(() => {
    if (editor) return

    setMessages(list => (list.some(m => m.drafts?.some(d => d.status === 'ready' || d.status === 'checking'))
      ? list.map(m => (m.drafts ? { ...m, drafts: m.drafts.map(d => (d.status === 'ready' || d.status === 'checking' ? { ...d, status: 'closed' } : d)) } : m))
      : list))
  }, [editor])

  const apply = useCallback((event) => {
    if (event.type === 'conversation') {
      conversationIdRef.current = event.conversationId
      setConversationId(event.conversationId)
      if (isPage) window.history.replaceState(window.history.state, '', `/assistant/${event.conversationId}`)
    } else if (event.type === 'error') setError(event.text)
    else if (event.type === 'stopped') setNote(t('stopped'))
    // The stored files of the message just sent: their ids, so they can be read again later.
    else if (event.type === 'attachments') {
      let stored = []
      try { stored = JSON.parse(event.text) } catch { stored = [] }
      setMessages(list => {
        const at = list.map(m => m.role).lastIndexOf(0)
        return at < 0 ? list : list.map((m, i) => (i === at ? { ...m, attachments: (m.attachments || []).map((a, k) => ({ ...a, id: stored[k]?.id })) } : m))
      })
    }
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
    else if (event.type === 'ui' && event.reason === 'draft') showDraft(event.text)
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
      // What the assistant changed shows on the open page at once.
      if (event.call.status === DONE && isChangingTool(event.call.tool)) announceDataChange()

      setMessages(list => {
        const at = list.findIndex(m => m.toolCalls.some(c => c.id === event.call.id))
        if (at >= 0) return list.map((m, i) => (i === at ? { ...m, toolCalls: m.toolCalls.map(c => (c.id === event.call.id ? event.call : c)) } : m))

        const last = list[list.length - 1]
        return last?.role === 1
          ? [...list.slice(0, -1), { ...last, toolCalls: [...last.toolCalls, event.call] }]
          : [...list, { role: 1, text: '', toolCalls: [event.call] }]
      })
    }
  }, [t, isPage, openPage, showDraft])

  const run = async (start) => {
    const controller = new AbortController()
    abortRef.current = controller
    setShowHistory(false)
    setBusy(true)
    setError('')
    setNote('')

    try {
      let ended = false
      for await (const event of start(controller.signal)) {
        if (abortRef.current !== controller) return
        if (STREAM_ENDS.includes(event.type)) ended = true
        apply(event)
      }
      // Closed without saying how it ended (the server is restarting): what it kept is read from the conversation.
      if (!ended && abortRef.current === controller && conversationIdRef.current) {
        abortRef.current = null
        follow(conversationIdRef.current)
      }
    } catch (err) {
      // Aborted by opening another conversation: that one goes on on the server.
      if (controller.signal.aborted) return
      // The connection broke: the server goes on, so the conversation is read until it ends.
      if (abortRef.current === controller && conversationIdRef.current) {
        abortRef.current = null
        follow(conversationIdRef.current)
      } else setError(err.message || t('errors.failed'))
    } finally {
      if (abortRef.current === controller) {
        abortRef.current = null
        setBusy(false)
      }
      if (isPage) loadConversations()
    }
  }

  // Stops the assistant: the server ends the work, the stream or the next reading shows that.
  const stop = () => {
    const id = conversationIdRef.current
    if (!id) {
      abortRef.current?.abort()
      return
    }
    assistantService.stop(id).catch(err => setError(getApiErrorMessage(err, t('errors.failed'))))
    if (!abortRef.current) setNote(t('stopped'))
  }

  // Stops showing a running answer: nothing that still arrives belongs to what is shown next. The server goes on with it.
  const leave = () => {
    abortRef.current?.abort()
    abortRef.current = null
    stopFollowing()
    setBusy(false)
  }

  // Adds files to the message being written, within the limits the server holds.
  const addFiles = (list) => {
    const incoming = Array.from(list || [])
    if (!incoming.length) return

    setError('')
    setFiles(current => {
      const next = [...current]
      for (const file of incoming) {
        if (next.length >= MAX_FILES) {
          setError(t('files.tooMany', { count: MAX_FILES }))
          break
        }
        const mediaType = file.type || 'text/plain'
        if (file.size > limitFor(mediaType)) {
          setError(t('files.tooLarge', { name: file.name, size: formatSize(limitFor(mediaType)) }))
          continue
        }
        next.push({ key: `${Date.now()}-${Math.random()}`, file, name: file.name || 'file', mediaType, size: file.size, url: mediaType.startsWith('image/') ? URL.createObjectURL(file) : null })
      }
      return next
    })
  }

  const removeFile = (target) => setFiles(current => {
    if (target.url) URL.revokeObjectURL(target.url)
    return current.filter(f => f.key !== target.key)
  })

  // Show me: the message becomes the goal of a guided tour on the page instead of a question.
  const showMe = () => {
    const goal = text.trim()
    if (!goal || !connectionId) return
    startTour(goal, connectionId).catch(() => setError(t('shared:errors.unexpected')))
    setText('')
  }

  const send = async (answer) => {
    const typed = typeof answer !== 'string'
    const value = (typed ? text : answer).trim()
    const attached = typed ? files : []
    if ((!value && !attached.length) || busy || !connectionId) return

    let attachments = []
    try {
      attachments = await Promise.all(attached.map(async f => ({ name: f.name, mediaType: f.mediaType, data: await toBase64(f.file) })))
    } catch {
      setError(t('files.readFailed'))
      return
    }

    if (typed) {
      setText('')
      setFiles([])
    }
    // Whatever still waited for a decision is dropped by the server. The local copies of images stay for this session.
    setMessages(list => [
      ...list.map(m => ({ ...m, toolCalls: m.toolCalls.map(c => (c.status === AWAITING ? { ...c, status: 6 } : c)) })),
      { role: 0, text: value, toolCalls: [], attachments: attached.map(({ name, mediaType, size, url }) => ({ name, mediaType, size, url })) }
    ])
    run(signal => assistantService.send({ conversationId, connectionId, text: value, page: currentPage(), editor: editorPayload(), attachments, approval }, signal))
  }

  // The attached editor for a message: its kind always, what it holds when that changed since the conversation saw it.
  const editorPayload = () => {
    const target = editorRef.current
    if (!target) return null

    const content = target.getCurrent() ?? ''
    const changed = sentContentRef.current !== content
    sentContentRef.current = content

    return { kind: target.kind, content: changed ? content : null, occurrenceId: target.occurrenceId ?? null, stepKey: target.stepKey ?? null }
  }

  const decide = (call, approve) => {
    run(signal => assistantService.decide({ conversationId, connectionId, callId: call.id, hash: call.hash, approve, editorKind: editorRef.current?.kind ?? null, approval }, signal))
  }

  // A question from a page's AI button starts a conversation of its own, once a connection is known.
  const askedRef = useRef(null)
  useEffect(() => {
    if (!ask || !settings || askedRef.current === ask.id) return
    askedRef.current = ask.id
    onAsked?.()
    leave()
    sentContentRef.current = null
    conversationIdRef.current = null
    setConversationId(null)
    setMessages([])
    setShowHistory(false)
    // Without a connection the panel says so below.
    if (!connectionId) return

    setMessages([{ role: 0, text: ask.text, toolCalls: [], attachments: [{ name: ask.subject.title, mediaType: SUBJECT_TYPES[ask.subject.kind], size: 0 }] }])
    run(signal => assistantService.send({ conversationId: null, connectionId, text: ask.text, page: currentPage(), editor: null, attachments: [], approval, subject: ask.subject }, signal))
    // Only a new question starts it.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [ask, settings, connectionId])

  const startNew = () => {
    leave()
    forget()
    sentContentRef.current = null
    setConversationId(null)
    setMessages([])
    setNote('')
    setError('')
    setShowHistory(false)
    if (isPage) window.history.replaceState(window.history.state, '', '/assistant')
    inputRef.current?.focus()
  }

  const openConversation = useCallback(async (id, quiet = false) => {
    abortRef.current?.abort()
    abortRef.current = null
    clearTimeout(followRef.current)
    followRef.current = null
    setBusy(false)
    try {
      const response = await assistantService.getConversation(id)
      const data = response?.data
      if (!data) {
        if (quiet) forget()
        else setError(t('errors.openFailed'))
        return
      }
      sentContentRef.current = null
      conversationIdRef.current = id
      setConversationId(id)
      setMessages(data.messages || [])
      setNote('')
      setError('')
      setShowHistory(false)
      if (isPage) window.history.replaceState(window.history.state, '', `/assistant/${id}`)
      if (data.busy) follow(id)
    } catch (err) {
      if (quiet) forget()
      else setError(getApiErrorMessage(err, t('errors.openFailed')))
    }
  }, [isPage, t, follow, forget])

  // An editor attached from its AI button starts a conversation about it, with the request it suggests.
  const editorId = editor?.id ?? null
  const editorPrompt = editor?.prompt ?? ''
  useEffect(() => {
    if (!editorId) return

    abortRef.current?.abort()
    abortRef.current = null
    sentContentRef.current = null
    setBusy(false)
    setConversationId(null)
    setMessages([])
    setNote('')
    setError('')
    setShowHistory(false)
    setText(editorPrompt)
    inputRef.current?.focus()
  }, [editorId, editorPrompt])

  // A conversation asked for from outside: the address of the page, or the page handing it to the dock.
  useEffect(() => {
    if (requestedId) openConversation(requestedId)
  }, [requestedId, openConversation])

  // Otherwise the one open when the panel was closed, with what the assistant did meanwhile.
  const restoreRef = useRef(!requestedId && !editor?.id && !ask ? rememberedId : null)
  useEffect(() => {
    const id = restoreRef.current
    restoreRef.current = null
    if (id) openConversation(id, true)
  }, [openConversation])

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
    <section
      className={`as-panel${isPage ? '' : ' as-dock'}${dropping ? ' is-dropping' : ''}`}
      aria-label={t('title')}
      data-drop={t('files.dropHere')}
      onDragOver={(e) => { if (e.dataTransfer?.types?.includes('Files')) { e.preventDefault(); setDropping(true) } }}
      onDragLeave={(e) => { if (!e.currentTarget.contains(e.relatedTarget)) setDropping(false) }}
      onDrop={(e) => { if (e.dataTransfer?.files?.length) { e.preventDefault(); addFiles(e.dataTransfer.files) } setDropping(false) }}
    >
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
              {message.role === 0 && message.attachments?.filter(f => isSubject(f.mediaType)).map((file, k) => <AssistantSubject key={k} file={file} conversationId={conversationId} />)}
              {message.role === 0 && <AssistantFiles files={message.attachments?.filter(f => !isSubject(f.mediaType))} conversationId={conversationId} />}
              {message.text && !message.attachments?.some(f => isSubject(f.mediaType)) && (message.role === 0 ? <div className="as-text">{message.text}</div> : <AssistantMarkdown text={message.text} />)}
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
              {message.drafts?.map(draft => (
                <AiDraftCard
                  key={draft.key}
                  draft={draft}
                  busy={busy}
                  onAccept={() => acceptDraft(draft)}
                  onDiscard={() => discardDraft(draft)}
                  onCorrect={(errors) => send(t('aiDraft:correctMessage', { problems: errors.map(e => `- ${e}`).join('\n') }))}
                />
              ))}
            </div>
          ))}
          {busy && <p className="as-note"><Icon name="progress_activity" size={16} className="mv-spin" /> {t('working')}</p>}
          {note && <p className="as-note">{note}</p>}
          {/* The last word is the user's and nothing is working on it: the server stopped (a restart) before answering. */}
          {!busy && !error && messages.length > 0 && messages[messages.length - 1].role === 0 && messages[messages.length - 1].text && (
            <p className="as-note">
              {t('interrupted')}{' '}
              <button type="button" className="as-btn" onClick={() => send(messages[messages.length - 1].text)}>{t('sendAgain')}</button>
            </p>
          )}
          {error && <p className="as-error" role="alert">{error}</p>}
        </div>
      )}

      <footer className="as-foot">
        {settings.connections.length === 0 ? (
          <p className="as-note">{t('noConnection')}</p>
        ) : (
          <>
            {editor && (
              <div className="as-editor">
                <Icon name="edit_note" size={16} />
                <span>{t('editorAttached', { editor: editor.label })}</span>
                <button type="button" className="as-icon" onClick={onDetachEditor} title={t('detachEditor')} aria-label={t('detachEditor')}><Icon name="close" size={14} /></button>
              </div>
            )}
            <div className={`as-compose${busy ? ' is-busy' : ''}`} onClick={(e) => { if (e.target === e.currentTarget) inputRef.current?.focus() }}>
              <AssistantFiles files={files} onRemove={removeFile} removeLabel={t('files.remove')} />
              <textarea
                ref={inputRef}
                value={text}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send() } }}
                onPaste={(e) => { if (e.clipboardData?.files?.length) { e.preventDefault(); addFiles(e.clipboardData.files) } }}
                placeholder={t('placeholder')}
                aria-label={t('message')}
                rows={1}
                maxLength={settings.maxMessageLength}
              />
              <div className="as-compose-bar">
                <button type="button" className="as-attach" onClick={() => fileInputRef.current?.click()} disabled={busy || files.length >= MAX_FILES} title={t('files.attach')} aria-label={t('files.attach')}>
                  <Icon name="attach_file" size={18} />
                </button>
                <input ref={fileInputRef} type="file" multiple accept={ACCEPT} hidden onChange={(e) => { addFiles(e.target.files); e.target.value = '' }} />
                <Select className="as-model as-approval" value={approval} onChange={(e) => setApproval(e.target.value)} aria-label={t('approval.label')} title={t(`approval.${approval}Hint`)} menuWidth={270}>
                  <option value="ask" data-icon="front_hand" data-description={t('approval.askHint')}>{t('approval.ask')}</option>
                  <option value="auto" data-icon="bolt" data-description={t('approval.autoHint')}>{t('approval.auto')}</option>
                  <option value="all" data-icon="warning" data-description={t('approval.allHint')}>{t('approval.all')}</option>
                </Select>
                <Select className="as-model" value={connectionId} onChange={(e) => setConnectionId(e.target.value)} aria-label={t('connection')} title={t('connection')} disabled={busy}>
                  {settings.connections.map(c => <option key={c.id} value={c.id}>{c.name === c.defaultModel ? c.name : `${c.name} · ${c.defaultModel}`}</option>)}
                </Select>
                {!busy && text.trim() && (
                  <button type="button" className="as-attach as-show-me" onClick={showMe} title={t('tour.showMe')} aria-label={t('tour.showMe')} data-tour="assistant.show-me">
                    <Icon name="tour" size={18} />
                  </button>
                )}
                {busy
                  ? <button type="button" className="as-send is-stop" onClick={stop} title={t('common:actions.stop')} aria-label={t('common:actions.stop')}><Icon name="stop" size={18} /></button>
                  : <button type="button" className="as-send" onClick={send} disabled={!text.trim() && !files.length} title={t('send')} aria-label={t('send')}><Icon name="arrow_upward" size={18} /></button>}
              </div>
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
  onNavigate: PropTypes.func,
  rememberKey: PropTypes.string,
  editor: PropTypes.shape({
    id: PropTypes.string.isRequired,
    kind: PropTypes.oneOf(['workflow', 'fix', 'form', 'app']).isRequired,
    label: PropTypes.string,
    prompt: PropTypes.string,
    occurrenceId: PropTypes.oneOfType([PropTypes.string, PropTypes.number]),
    stepKey: PropTypes.string,
    getCurrent: PropTypes.func.isRequired,
    onDraft: PropTypes.func.isRequired,
    onAccept: PropTypes.func.isRequired,
    onDiscard: PropTypes.func.isRequired,
  }),
  onDetachEditor: PropTypes.func,
  ask: PropTypes.shape({ id: PropTypes.string.isRequired, subject: PropTypes.object.isRequired, text: PropTypes.string.isRequired }),
  onAsked: PropTypes.func
}

export default Assistant

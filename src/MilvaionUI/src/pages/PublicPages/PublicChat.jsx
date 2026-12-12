import { useEffect, useRef, useState } from 'react'
import { useLocation, useParams } from 'react-router-dom'
import { useTranslation } from 'react-i18next'
import Icon from '../../components/Icon'
import publicPageService from '../../services/publicPageService'
import { chatSession, isEmbed, pageErrorMessage } from './publicPage'
import usePublicPage from './usePublicPage'
import './PublicPages.css'

const MAX_MESSAGE = 4000

const storage = () => {
  try {
    return window.localStorage
  } catch {
    return null
  }
}

/** The conversation, once the page is known. */
function ChatBody({ token, page }) {
  const { t } = useTranslation('publicPages')
  const [session] = useState(() => chatSession(token, storage()))
  const [messages, setMessages] = useState(() => (page.welcome ? [{ role: 'bot', text: page.welcome }] : []))
  const [text, setText] = useState('')
  const [waiting, setWaiting] = useState(false)
  const list = useRef(null)
  const input = useRef(null)
  const controller = useRef(null)

  useEffect(() => () => controller.current?.abort(), [])

  // The newest message stays in view.
  useEffect(() => {
    if (list.current) list.current.scrollTop = list.current.scrollHeight
  }, [messages, waiting])

  const add = (message) => setMessages(prev => [...prev, message])

  const send = async () => {
    const message = text.trim()

    if (!message || waiting) return

    setText('')
    add({ role: 'user', text: message })
    setWaiting(true)
    controller.current = new AbortController()

    try {
      const { ok, status, data } = await publicPageService.chat(token, session, message, controller.current.signal)

      if (status === 202) add({ role: 'error', text: t('chat.tooSlow') })
      else if (!ok) add({ role: 'error', text: pageErrorMessage(status, data) })
      else if (data?.error) add({ role: 'error', text: t('chat.failed') })
      else add({ role: 'bot', text: data?.reply || t('chat.noReply'), empty: !data?.reply })
    } catch (error) {
      if (error?.name === 'AbortError') return
      add({ role: 'error', text: pageErrorMessage(0) })
    } finally {
      setWaiting(false)
      input.current?.focus()
    }
  }

  const onKeyDown = (event) => {
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault()
      send()
    }
  }

  return (
    <>
      <div className="pp-messages" ref={list} role="log" aria-live="polite">
        {messages.map((message, index) => (
          <div key={index} className={`pp-message pp-message--${message.role}` + (message.empty ? ' pp-message--empty' : '')}>
            {message.role === 'error' && <Icon name="error" size={15} />}
            <span>{message.text}</span>
          </div>
        ))}
        {waiting && (
          <div className="pp-message pp-message--bot pp-typing" aria-label={t('chat.typing')}>
            <span /><span /><span />
          </div>
        )}
      </div>
      <form className="pp-composer" onSubmit={e => { e.preventDefault(); send() }}>
        <textarea
          ref={input}
          className="pp-input pp-composer-input"
          value={text}
          onChange={e => setText(e.target.value)}
          onKeyDown={onKeyDown}
          placeholder={page.placeholder || t('chat.placeholder')}
          aria-label={t('chat.message')}
          maxLength={MAX_MESSAGE}
          rows={1}
          autoFocus
        />
        <button type="submit" className="pp-button pp-send" disabled={waiting || !text.trim()} aria-label={t('chat.send')} title={t('chat.send')}>
          <Icon name="send" size={18} />
        </button>
      </form>
    </>
  )
}

/** A public chat (/c/{token}): every message starts a run of the workflow, and its result is the reply. */
export default function PublicChat() {
  const { token } = useParams()
  const { search } = useLocation()
  const embed = isEmbed(search)
  const { t } = useTranslation('publicPages')
  const { page, error, loading } = usePublicPage(token, 'chat')

  return (
    <div className={'pp-page' + (embed ? ' pp-page--embed' : '')}>
      <main className="pp-card pp-chat">
        {loading && <p className="pp-muted pp-chat-pad">{t('common:state.loading')}</p>}
        {!loading && error && (
          <div className="pp-unavailable" role="alert">
            <Icon name="link_off" size={36} />
            <p>{error}</p>
          </div>
        )}
        {page && (
          <>
            {!embed && (
              <header className="pp-header pp-chat-header">
                <h1>{page.title}</h1>
                {page.description && <p className="pp-description">{page.description}</p>}
              </header>
            )}
            <ChatBody token={token} page={page} />
          </>
        )}
      </main>
    </div>
  )
}

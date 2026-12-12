/*
 * Milvaion chat widget. A site shows the chat of a workflow as a floating button with:
 *
 *   <script src="https://<milvaion>/milvaion-chat.js" data-token="..." data-title="Support" async></script>
 *
 * Optional: data-api (the API's address when it is not under the script's own address), data-color (the accent
 * colour), data-position ("left" for the bottom-left corner).
 *
 * No iframe (the dashboard may not be framed) and no dependencies: the button and the panel live in a shadow root,
 * so the site's styles and the widget's do not mix. Messages go to the public chat endpoints with the page token in
 * the X-Milvaion-Page header; replies are shown as plain text.
 */
(function () {
  'use strict'

  var script = document.currentScript
  if (!script || !script.getAttribute('data-token')) return

  var token = script.getAttribute('data-token')
  var apiAttr = (script.getAttribute('data-api') || '').replace(/\/+$/, '')
  // The API answers under the same prefix as the script (the dashboard's /api proxy), unless data-api says otherwise.
  var endpoint = apiAttr ? apiAttr + '/api/v1/public/pages' : new URL('api/v1/public/pages', script.src).href
  var color = script.getAttribute('data-color') || '#456882'
  var left = script.getAttribute('data-position') === 'left'
  var lang = (document.documentElement.lang || navigator.language || 'en').toLowerCase()

  var TEXTS = {
    en: { open: 'Open chat', close: 'Close chat', placeholder: 'Write a message…', send: 'Send', failed: 'The reply could not be made. Please try again.', slow: 'The reply is taking too long. Please try again later.', busy: 'Too many requests. Please wait a moment.', unavailable: 'This chat is not available.', network: 'The server could not be reached.', noReply: 'No reply.' },
    tr: { open: 'Sohbeti aç', close: 'Sohbeti kapat', placeholder: 'Bir mesaj yazın…', send: 'Gönder', failed: 'Cevap oluşturulamadı. Lütfen tekrar deneyin.', slow: 'Cevap çok uzun sürüyor. Lütfen daha sonra tekrar deneyin.', busy: 'Çok fazla istek gönderildi. Lütfen biraz bekleyin.', unavailable: 'Bu sohbet kullanılamıyor.', network: 'Sunucuya ulaşılamadı.', noReply: 'Cevap yok.' },
    fr: { open: 'Ouvrir le chat', close: 'Fermer le chat', placeholder: 'Écrivez un message…', send: 'Envoyer', failed: 'La réponse n’a pas pu être produite. Veuillez réessayer.', slow: 'La réponse prend trop de temps. Veuillez réessayer plus tard.', busy: 'Trop de requêtes. Veuillez patienter un instant.', unavailable: 'Ce chat n’est pas disponible.', network: 'Le serveur est injoignable.', noReply: 'Pas de réponse.' },
    ja: { open: 'チャットを開く', close: 'チャットを閉じる', placeholder: 'メッセージを入力…', send: '送信', failed: '返信を作成できませんでした。もう一度お試しください。', slow: '返信に時間がかかっています。しばらくしてからお試しください。', busy: 'リクエストが多すぎます。少しお待ちください。', unavailable: 'このチャットは利用できません。', network: 'サーバーに接続できませんでした。', noReply: '返信はありません。' },
    zh: { open: '打开聊天', close: '关闭聊天', placeholder: '输入消息…', send: '发送', failed: '无法生成回复。请重试。', slow: '回复耗时过长。请稍后重试。', busy: '请求过多。请稍候。', unavailable: '此聊天不可用。', network: '无法连接服务器。', noReply: '没有回复。' },
  }
  var text = TEXTS[lang.slice(0, 2)] || TEXTS.en

  // -- Conversation id, kept per page so an agent remembers the visitor across reloads ---------------------------
  var storageKey = 'milvaion.chat.' + token

  function sessionId() {
    var id = null
    try { id = localStorage.getItem(storageKey) } catch (e) { /* storage refused */ }
    if (id && /^[A-Za-z0-9_-]{1,100}$/.test(id)) return id

    id = window.crypto && crypto.randomUUID ? crypto.randomUUID() : Date.now().toString(36) + '-' + Math.random().toString(36).slice(2, 12)
    try { localStorage.setItem(storageKey, id) } catch (e) { /* the id lasts as long as the page */ }
    return id
  }

  var session = sessionId()

  // -- Calls --------------------------------------------------------------------------------------------------------
  function post(path, body) {
    return fetch(endpoint + path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Milvaion-Page': token },
      body: JSON.stringify(body || {}),
    }).then(function (response) {
      return response.json().catch(function () { return null }).then(function (data) {
        return { status: response.status, ok: response.ok, data: data }
      })
    }, function () {
      return { status: 0, ok: false, data: null }
    })
  }

  function wait(ms) {
    return new Promise(function (resolve) { setTimeout(resolve, ms) })
  }

  // The API answers 202 while the run goes on; the reply is asked for again until the run ends.
  function chat(message) {
    var until = Date.now() + 10 * 60 * 1000

    function follow(result) {
      if (result.status !== 202 || !result.data || !result.data.runId || Date.now() > until) return result
      return wait(1000).then(function () {
        return post('/chat/' + encodeURIComponent(result.data.runId))
      }).then(follow)
    }

    return post('/chat', { session: session, message: message }).then(follow)
  }

  function errorText(result) {
    if (result.status === 202) return text.slow
    if (result.status === 429) return text.busy
    if (result.status === 404 || result.status === 403) return text.unavailable
    if (result.status === 0) return text.network
    return text.failed
  }

  // -- Elements -----------------------------------------------------------------------------------------------------
  var host = document.createElement('div')
  host.setAttribute('data-milvaion-chat', '')
  var root = host.attachShadow ? host.attachShadow({ mode: 'open' }) : host

  var side = left ? 'left' : 'right'
  var style = document.createElement('style')
  style.textContent = [
    ':host{all:initial}',
    '*{box-sizing:border-box;font-family:system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}',
    '.mc-button{position:fixed;bottom:20px;' + side + ':20px;z-index:2147483646;width:56px;height:56px;border:none;border-radius:50%;background:var(--mc-accent);color:#fff;cursor:pointer;box-shadow:0 6px 20px rgba(0,0,0,.25);display:flex;align-items:center;justify-content:center;transition:transform .15s}',
    '.mc-button:hover{transform:scale(1.05)}',
    '.mc-button svg{width:26px;height:26px;fill:currentColor}',
    '.mc-panel{position:fixed;bottom:88px;' + side + ':20px;z-index:2147483647;width:370px;max-width:calc(100vw - 32px);height:540px;max-height:calc(100vh - 120px);display:none;flex-direction:column;overflow:hidden;border-radius:16px;background:var(--mc-bg);color:var(--mc-text);box-shadow:0 12px 40px rgba(0,0,0,.28);border:1px solid var(--mc-border)}',
    '.mc-panel.mc-open{display:flex}',
    '.mc-head{display:flex;align-items:center;gap:8px;padding:14px 16px;background:var(--mc-accent);color:#fff}',
    '.mc-title{flex:1;font-size:15px;font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}',
    '.mc-close{border:none;background:transparent;color:inherit;cursor:pointer;font-size:22px;line-height:1;padding:0 4px}',
    '.mc-desc{padding:10px 16px;font-size:13px;color:var(--mc-muted);border-bottom:1px solid var(--mc-border);white-space:pre-wrap}',
    '.mc-list{flex:1;overflow-y:auto;padding:14px;display:flex;flex-direction:column;gap:8px}',
    '.mc-msg{max-width:85%;padding:9px 12px;border-radius:14px;font-size:14px;line-height:1.45;white-space:pre-wrap;overflow-wrap:anywhere}',
    '.mc-bot{align-self:flex-start;background:var(--mc-bubble);border-bottom-left-radius:4px}',
    '.mc-user{align-self:flex-end;background:var(--mc-accent);color:#fff;border-bottom-right-radius:4px}',
    '.mc-error{align-self:flex-start;background:rgba(239,68,68,.12);color:#dc2626;font-size:13px}',
    '.mc-typing{display:flex;gap:4px;padding:12px}',
    '.mc-typing span{width:7px;height:7px;border-radius:50%;background:var(--mc-muted);animation:mc-b 1.2s infinite ease-in-out}',
    '.mc-typing span:nth-child(2){animation-delay:.15s}.mc-typing span:nth-child(3){animation-delay:.3s}',
    '@keyframes mc-b{0%,60%,100%{transform:translateY(0);opacity:.5}30%{transform:translateY(-4px);opacity:1}}',
    '.mc-form{display:flex;gap:8px;padding:10px 12px;border-top:1px solid var(--mc-border)}',
    '.mc-input{flex:1;resize:none;max-height:120px;padding:9px 11px;border:1px solid var(--mc-border);border-radius:10px;background:var(--mc-input);color:var(--mc-text);font-size:14px;outline:none}',
    '.mc-input:focus{border-color:var(--mc-accent)}',
    '.mc-send{flex-shrink:0;width:40px;height:40px;border:none;border-radius:50%;background:var(--mc-accent);color:#fff;cursor:pointer;display:flex;align-items:center;justify-content:center}',
    '.mc-send:disabled{opacity:.5;cursor:default}',
    '.mc-send svg{width:18px;height:18px;fill:currentColor}',
    '.mc-wrap{--mc-bg:#fff;--mc-text:#18181b;--mc-muted:#71717a;--mc-border:rgba(0,0,0,.1);--mc-bubble:#f4f4f5;--mc-input:#fff}',
    '@media (prefers-color-scheme:dark){.mc-wrap{--mc-bg:#1c1c1f;--mc-text:#fafafa;--mc-muted:#a1a1aa;--mc-border:rgba(255,255,255,.12);--mc-bubble:#2a2a2e;--mc-input:#141416}}',
    '@media (max-width:480px){.mc-panel{' + side + ':8px;bottom:84px;width:calc(100vw - 16px);height:calc(100vh - 100px)}}',
    '@media (prefers-reduced-motion:reduce){.mc-typing span{animation:none}.mc-button{transition:none}}',
  ].join('\n')

  function el(tag, className, attributes) {
    var node = document.createElement(tag)
    if (className) node.className = className
    for (var key in attributes || {}) node.setAttribute(key, attributes[key])
    return node
  }

  var CHAT_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 4h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H8l-4 4V6a2 2 0 0 1 2-2z"/></svg>'
  var CLOSE_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M18.3 5.7 12 12l6.3 6.3-1.4 1.4L10.6 13.4 4.3 19.7 2.9 18.3 9.2 12 2.9 5.7 4.3 4.3l6.3 6.3 6.3-6.3z"/></svg>'
  var SEND_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M2 21 23 12 2 3v7l15 2-15 2z"/></svg>'

  var wrap = el('div', 'mc-wrap')
  wrap.style.setProperty('--mc-accent', color)

  var button = el('button', 'mc-button', { type: 'button', 'aria-label': text.open, 'aria-expanded': 'false' })
  button.innerHTML = CHAT_ICON

  var panel = el('div', 'mc-panel', { role: 'dialog', 'aria-label': script.getAttribute('data-title') || 'Chat' })
  var head = el('div', 'mc-head')
  var title = el('div', 'mc-title')
  title.textContent = script.getAttribute('data-title') || 'Chat'
  var close = el('button', 'mc-close', { type: 'button', 'aria-label': text.close })
  close.textContent = '×'
  head.appendChild(title)
  head.appendChild(close)

  var desc = el('div', 'mc-desc')
  desc.style.display = 'none'
  var list = el('div', 'mc-list', { role: 'log', 'aria-live': 'polite' })
  var form = el('form', 'mc-form')
  var input = el('textarea', 'mc-input', { rows: '1', maxlength: '4000', placeholder: text.placeholder, 'aria-label': text.placeholder })
  var send = el('button', 'mc-send', { type: 'submit', 'aria-label': text.send, title: text.send })
  send.innerHTML = SEND_ICON
  form.appendChild(input)
  form.appendChild(send)

  panel.appendChild(head)
  panel.appendChild(desc)
  panel.appendChild(list)
  panel.appendChild(form)
  wrap.appendChild(panel)
  wrap.appendChild(button)
  root.appendChild(style)
  root.appendChild(wrap)

  // -- Behaviour ----------------------------------------------------------------------------------------------------
  var described = false
  var waiting = false
  var typing = null

  function add(kind, message) {
    var node = el('div', 'mc-msg mc-' + kind)
    node.textContent = message
    list.appendChild(node)
    list.scrollTop = list.scrollHeight
  }

  function setWaiting(on) {
    waiting = on
    send.disabled = on
    if (on) {
      typing = el('div', 'mc-msg mc-bot mc-typing')
      typing.innerHTML = '<span></span><span></span><span></span>'
      list.appendChild(typing)
      list.scrollTop = list.scrollHeight
    } else if (typing) {
      typing.remove()
      typing = null
    }
  }

  // The page's own texts (title, welcome, hint), read the first time the panel opens.
  function describe() {
    if (described) return
    described = true
    post('/describe').then(function (result) {
      if (!result.ok || !result.data || result.data.kind !== 'chat') {
        add('error', errorText(result.ok ? { status: 404 } : result))
        return
      }
      var page = result.data
      if (!script.getAttribute('data-title') && page.title) {
        title.textContent = page.title
        panel.setAttribute('aria-label', page.title)
      }
      if (page.description) {
        desc.textContent = page.description
        desc.style.display = ''
      }
      if (page.placeholder) input.setAttribute('placeholder', page.placeholder)
      if (page.welcome) add('bot', page.welcome)
    })
  }

  function toggle(open) {
    panel.classList.toggle('mc-open', open)
    button.setAttribute('aria-expanded', open ? 'true' : 'false')
    button.setAttribute('aria-label', open ? text.close : text.open)
    button.innerHTML = open ? CLOSE_ICON : CHAT_ICON
    if (open) {
      describe()
      setTimeout(function () { input.focus() }, 0)
    }
  }

  function submit() {
    var message = input.value.trim()
    if (!message || waiting) return
    input.value = ''
    add('user', message)
    setWaiting(true)
    chat(message).then(function (result) {
      setWaiting(false)
      if (!result.ok || result.status === 202) return add('error', errorText(result))
      if (result.data && result.data.error) return add('error', text.failed)
      add('bot', (result.data && result.data.reply) || text.noReply)
    }, function () {
      setWaiting(false)
      add('error', text.network)
    })
  }

  button.addEventListener('click', function () { toggle(!panel.classList.contains('mc-open')) })
  close.addEventListener('click', function () { toggle(false) })
  form.addEventListener('submit', function (event) { event.preventDefault(); submit() })
  input.addEventListener('keydown', function (event) {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault()
      submit()
    }
    if (event.key === 'Escape') toggle(false)
  })

  function mount() { document.body.appendChild(host) }

  if (document.body) mount()
  else document.addEventListener('DOMContentLoaded', mount)
})()

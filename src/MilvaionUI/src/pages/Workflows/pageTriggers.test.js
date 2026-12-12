import { describe, expect, it } from 'vitest'
import { defaultPageForm, embedSnippet, isPageKind, pageFormFromTrigger, pageSource, pageTriggerPayload, pageUrl, parseOrigins } from './pageTriggers'

const formOf = (kind, changes = {}) => ({ ...defaultPageForm(kind), name: ' Support ', ...changes })

describe('a page trigger form', () => {
  it('becomes what the API takes for a form', () => {
    expect(pageTriggerPayload(formOf('Form', { title: ' Apply ', submitLabel: 'Go', welcome: 'ignored' }))).toEqual({
      value: { name: 'Support', kind: 'Form', isEnabled: true, rateLimitPerMinute: 60, responseTimeoutSeconds: null, config: { title: 'Apply', submitLabel: 'Go', allowedOrigins: [] } },
    })
  })

  it('becomes what the API takes for a chat', () => {
    const payload = pageTriggerPayload(formOf('Chat', { welcome: 'Hi', messageField: 'question', allowedOrigins: 'https://A.example.com/\nhttps://b.example.com:8443, https://a.example.com' }))

    expect(payload.value).toMatchObject({ kind: 'Chat', responseTimeoutSeconds: 60 })
    expect(payload.value.config).toEqual({ welcome: 'Hi', messageField: 'question', allowedOrigins: ['https://a.example.com', 'https://b.example.com:8443'] })
    expect(pageTriggerPayload(formOf('Chat', { responseTimeoutSeconds: '' })).value.responseTimeoutSeconds).toBeNull()
  })

  it('names what is wrong', () => {
    expect(pageTriggerPayload(formOf('Form', { name: '' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Form', { rateLimitPerMinute: '0' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Chat', { responseTimeoutSeconds: '61' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Form', { title: 'x'.repeat(201) })).error).toBe('Title may have at most 200 characters.')
    expect(pageTriggerPayload(formOf('Chat', { messageField: 'a b' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Chat', { sessionField: 'message' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Chat', { messageField: 'x', sessionField: 'x' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Form', { allowedOrigins: 'https://example.com/path' })).error).toMatch(/example\.com\/path/)
    expect(pageTriggerPayload(formOf('Form', { allowedOrigins: 'example.com' })).error).toBeTruthy()
    expect(pageTriggerPayload(formOf('Form', { allowedOrigins: Array.from({ length: 21 }, (_, i) => `https://s${i}.example.com`).join('\n') })).error).toBeTruthy()
  })

  it('reads a saved trigger back', () => {
    const form = pageFormFromTrigger({
      name: 'Support', kind: 'Chat', isEnabled: false, rateLimitPerMinute: 30, responseTimeoutSeconds: 45,
      config: { title: 'Help', welcome: 'Hi', replyField: 'answer', allowedOrigins: ['https://a.example.com', 'https://b.example.com'] },
    })

    expect(form).toMatchObject({ name: 'Support', kind: 'Chat', isEnabled: false, rateLimitPerMinute: '30', responseTimeoutSeconds: '45', title: 'Help', welcome: 'Hi', replyField: 'answer', messageField: '' })
    expect(form.allowedOrigins).toBe('https://a.example.com\nhttps://b.example.com')
    expect(pageTriggerPayload(form).value.config).toEqual({ title: 'Help', welcome: 'Hi', replyField: 'answer', allowedOrigins: ['https://a.example.com', 'https://b.example.com'] })
  })
})

describe('page trigger helpers', () => {
  it('know the page kinds', () => {
    expect(isPageKind('Form')).toBe(true)
    expect(isPageKind('Chat')).toBe(true)
    expect(isPageKind('Webhook')).toBe(false)
  })

  it('split origins', () => {
    expect(parseOrigins(' https://a.com/ ,https://a.com\n\nhttp://b.com:80 ')).toEqual(['https://a.com', 'http://b.com:80'])
    expect(parseOrigins('')).toEqual([])
  })

  it('put the page under the dashboard address', () => {
    expect(pageUrl('/f/abc', 'https://m.example.com', '/milvaion')).toBe('https://m.example.com/milvaion/f/abc')
    expect(pageUrl('/c/abc', 'https://m.example.com', '')).toBe('https://m.example.com/c/abc')
    expect(pageUrl('/milvaion/c/abc', 'https://m.example.com', '/milvaion')).toBe('https://m.example.com/milvaion/c/abc')
    expect(pageUrl('', 'https://m.example.com', '')).toBe('')
  })

  it('write the embed tag', () => {
    expect(embedSnippet({ token: 'tok', title: 'Say "hi"', origin: 'https://m.example.com', base: '/milvaion', apiUrl: '' }))
      .toBe('<script src="https://m.example.com/milvaion/milvaion-chat.js" data-token="tok" data-title="Say &quot;hi&quot;" async></script>')
    expect(embedSnippet({ token: 'tok', origin: 'https://m.example.com', base: '', apiUrl: 'https://api.example.com' }))
      .toBe('<script src="https://m.example.com/milvaion-chat.js" data-token="tok" data-api="https://api.example.com" async></script>')
  })

  it('describe a page in the list', () => {
    expect(pageSource({ config: { title: 'Help', allowedOrigins: ['https://a.com'] } })).toBe('Help · https://a.com')
    expect(pageSource({ config: {} })).toBe('Any site')
  })
})

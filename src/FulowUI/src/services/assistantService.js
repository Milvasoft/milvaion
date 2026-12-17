import api from './api'
import authService from './authService'
import { apiLanguage, t } from '../i18n'

// Reads a server-sent event stream. axios cannot stream in the browser, so this uses fetch with the same base and token.
async function* stream(path, body, signal) {
  const post = () => fetch(`${api.defaults.baseURL}${path}`, {
    method: 'POST',
    signal,
    headers: { 'Content-Type': 'application/json', 'Accept-Language': apiLanguage(), Authorization: `Bearer ${authService.getAccessToken()}` },
    body: JSON.stringify(body)
  })

  let response = await post()

  // 419: the token has expired. Refresh it once, as the axios client does.
  if (response.status === 419 && await authService.refreshToken()) response = await post()

  if (!response.ok || !response.body) throw new Error(response.status === 403 ? t('assistant:errors.notAllowed') : t('common:errors.requestFailedStatus', { status: response.status }))

  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader()
  let buffer = ''

  while (true) {
    const { value, done } = await reader.read()
    if (done) return

    buffer += value

    let end
    while ((end = buffer.indexOf('\n\n')) >= 0) {
      const line = buffer.slice(0, end)
      buffer = buffer.slice(end + 2)
      if (line.startsWith('data: ')) yield JSON.parse(line.slice(6))
    }
  }
}

export const assistantService = {
  getSettings: async () => api.get('/aiassistant/settings'),
  getConversations: async () => api.get('/aiassistant/conversations'),
  getConversation: async (conversationId) => api.get('/aiassistant/conversations/conversation', { params: { conversationId } }),
  deleteConversation: async (conversationId) => api.delete('/aiassistant/conversations/conversation', { params: { conversationId } }),
  // Stops the assistant working on a conversation; the work otherwise goes on when the page is left.
  stop: async (conversationId) => api.post('/aiassistant/conversations/stop', null, { params: { conversationId } }),
  // A file attached to a message, as a Blob.
  getAttachment: async (conversationId, attachmentId) => api.get('/aiassistant/conversations/attachment', { params: { conversationId, attachmentId }, responseType: 'blob' }),
  getMemories: async () => api.get('/aiassistant/memories'),
  saveMemory: async (memory) => api.post('/aiassistant/memories', memory),
  deleteMemory: async (id, forProject) => api.delete('/aiassistant/memories/memory', { params: { id, forProject } }),
  getAgentSettings: async () => api.get('/aiagent/settings'),
  saveAgentSettings: async (settings) => api.put('/aiagent/settings', settings),
  getAgentTasks: async () => api.get('/aiagent/tasks'),
  decideAgentProposal: async (id, apply) => api.post('/aiagent/proposals/decision', { id, apply }),
  // The guided tour: one step from the screen as it is now, how a tour ended, and what tours measured.
  tourNext: async (body) => api.post('/aiassistant/tour/next', body),
  tourFinish: async (body) => api.post('/aiassistant/tour/finish', body),
  tourStats: async () => api.get('/aiassistant/tour/stats'),
  send: (body, signal) => stream('/aiassistant/messages', body, signal),
  decide: (body, signal) => stream('/aiassistant/decisions', body, signal)
}

export default assistantService

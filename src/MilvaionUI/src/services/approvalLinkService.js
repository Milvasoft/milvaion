import api from './api'

// The confirmation page of approval links. Only POST: opening a link must never answer it.
export const approvalLinkService = {
  view: async (token) => api.post('/approvallinks/view', { token }),

  respond: async (token, approved, comment) => api.post('/approvallinks/respond', { token, approved, comment }),
}

export default approvalLinkService

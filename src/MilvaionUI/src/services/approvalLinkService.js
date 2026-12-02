import api from './api'

const PENDING_KEY = 'pendingApprovalLink'

// The page of approval links. Only POST: opening a link must never answer it.
export const approvalLinkService = {
  // For a visitor who is not signed in.
  view: async (token) => api.post('/approvallinks/view', { token }),

  // For the signed-in user.
  open: async (token) => api.post('/approvallinks/open', { token }),

  respond: async (token, approved, comment) => api.post('/approvallinks/respond', { token, approved, comment }),

  // Without a sign-in, where the approval allows it.
  respondAsLink: async (token, approved, comment) => api.post('/approvallinks/respond/link', { token, approved, comment }),

  // Survives the sign-in, which may leave for an identity provider and come back. Kept for this tab only.
  keepPending: (token) => { try { sessionStorage.setItem(PENDING_KEY, token) } catch { /* the link has to be opened again */ } },

  getPending: () => { try { return sessionStorage.getItem(PENDING_KEY) } catch { return null } },

  clearPending: () => { try { sessionStorage.removeItem(PENDING_KEY) } catch { /* nothing was kept */ } },
}

/** Where to go after a sign-in: back to an approval link that asked for it, or to `fallback`. */
export const afterSignInPath = (fallback) => (approvalLinkService.getPending() ? '/approvals/link' : fallback)

export default approvalLinkService

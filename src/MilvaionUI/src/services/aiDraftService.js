import api from './api'

// AI drafts of workflows, fixes, forms and app pages. Nothing is sent to a provider before draft is called, and nothing
// is saved by either call: the draft comes back for the user to review.
export const aiDraftService = {
  // What a draft would send, word for word, and the connections that can be picked.
  preview: async (request) => {
    return api.post('/aidrafts/preview', request)
  },

  // Sends what preview showed; the provider may charge for it.
  draft: async (request, connectionId, previewHash) => {
    return api.post('/aidrafts', { ...request, connectionId, previewHash })
  },

  // Checks a workflow with the rules a save applies. Saves nothing.
  validateWorkflow: async (payload) => {
    return api.post('/workflows/workflow/validate', { workflow: payload })
  },
}

export default aiDraftService

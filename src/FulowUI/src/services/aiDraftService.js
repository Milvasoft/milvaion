import api from './api'

// Checks for drafts the assistant proposes to an editor. Nothing is saved.
export const aiDraftService = {
  // Checks a workflow with the rules a save applies.
  validateWorkflow: async (payload) => {
    return api.post('/workflows/workflow/validate', { workflow: payload })
  },
}

export default aiDraftService

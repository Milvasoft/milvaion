import api from './api'

// Git sync of the current project: jobs, workflows and calendars as files in a branch.
export const gitSyncService = {
  getConnection: async () => api.get('/gitsync/connection'),

  saveConnection: async (connection) => api.put('/gitsync/connection', connection),

  deleteConnection: async () => api.delete('/gitsync/connection'),

  // Reads the branch; changes nothing in the project.
  planPull: async () => api.post('/gitsync/pull/plan', {}),

  // keys: the items to apply; commit: the commit of the reviewed plan.
  pull: async (commit, keys) => api.post('/gitsync/pull', { commit, keys }),

  push: async (message, force = false) => api.post('/gitsync/push', { message, force })
}

export default gitSyncService

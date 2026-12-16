import api from './api'

// Rate limits and concurrency groups of the current project.
export const limitService = {
  getAll: async () => api.get('/limits'),

  // topKeys: how many keys of a per-key limit to return.
  getUsage: async (topKeys = 10) => api.get('/limits/usage', { params: { topKeys } }),

  saveRateLimit: async (limit) => api.put('/limits/rate', limit),

  deleteRateLimit: async (id) => api.delete('/limits/rate', { params: { id } }),

  saveConcurrencyGroup: async (group) => api.put('/limits/concurrency', group),

  deleteConcurrencyGroup: async (id) => api.delete('/limits/concurrency', { params: { id } }),
}

export default limitService

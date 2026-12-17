import api from './api'

// The key/value store of the current project: state jobs and workflows keep between runs.
export const kvService = {
  getAll: async (params = {}) => {
    const requestBody = {
      pageNumber: params.pageNumber || 1,
      rowCount: params.rowCount || 200,
      sorting: {
        sortBy: params.sortBy || 'Key',
        type: params.sortType ?? 0
      },
      ...params
    }
    return api.patch('/kv', requestBody)
  },

  getNamespaces: async () => api.get('/kv/namespaces'),

  get: async (namespace, key) => api.get('/kv/entry', { params: { namespace, key } }),

  // expectedVersion: write only at that version (0: only if absent); null writes regardless.
  set: async (entry) => api.put('/kv/entry', entry),

  increment: async (entry) => api.post('/kv/entry/increment', entry),

  delete: async (namespace, key, expectedVersion = null) => api.delete('/kv/entry', {
    params: { namespace, key, ...(expectedVersion != null ? { expectedVersion } : {}) }
  })
}

export default kvService

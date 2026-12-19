import api from './api'

// AI connections of the current project. The key stays in a project secret; only the secret's name travels.
export const aiConnectionService = {
  getAll: async (params = {}) => {
    const requestBody = {
      pageNumber: params.pageNumber || 1,
      rowCount: params.rowCount || 200,
      sorting: {
        sortBy: params.sortBy || 'Name',
        type: params.sortType ?? 0
      },
      ...params
    }
    return api.patch('/aiconnections', requestBody)
  },

  // Whether the user may create connections and change their provider, base URL and secret.
  getSettings: async () => {
    return api.get('/aiconnections/settings')
  },

  create: async (connection) => {
    return api.post('/aiconnections/connection', connection)
  },

  update: async (id, connection) => {
    return api.put('/aiconnections/connection', { id, ...connection })
  },

  delete: async (connectionId) => {
    return api.delete('/aiconnections/connection', { params: { connectionId } })
  },

  // The connection picked where the user has not chosen another.
  setDefault: async (connectionId) => {
    return api.put('/aiconnections/connection/default', { connectionId })
  },

  // Calls the provider. Run it only when the user asks for it.
  test: async (connectionId) => {
    return api.post('/aiconnections/connection/test', { connectionId })
  }
}

export default aiConnectionService

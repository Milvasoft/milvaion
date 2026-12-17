import api from './api'

// Database secrets of the current project. Values go in on create/update and never come back out.
export const secretService = {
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
    return api.patch('/secrets', requestBody)
  },

  getSettings: async () => {
    return api.get('/secrets/settings')
  },

  create: async (secret) => {
    return api.post('/secrets/secret', secret)
  },

  // An empty value keeps the stored one.
  update: async (id, secret) => {
    return api.put('/secrets/secret', { id, ...secret })
  },

  delete: async (secretId) => {
    return api.delete('/secrets/secret', { params: { secretId } })
  }
}

export default secretService

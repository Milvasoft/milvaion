import api from './api'

// Connectors and the connections of the current project. Connections hold the names of secrets, never their values.
export const connectorService = {
  getCatalog: async () => api.get('/connectors'),

  getSettings: async () => api.get('/connectors/settings'),

  getConnections: async (params = {}) => api.patch('/connectors/connections', {
    pageNumber: 1,
    rowCount: 500,
    sorting: { sortBy: 'Name', type: 0 },
    ...params
  }),

  createConnection: async (connection) => api.post('/connectors/connection', connection),

  updateConnection: async (id, connection) => api.put('/connectors/connection', { id, ...connection }),

  deleteConnection: async (connectionId) => api.delete('/connectors/connection', { params: { connectionId } }),

  // Sends the request through the HTTP worker. Run it only when the user asks for it.
  testAction: async (connectionId, action, input) => api.post('/connectors/connection/test', { connectionId, action, input }),

  // Returns the address of the provider's sign-in page.
  startSignIn: async (connectionId, auth, returnUrl) => api.post('/connectors/connection/oauth/start', { connectionId, auth, returnUrl }),

  // Either `document` (JSON text) or `url`.
  importConnector: async ({ key, name, document, url }) => api.post('/connectors/import', { key, name, document, url }),

  deleteConnector: async (key) => api.delete('/connectors/connector', { params: { key } })
}

export default connectorService

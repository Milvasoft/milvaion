import api from './api'

// Imports from other schedulers. The files are sent as text; the API reads them, never runs them,
// and answers with secret references in place of the credentials it finds.
export const importService = {
  // The plan: every item as converted, needs attention or unsupported. Changes nothing.
  plan: async (request) => api.post('/imports/plan', request),

  // Plans again on the server and creates the selected items in the current project.
  apply: async (request) => api.post('/imports/apply', request),

  // The generated files (job stubs, Command and SQL worker configuration) as a base64 zip.
  files: async (request) => api.post('/imports/files', request),

  // What earlier imports created in the current project.
  items: async (source) => api.get('/imports/items', { params: source ? { Source: source } : {} }),
}

export default importService

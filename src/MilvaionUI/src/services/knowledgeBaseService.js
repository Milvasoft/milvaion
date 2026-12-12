import api from './api'

/**
 * Knowledge bases of the current project: documents cut into chunks and embedded through an AI
 * connection, so that agents and workflows can search them by meaning.
 */
export const knowledgeBaseService = {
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
    return api.patch('/knowledgebases', requestBody)
  },

  create: async (knowledgeBase) => {
    return api.post('/knowledgebases/knowledgebase', knowledgeBase)
  },

  update: async (id, knowledgeBase) => {
    return api.put('/knowledgebases/knowledgebase', { id, ...knowledgeBase })
  },

  delete: async (knowledgeBaseId) => {
    return api.delete('/knowledgebases/knowledgebase', { params: { knowledgeBaseId } })
  },

  getDocuments: async (knowledgeBaseId) => {
    return api.get('/knowledgebases/documents', { params: { knowledgeBaseId } })
  },

  /** Adds text or an uploaded file (a milvaion:// ref). Chunking and embedding run afterwards. */
  addDocument: async (document) => {
    return api.post('/knowledgebases/documents', document)
  },

  deleteDocument: async (documentId) => {
    return api.delete('/knowledgebases/documents', { params: { documentId } })
  },

  /** Embeds the query, so it calls the provider of the base's connection. */
  search: async (request) => {
    return api.post('/knowledgebases/search', request)
  }
}

export default knowledgeBaseService

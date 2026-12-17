import api from './api'

/**
 * Searches the records of the current project by name: jobs, workflows, workers, triggers, AI
 * connections, connectors and knowledge bases. The API returns only the kinds the user may list,
 * at most `limit` of each, and nothing for a term shorter than two characters.
 */
export const searchService = {
  search: async (term, { limit = 5, signal } = {}) => {
    return api.get('/search', { params: { term, limit }, signal })
  },
}

export default searchService

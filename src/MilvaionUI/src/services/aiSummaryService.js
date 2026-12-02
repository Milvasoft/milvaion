import api from './api'

// AI summaries of logs and reports. Nothing is sent to a provider before summarize is called.
export const aiSummaryService = {
  preview: async (request) => {
    return api.get('/aisummaries/preview', { params: request })
  },

  summarize: async (request, connectionId, preview) => {
    return api.post('/aisummaries', { ...request, since: preview.since, until: preview.until, connectionId, previewHash: preview.hash })
  }
}

export default aiSummaryService

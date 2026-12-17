import api from './api'

// AI analysis of a failed execution. Nothing is sent to a provider before analyze is called.
export const aiFailureAnalysisService = {
  preview: async (occurrenceId) => {
    return api.get('/aifailureanalysis/preview', { params: { occurrenceId } })
  },

  analyze: async (occurrenceId, connectionId, previewHash) => {
    return api.post('/aifailureanalysis', { occurrenceId, connectionId, previewHash })
  }
}

export default aiFailureAnalysisService

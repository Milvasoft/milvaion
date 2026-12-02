import api from './api'

// AI evaluations of the current project.
export const aiEvalService = {
  getDatasets: async () => {
    return api.get('/aievals/datasets')
  },

  getDataset: async (datasetId) => {
    return api.get('/aievals/datasets/dataset', { params: { datasetId } })
  },

  createDataset: async (dataset) => {
    return api.post('/aievals/datasets/dataset', dataset)
  },

  updateDataset: async (id, dataset) => {
    return api.put('/aievals/datasets/dataset', { id, ...dataset })
  },

  deleteDataset: async (datasetId) => {
    return api.delete('/aievals/datasets/dataset', { params: { datasetId } })
  },

  getRuns: async (datasetId) => {
    return api.get('/aievals/runs', { params: { datasetId } })
  },

  getRun: async (runId) => {
    return api.get('/aievals/runs/run', { params: { runId } })
  },

  // Calls AI connections. Run it only when the user asks for it.
  startRun: async (run) => {
    return api.post('/aievals/runs/run', run)
  },

  cancelRun: async (runId) => {
    return api.post('/aievals/runs/run/cancel', { runId })
  },

  deleteRun: async (runId) => {
    return api.delete('/aievals/runs/run', { params: { runId } })
  }
}

export default aiEvalService

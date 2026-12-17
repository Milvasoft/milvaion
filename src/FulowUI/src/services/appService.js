import api from './api'

// Apps of the current project: pages of components that run workflows and show their results. The token of an
// app's address is answered once, by create and rotate; it cannot be read again.
export const appService = {
  getAll: async (params = {}) => api.patch('/apps', {
    pageNumber: params.pageNumber || 1,
    rowCount: params.rowCount || 200,
    sorting: { sortBy: params.sortBy || 'Name', type: params.sortType ?? 0 },
    ...params,
  }),

  getById: async (appId) => api.get('/apps/app', { params: { appId } }),

  /** Answers `{ id, token, path }`. */
  create: async (app) => api.post('/apps/app', app),

  /** Update replaces the whole app: send every field. */
  update: async (id, app) => api.put('/apps/app', { id, ...app }),

  /** A new address; the old one stops working. Answers `{ id, token, path }`. */
  rotate: async (appId) => api.post('/apps/app/rotate', null, { params: { appId } }),

  delete: async (appId) => api.delete('/apps/app', { params: { appId } }),

  // The saved app as its visitors see it, for the preview of the designer.
  preview: {
    describe: async (appId) => api.post('/apps/app/preview/describe', {}, { params: { appId } }),
    run: async (appId, componentId, input, action) => api.post('/apps/app/preview/run', { componentId, input, ...(action ? { action } : {}) }, { params: { appId } }),
    result: async (appId, runId, componentId, action) => api.post(`/apps/app/preview/run/${runId}`, { componentId, ...(action ? { action } : {}) }, { params: { appId } }),
    data: async (appId, componentId) => api.post('/apps/app/preview/data', { componentId }, { params: { appId } }),
  },
}

export default appService

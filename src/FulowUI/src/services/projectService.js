import api from './api'
import { PROJECT_HEADER } from './projectState'

/** Runs a request in another project than the current one. */
export const inProject = (slug) => ({ headers: { [PROJECT_HEADER]: slug } })

export const projectService = {
  /**
   * The projects the signed-in user can work in. Asked without a project, so a remembered one
   * the user lost access to does not make the question itself fail.
   */
  getMine: () => api.get('/projects/mine', { headers: { [PROJECT_HEADER]: '' } }),

  getAll: (includeUsage = true) => api.get('/projects', { params: { includeUsage } }),

  get: (id) => api.get('/projects/project', { params: { id } }),

  create: (project) => api.post('/projects/project', project),

  update: (project) => api.put('/projects/project', project),

  archive: (id) => api.put('/projects/project/archive', { id }),

  restore: (id) => api.put('/projects/project/restore', { id }),

  remove: (id, confirmSlug) => api.delete('/projects/project', { params: { id, confirmSlug } }),

  getMembers: (projectId) => api.get('/projects/project/members', { params: { projectId } }),

  saveMember: (projectId, userId, roleId) => api.put('/projects/project/members', { projectId, userId, roleId }),

  removeMember: (projectId, userId) => api.delete('/projects/project/members', { params: { projectId, userId } }),

  getRoleOptions: () => api.get('/projects/roles'),

  findUsers: (projectId, search) => api.get('/projects/project/members/candidates', { params: { projectId, search } }),

  planMove: (request) => api.post('/projects/move/plan', request),

  move: (request) => api.post('/projects/move', request),

  setEnabled: (enabled) => api.put('/projects/feature', { enabled }),
}

export default projectService

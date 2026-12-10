import api from './api'
import { resolveFileUrl } from '../utils/fileRefs'

// Files of the current project: what jobs and workflow steps wrote, and uploads for job data fields.
export const fileService = {
  /** Files of an occurrence or a workflow run. */
  list: async ({ occurrenceId, workflowRunId } = {}) => api.get('/files', { params: { occurrenceId, workflowRunId } }),

  get: async (fileId) => api.get('/files/file', { params: { fileId } }),

  /**
   * Uploads a file through the API and returns the stored file (with its ref).
   * @param {File} file
   * @param {{ occurrenceId?: string, workflowRunId?: string, retentionDays?: number, onProgress?: (fraction: number) => void }} [options]
   */
  upload: async (file, { occurrenceId, workflowRunId, retentionDays, onProgress } = {}) => {
    const form = new FormData()
    form.append('file', file, file.name)
    if (occurrenceId) form.append('occurrenceId', occurrenceId)
    if (workflowRunId) form.append('workflowRunId', workflowRunId)
    if (retentionDays !== undefined && retentionDays !== null) form.append('retentionDays', String(retentionDays))

    return api.post('/files/upload', form, {
      headers: { 'Content-Type': 'multipart/form-data' },
      // Large files take longer than the default timeout of ordinary requests.
      timeout: 0,
      onUploadProgress: onProgress ? (event) => event.total && onProgress(event.loaded / event.total) : undefined,
    })
  },

  /** A short-lived download URL, by file id or ref, ready for the browser. */
  downloadUrl: async ({ fileId, ref } = {}) => {
    const response = await api.get('/files/download/url', { params: { fileId, ref } })
    // The interceptor returns the API's envelope: { isSuccess, data: { url, file, expiresAt } }.
    const url = response?.data?.url

    return url ? resolveFileUrl(url, api.defaults.baseURL) : null
  },

  delete: async (fileId) => api.delete('/files/file', { params: { fileId } }),
}

/** Opens a file's download in the browser. The URL is signed, so it needs no sign-in header. */
export async function downloadFile({ fileId, ref }) {
  const url = await fileService.downloadUrl({ fileId, ref })

  if (!url) throw new Error('No download URL')

  const link = document.createElement('a')
  link.href = url
  link.rel = 'noopener'
  document.body.appendChild(link)
  link.click()
  link.remove()
}

export default fileService

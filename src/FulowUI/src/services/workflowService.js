import api from './api'

const wrapForUpdate = (value, isUpdated = true) => ({
  value: value ?? null,
  isUpdated
})

// The update endpoint takes every field wrapped so partial updates are possible. Callers keep passing a plain
// object; the wrapping happens here, and only the keys actually present are marked as updated.
const buildUpdatePayload = (workflowId, workflowData) => {
  const payload = { workflowId }

  const fields = [
    'name',
    'description',
    'tags',
    'isActive',
    'failureStrategy',
    'maxStepRetries',
    'maxRetryAfter',
    'timeoutSeconds',
    'cronExpression',
    'steps',
    'edges',
    'inputSchema',
    'notes',
    'timeZoneId',
    'overlapPolicy',
    'maxConcurrentRuns',
    'concurrencyKey',
    'concurrencyGroup',
    'deadlineSeconds',
    'scheduleInput',
    'exposeAsTool'
  ]

  // A field that is not supplied is left out: the server reads it as not updated. Sending it as { value: null } would
  // not bind for a field such as failureStrategy, whose value cannot be null, and the whole request would be refused.
  for (const field of fields) {
    if (Object.hasOwn(workflowData, field)) payload[field] = wrapForUpdate(workflowData[field])
  }

  // False keeps steps, edges, schema and notes as a draft; the published version stays.
  if (Object.hasOwn(workflowData, 'publish')) payload.publish = workflowData.publish

  return payload
}

export const workflowService = {
  // Get all workflows
  getAll: async (params = {}) => {
    const requestBody = {
      pageNumber: 1,
      rowCount: 100000,
      ...params,
      sorting: {
        sortBy: "Id",
        type: 1
      }
    }
    return api.patch('/workflows', requestBody)
  },

  // Get workflow by ID
  getById: async (workflowId) => {
    return api.get('/workflows/workflow', { params: { workflowId } })
  },

  // The template gallery: workflows to start from, each with the request that creates it.
  getTemplates: async () => api.get('/workflows/templates'),

  // Create new workflow
  create: async (workflowData) => {
    return api.post('/workflows/workflow', workflowData)
  },

  // Update workflow. Only the keys present in workflowData are changed.
  update: async (workflowId, workflowData) => {
    return api.put('/workflows/workflow', buildUpdatePayload(workflowId, workflowData))
  },

  // Pause or resume a workflow without touching its definition. Works while runs are in progress, which a full
  // definition update deliberately does not.
  setActive: async (workflowId, isActive) => {
    return api.put('/workflows/workflow', buildUpdatePayload(workflowId, { isActive }))
  },

  // Delete workflow
  delete: async (workflowId) => {
    return api.delete('/workflows/workflow', {
      params: { WorkflowId: workflowId }
    })
  },

  // Runs the draft (or one step of it, by key) as a test; published runs and triggers are not affected.
  test: async ({ workflowId, stepKey = null, input = undefined, pinnedOutputs = null }) => {
    const payload = { workflowId }
    if (stepKey) payload.stepKey = stepKey
    if (input !== undefined) payload.input = input
    // Outputs pinned in the editor: those steps are not run, their pinned output is their result.
    if (pinnedOutputs) payload.pinnedOutputs = pinnedOutputs
    return api.post('/workflows/workflow/test', payload)
  },

  // Trigger workflow run. With executeAt (UTC ISO string) the run starts once at that time.
  trigger: async (workflowId, reason = 'Manual trigger', stepJobData = null, executeAt = null, input = undefined) => {
    const payload = { workflowId, reason }
    if (input !== undefined)
      payload.input = input
    if (stepJobData && Object.keys(stepJobData).length > 0)
      payload.stepJobData = stepJobData
    if (executeAt)
      payload.executeAt = executeAt
    return api.post('/workflows/workflow/trigger', payload)
  },

  // Move a run that was triggered for later and has not started yet
  rescheduleRun: async (workflowRunId, executeAt) => {
    return api.put('/workflows/workflow/run/schedule', { workflowRunId, executeAt })
  },

  // What an expression template evaluates to with the given data. The API evaluates it.
  previewExpression: async (template, context, signal) => {
    return api.post('/workflows/expressions/preview', { template, context }, { signal })
  },

  // Runs a Transform configuration on sample data. Answers { expression, result, error, durationMs }.
  previewTransform: async (config, sample, signal) => api.post('/workflows/transforms/preview', { config, sample }, { signal }),

  // Makes the job behind an inline step a job of its own. Answers the job's id.
  promoteStep: async ({ workflowId, stepId, jobName = null }) => api.post('/workflows/workflow/steps/promote', { workflowId, stepId, jobName }),

  // Makes the draft the published version. Answers the new version.
  publish: async (workflowId) => api.post('/workflows/workflow/publish', { workflowId }),

  // Copies an earlier version into the draft.
  restore: async (workflowId, version) => api.post('/workflows/workflow/restore', { workflowId, version }),

  discardDraft: async (workflowId) => api.delete('/workflows/workflow/draft', { params: { workflowId } }),

  // `from` and `to`: a version number, 'published' or 'draft'.
  diff: async (workflowId, from = 'published', to = 'draft') => api.get('/workflows/workflow/diff', { params: { workflowId, from, to } }),

  // A finished run again; with fromStepId only from that step on.
  rerun: async ({ runId, fromStepId = null, useOriginalVersion = null, reason = null }) =>
    api.post('/workflows/runs/rerun', { runId, fromStepId, useOriginalVersion, reason }),

  // An event for the WaitForEvent steps of the project that wait for it. The answer is how many took it.
  sendEvent: async ({ eventName, correlation = null, payload = null }) => api.post('/workflows/events', { eventName, correlation, payload }),

  // Approvals of the project that wait for the signed-in user: those it holds an approver role of.
  getApprovals: async ({ workflowId = null, runId = null } = {}) => api.patch('/workflows/approvals', { workflowId, runId }),

  respondToApproval: async ({ approvalId, approved, comment = null, form = null }) =>
    api.post('/workflows/approvals/respond', { approvalId, approved, comment, form }),

  // Addresses of the MCP servers Agent steps may call (FulowConfig:Agents:AllowedMcpServers).
  getAllowedMcpServers: async () => api.get('/workflows/agents/mcp-servers'),

  // Approve or refuse a tool call of an Agent step that waits for a decision.
  decideAgentCall: async ({ stepRunId, index, approve }) => api.post('/workflows/agents/decisions', { stepRunId, index, approve }),

  getTriggers: async (workflowId) => api.get('/workflows/workflow/triggers', { params: { workflowId } }),

  // Answers the token once, with the path it is used on.
  createTrigger: async (trigger) => api.post('/workflows/workflow/triggers', trigger),

  // resetState is a plain flag; every other field is wrapped as a partial update.
  updateTrigger: async (triggerId, { resetState, ...changes }) => api.put('/workflows/workflow/triggers', {
    triggerId,
    ...Object.fromEntries(Object.entries(changes).map(([key, value]) => [key, wrapForUpdate(value)])),
    ...(resetState ? { resetState: true } : {}),
  }),

  // Tries the settings of an event trigger (saved or not) without starting a run.
  testTrigger: async ({ workflowId, triggerId, kind, config }) => api.post('/workflows/workflow/triggers/test', { workflowId, triggerId, kind, config }),

  rotateTrigger: async (triggerId) => api.post('/workflows/workflow/triggers/rotate', { triggerId }),

  // The OpenAPI document of the endpoint triggers of the current project.
  getEndpointsOpenApi: async () => api.get('/endpoints/openapi.json'),

  deleteTrigger: async (triggerId) => api.delete('/workflows/workflow/triggers', { params: { triggerId } }),

  // Cancel workflow run
  cancelRun: async (workflowRunId, reason = 'Manual cancellation') => {
    return api.post('/workflows/workflow/cancel', { workflowRunId, reason })
  },

  // Get workflow runs
  getRuns: async (workflowId = null, params = {}) => {
    const requestBody = {
      pageNumber: params.pageNumber || 1,
      rowCount: params.rowCount || 20,
      workflowId,
      sorting: {
        sortBy: "Id",
        type: 1
      }
    }
    return api.patch('/workflows/runs', requestBody)
  },

  // Get workflow run detail (with step states for DAG visualization)
  getRunDetail: async (runId) => {
    return api.get('/workflows/runs/run', { params: { runId } })
  },
}

export default workflowService

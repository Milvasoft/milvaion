/**
 * SubWorkflow steps and runs started by them. No React in here.
 */

export const SUB_WORKFLOW = 8

/**
 * The input schema of a version of a workflow: the published one, or one of its earlier versions,
 * which keep theirs. Null when it has none or the version is not known.
 */
export function schemaOfVersion(workflow, version) {
  if (!workflow) return null
  if (version == null || version === workflow.version) return workflow.inputSchema ?? null

  const snapshot = (workflow.workflowVersions ?? []).find(v => v.version === version)

  return snapshot?.inputSchema ?? null
}

/** The versions a step can run, newest first: the published one and the earlier ones. */
export function versionsOf(workflow) {
  if (!workflow) return []

  const earlier = (workflow.workflowVersions ?? []).map(v => v.version).filter(v => Number.isInteger(v) && v !== workflow.version)

  return [workflow.version, ...new Set(earlier)].sort((a, b) => b - a)
}

/** The address of a run; a run of another workflow needs that workflow's id. */
export const runPath = (workflowId, runId) => workflowId ? `/workflows/${workflowId}/runs/${runId}` : `/workflow-runs/${runId}`

/** What a SubWorkflow step's card says it runs. */
export function subWorkflowLabel(config, workflowName) {
  if (!config?.workflowId) return null

  const name = workflowName ?? 'a workflow'

  return config.version != null ? `${name} · v${config.version}` : `${name} · published`
}

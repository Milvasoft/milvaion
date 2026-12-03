/**
 * SubWorkflow steps and runs started by them. No React in here.
 */

export const SUB_WORKFLOW = 8
export const FOR_EACH = 7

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

const MAX_SAMPLE = 120

/**
 * What the items expression of a ForEach gives in the last run, in words, and its first item.
 * `preview` is what the expression preview reports.
 */
export function itemsSummary(items, preview) {
  if (!items?.trim()) return { text: 'One expression that gives a list, at most 1000 items.', problem: false, first: undefined }

  switch (preview?.state) {
    case 'value': {
      if (!Array.isArray(preview.value)) return { text: `In the last run this gives ${preview.type ?? typeof preview.value}, not a list: the step would fail.`, problem: true, first: undefined }

      const count = preview.value.length

      if (count === 0) return { text: 'In the last run this gives an empty list: the step goes on through done at once.', problem: false, first: undefined }

      const first = JSON.stringify(preview.value[0]) ?? 'null'

      return {
        text: `In the last run this gives ${count} item${count === 1 ? '' : 's'}${count > 1000 ? ', more than the 1000 a ForEach takes' : ''}. The first: ${first.length > MAX_SAMPLE ? `${first.slice(0, MAX_SAMPLE)}…` : first}`,
        problem: count > 1000,
        first: preview.value[0],
      }
    }

    case 'error': return { text: preview.message ?? 'The expression cannot be evaluated.', problem: true, first: undefined }
    case 'loading': return { text: 'Evaluating against the last run…', problem: false, first: undefined }
    default: return { text: 'Evaluated when the step starts; a list of at most 1000 items.', problem: false, first: undefined }
  }
}

/** Progress of a ForEach from its iterations: how many ended, failed and are running. */
export function iterationProgress(iterations) {
  const list = iterations ?? []
  const count = (statuses) => list.filter(i => statuses.includes(i.status)).length

  return {
    total: list.length,
    done: count([2, 3, 4, 5]),
    succeeded: count([2]),
    failed: count([3, 5]),
    running: count([1]),
    pending: count([0, 6]),
  }
}

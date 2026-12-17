/**
 * SubWorkflow steps and runs started by them. No React in here.
 */

import { t } from '../../i18n'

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

  const name = workflowName ?? t('workflows:subWorkflows.aWorkflow')

  return config.version != null
    ? t('workflows:subWorkflows.labelVersion', { name, version: config.version })
    : t('workflows:subWorkflows.labelPublished', { name })
}

const MAX_SAMPLE = 120

/**
 * What the items expression of a ForEach gives in the last run, in words, and its first item.
 * `preview` is what the expression preview reports.
 */
export function itemsSummary(items, preview) {
  if (!items?.trim()) return { text: t('workflows:subWorkflows.items.hint'), problem: false, first: undefined }

  switch (preview?.state) {
    case 'value': {
      if (!Array.isArray(preview.value)) return { text: t('workflows:subWorkflows.items.notList', { type: preview.type ?? typeof preview.value }), problem: true, first: undefined }

      const count = preview.value.length

      if (count === 0) return { text: t('workflows:subWorkflows.items.empty'), problem: false, first: undefined }

      const json = JSON.stringify(preview.value[0]) ?? 'null'
      const first = json.length > MAX_SAMPLE ? `${json.slice(0, MAX_SAMPLE)}…` : json

      return {
        text: count > 1000
          ? t('workflows:subWorkflows.items.givesTooMany', { total: count, first })
          : t('workflows:subWorkflows.items.gives', { count, first }),
        problem: count > 1000,
        first: preview.value[0],
      }
    }

    case 'error': return { text: preview.message ?? t('workflows:subWorkflows.items.cannotEvaluate'), problem: true, first: undefined }
    case 'loading': return { text: t('workflows:subWorkflows.items.evaluating'), problem: false, first: undefined }
    default: return { text: t('workflows:subWorkflows.items.default'), problem: false, first: undefined }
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

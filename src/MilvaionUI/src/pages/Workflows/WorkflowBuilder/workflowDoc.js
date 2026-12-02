/**
 * Pure helpers for the workflow being edited: reading it from the API, writing it back and
 * reasoning about its graph. No React in here.
 */

import { autoLayout } from './autoLayout'

export const NODE_TYPE = { task: 0, condition: 1, merge: 2 }

/** The output a new connection leaves from when the user did not pick one. */
export function defaultSourceHandle(nodeType) {
  if (nodeType === NODE_TYPE.condition) return 'true'
  if (nodeType === NODE_TYPE.merge) return 'output'

  return null
}

/** The input a new connection arrives at when the user did not pick one. */
export function defaultTargetHandle(nodeType) {
  if (nodeType === NODE_TYPE.condition) return 'input'
  if (nodeType === NODE_TYPE.merge) return 'input-1'

  return null
}

/** `[{ sourceStepTempId, sourcePath, targetPath }]` to the JSON text the API stores. */
export function serializeMappings(mappings) {
  if (!mappings?.length) return null

  const obj = {}

  for (const m of mappings) {
    if (!m.sourcePath || !m.targetPath) continue

    // No source step means "any parent step", which the engine writes without a prefix.
    obj[m.sourceStepTempId ? `${m.sourceStepTempId}:${m.sourcePath}` : m.sourcePath] = m.targetPath
  }

  return Object.keys(obj).length ? JSON.stringify(obj) : null
}

export function deserializeMappings(json) {
  if (!json) return []

  try {
    const obj = typeof json === 'string' ? JSON.parse(json) : json

    return Object.entries(obj).map(([key, targetPath]) => {
      const colon = key.indexOf(':')

      return colon === -1
        ? { sourceStepTempId: '', sourcePath: key, targetPath }
        : { sourceStepTempId: key.slice(0, colon), sourcePath: key.slice(colon + 1), targetPath }
    })
  } catch {
    return []
  }
}

/** Steps of an API workflow in the shape the editor works on. */
export function stepsFromApi(workflow) {
  const steps = workflow.steps ?? []

  // A workflow created over the API or MCP has no saved positions.
  const needsLayout = steps.some(s => s.positionX == null || s.positionY == null)
  const layout = needsLayout ? autoLayout(steps, workflow.edges) : null

  return steps.map(s => ({
    tempId: s.id.toString(),
    nodeType: s.nodeType ?? NODE_TYPE.task,
    jobId: s.jobId || '',
    stepName: s.stepName || '',
    nodeConfigJson: s.nodeConfigJson || '',
    delaySeconds: s.delaySeconds || 0,
    jobDataOverride: s.jobDataOverride || '',
    dataMappings: deserializeMappings(s.dataMappings),
    positionX: s.positionX ?? layout?.get(s.id)?.x ?? 0,
    positionY: s.positionY ?? layout?.get(s.id)?.y ?? 0,
  }))
}

/** Edges of an API workflow. Edges have no id on the server, so one is made from their place. */
export function edgesFromApi(workflow) {
  return (workflow.edges ?? []).map((e, index) => ({
    id: `e-${e.sourceStepId}-${e.targetStepId}-${index}`,
    source: e.sourceStepId.toString(),
    target: e.targetStepId.toString(),
    sourceHandle: e.sourcePort || null,
    targetHandle: e.targetPort || null,
    label: e.label || '',
    edgeConfigJson: e.edgeConfigJson || null,
  }))
}

export function formFromApi(workflow) {
  return {
    name: workflow.name || '',
    description: workflow.description || '',
    tags: workflow.tags ? workflow.tags.split(',').map(t => t.trim()).filter(Boolean) : [],
    isActive: workflow.isActive,
    failureStrategy: workflow.failureStrategy ?? 0,
    maxStepRetries: workflow.maxStepRetries || 0,
    maxRetryAfter: workflow.maxRetryAfter ?? 10,
    timeoutSeconds: workflow.timeoutSeconds || '',
    cronExpression: workflow.cronExpression || '',
  }
}

/** The body of a create or update request. */
export function toPayload({ form, steps, edges }) {
  return {
    name: form.name.trim(),
    description: form.description.trim(),
    tags: form.tags.join(','),
    isActive: form.isActive,
    failureStrategy: Number(form.failureStrategy),
    maxStepRetries: Number(form.maxStepRetries) || 0,
    maxRetryAfter: Number(form.maxRetryAfter) || 0,
    timeoutSeconds: form.timeoutSeconds ? Number(form.timeoutSeconds) : null,
    cronExpression: form.cronExpression?.trim() || null,
    steps: steps.map((s, idx) => ({
      tempId: s.tempId,
      nodeType: s.nodeType ?? NODE_TYPE.task,
      jobId: s.jobId || null,
      stepName: s.stepName,
      order: idx + 1,
      nodeConfigJson: s.nodeConfigJson || null,
      delaySeconds: Number(s.delaySeconds) || 0,
      jobDataOverride: s.jobDataOverride || null,
      dataMappings: serializeMappings(s.dataMappings),
      positionX: s.positionX,
      positionY: s.positionY,
    })),
    edges: edges.map((e, idx) => ({
      tempId: e.id,
      sourceTempId: e.source,
      targetTempId: e.target,
      sourcePort: e.sourceHandle || null,
      targetPort: e.targetHandle || null,
      label: e.label?.trim() || null,
      order: idx + 1,
      edgeConfigJson: e.edgeConfigJson || null,
    })),
  }
}

/** The first thing that stops the workflow from being saved, or null. */
export function findSaveError({ form, steps, edges }) {
  if (!form.name.trim()) return 'Workflow name is required.'
  if (steps.length === 0) return 'At least one step is required.'

  for (const [index, step] of steps.entries()) {
    if (!step.stepName.trim()) return `Step #${index + 1} needs a name.`

    if (step.nodeType === NODE_TYPE.task && !step.jobId)
      return `Task step "${step.stepName}" has no job selected.`

    if (step.nodeType === NODE_TYPE.condition) {
      const outgoing = edges.filter(e => e.source === step.tempId)

      if (outgoing.length > 0 && !outgoing.some(e => e.sourceHandle === 'true' || e.sourceHandle === 'false'))
        return `Condition node "${step.stepName}" must use its true or false port.`
    }
  }

  return null
}

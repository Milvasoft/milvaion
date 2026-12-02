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

/**
 * A cycle in the graph as the ids of its steps in order, or null. Mirrors the check the API
 * makes on save, so a loop is reported while it is being drawn.
 */
export function findCycle(edges) {
  const next = new Map()

  for (const edge of edges) {
    if (!next.has(edge.source)) next.set(edge.source, [])
    next.get(edge.source).push(edge.target)
  }

  const done = new Set()

  for (const root of next.keys()) {
    const path = []
    const onPath = new Set()
    const stack = [{ id: root, leave: false }]

    while (stack.length > 0) {
      const { id, leave } = stack.pop()

      if (leave) {
        onPath.delete(id)
        path.pop()
        done.add(id)
        continue
      }

      if (onPath.has(id)) return path.slice(path.indexOf(id))
      if (done.has(id)) continue

      onPath.add(id)
      path.push(id)
      stack.push({ id, leave: true })

      for (const child of next.get(id) ?? []) stack.push({ id: child, leave: false })
    }
  }

  return null
}

/** The Task steps before a step, the closest first. */
export function upstreamTasks(steps, edges, stepId) {
  const order = []
  const seen = new Set([stepId])
  const queue = [stepId]

  for (let i = 0; i < queue.length; i++) {
    for (const edge of edges) {
      if (edge.target !== queue[i] || seen.has(edge.source)) continue

      seen.add(edge.source)
      queue.push(edge.source)
      order.push(edge.source)
    }
  }

  const byId = new Map(steps.map(s => [s.tempId, s]))

  return order.map(id => byId.get(id)).filter(s => s?.nodeType === NODE_TYPE.task)
}

/** Can `to` be reached from `from` along the edges? */
function reaches(edges, from, to) {
  const seen = new Set([from])
  const stack = [from]

  while (stack.length > 0) {
    const current = stack.pop()

    if (current === to) return true

    for (const edge of edges) {
      if (edge.source !== current || seen.has(edge.target)) continue

      seen.add(edge.target)
      stack.push(edge.target)
    }
  }

  return false
}

/**
 * Why a connection cannot be made, or null when it can.
 *
 * @param {object[]} edges Existing edges.
 * @param {{source: string, target: string, sourceHandle: string|null}} connection
 * @param {string|null} ignoreEdgeId The edge being moved, which must not count against itself.
 */
export function connectionProblem(edges, connection, ignoreEdgeId = null) {
  if (connection.source === connection.target) return 'A step cannot be connected to itself.'

  const others = edges.filter(e => e.id !== ignoreEdgeId)
  const port = connection.sourceHandle || null

  if (others.some(e => e.source === connection.source && e.target === connection.target && (e.sourceHandle || null) === port))
    return 'These steps are already connected.'

  if (reaches(others, connection.target, connection.source))
    return 'That connection would make a loop. A workflow must not lead back to a step that already ran.'

  return null
}

const TEMP_ID = /^step-\d+$/

/** Has the server not given this step its id yet? */
export const isTempId = (id) => TEMP_ID.test(id)

/**
 * Replaces step ids everywhere they occur. Used after a save, when the server has given the new
 * steps their ids: saving again under the temporary ids would create those steps a second time.
 */
export function remapStepIds(doc, ids) {
  const map = (id) => ids.get(id) ?? id
  const mapExpression = (json) => json?.replace(/\bstep-\d+(?=:)/g, map)

  return {
    ...doc,
    steps: doc.steps.map(s => ({
      ...s,
      tempId: map(s.tempId),
      nodeConfigJson: mapExpression(s.nodeConfigJson),
      dataMappings: s.dataMappings.map(m => ({ ...m, sourceStepTempId: map(m.sourceStepTempId) })),
    })),
    edges: doc.edges.map(e => ({ ...e, source: map(e.source), target: map(e.target) })),
  }
}

/** The document after one step changed, with its connections moved to ports it still has. */
export function withStep(doc, updated) {
  const current = doc.steps.find(s => s.tempId === updated.tempId)

  if (!current) return doc

  const edges = current.nodeType === updated.nodeType ? doc.edges : doc.edges.map(edge => {
    if (edge.source === updated.tempId) return { ...edge, sourceHandle: defaultSourceHandle(updated.nodeType) }
    if (edge.target === updated.tempId) return { ...edge, targetHandle: defaultTargetHandle(updated.nodeType) }

    return edge
  })

  return { ...doc, edges, steps: doc.steps.map(s => s.tempId === updated.tempId ? updated : s) }
}

/** The document without the given steps and edges, and without edges left hanging. */
export function without(doc, stepIds, edgeIds) {
  const steps = new Set(stepIds)
  const edges = new Set(edgeIds)

  const keptSteps = doc.steps.filter(s => !steps.has(s.tempId))
  const keptEdges = doc.edges.filter(e => !edges.has(e.id) && !steps.has(e.source) && !steps.has(e.target))

  // Nothing removed is not an edit.
  return keptSteps.length === doc.steps.length && keptEdges.length === doc.edges.length
    ? doc
    : { ...doc, steps: keptSteps, edges: keptEdges }
}

/** The expression of a Condition step, or an empty text. */
export function conditionExpressionOf(step) {
  try {
    const expression = JSON.parse(step.nodeConfigJson || '{}')?.expression

    return typeof expression === 'string' ? expression : ''
  } catch {
    return ''
  }
}

/**
 * The first thing that stops the workflow from being saved, as `{ message, stepId }`, or null.
 * `stepId` is the step to show, when the problem is in one. The API makes the same checks.
 */
export function findSaveError({ form, steps, edges }) {
  if (!form.name.trim()) return { message: 'Workflow name is required.' }
  if (steps.length === 0) return { message: 'At least one step is required.' }

  for (const [index, step] of steps.entries()) {
    const problem = (message) => ({ message, stepId: step.tempId })

    if (!step.stepName.trim()) return problem(`Step #${index + 1} needs a name.`)

    if (step.nodeType === NODE_TYPE.task && !step.jobId)
      return problem(`Task step "${step.stepName}" has no job selected.`)

    if (step.nodeType === NODE_TYPE.condition) {
      if (!conditionExpressionOf(step).trim())
        return problem(`Condition "${step.stepName}" needs an expression. Add at least one rule.`)

      if (upstreamTasks(steps, edges, step.tempId).length === 0)
        return problem(`Condition "${step.stepName}" has no task step before it to check.`)

      const outgoing = edges.filter(e => e.source === step.tempId)

      if (outgoing.length > 0 && !outgoing.some(e => e.sourceHandle === 'true' || e.sourceHandle === 'false'))
        return problem(`Condition node "${step.stepName}" must use its true or false port.`)
    }
  }

  const cycle = findCycle(edges)

  if (cycle) {
    const names = [...cycle, cycle[0]].map(id => steps.find(s => s.tempId === id)?.stepName || 'Unnamed step')

    return { message: `The workflow has a loop: ${names.join(' → ')}. Remove one of these connections.` }
  }

  return null
}

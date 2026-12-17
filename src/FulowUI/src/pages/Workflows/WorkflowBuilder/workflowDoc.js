/**
 * Pure helpers for the workflow being edited (definition version 2): reading it from the API,
 * writing it back and reasoning about its graph. No React in here.
 */

import { autoLayout } from './autoLayout'
import { isSingleExpression, renameStepInJson, renameStepInValue } from './expressions'
import { notesFromApi, notesToApi } from './notes'
import { parseSchema } from './inputSchema'
import { withPropertyOrder } from '../../../utils/schemaOrder'
import { agentConfigProblems } from '../agents'
import { t } from '../../../i18n'
import { isInlineTask, inlineTaskProblem } from './inlineTasks'
import { connectorCallOf } from './connectorSteps'
import { TRANSFORM_NODE_TYPE, defaultTransformConfig, transformProblem } from './transform'
import { KV_NODE_TYPE, defaultKvConfig, kvProblem } from './kvNode'
import { FILE_DATA_NODE_TYPE, defaultFileDataConfig, fileDataProblem } from './fileDataNode'
import { KNOWLEDGE_NODE_TYPE, defaultKnowledgeConfig, knowledgeProblem } from './knowledgeNode'

export const NODE_TYPE = { task: 0, condition: 1, merge: 2, switch: 3, delay: 4, waitForEvent: 5, approval: 6, forEach: 7, subWorkflow: 8, agent: 9, transform: TRANSFORM_NODE_TYPE, kvStore: KV_NODE_TYPE, fileData: FILE_DATA_NODE_TYPE, knowledge: KNOWLEDGE_NODE_TYPE, tryCatch: 60 }

/**
 * Steps whose input is sent on: a Task's to its job, a SubWorkflow's to the run it starts, a ForEach's to the run of each
 * item, a TryCatch's to the run of the steps inside it.
 */
export const takesInput = (step) => [NODE_TYPE.task, NODE_TYPE.subWorkflow, NODE_TYPE.forEach, NODE_TYPE.agent, NODE_TYPE.tryCatch].includes(step?.nodeType)

/**
 * Steps that hold steps of their own (a body), drawn as a box around them: a TryCatch always, a ForEach when it runs the
 * steps inside it for every item instead of another workflow. In the document the body is `config.body: {}` and the steps
 * inside it are ordinary steps with `parentId`; saving folds them back into `config.body`.
 */
export const holdsSteps = (step) => step?.nodeType === NODE_TYPE.tryCatch || (step?.nodeType === NODE_TYPE.forEach && step?.config?.body != null)

/** Ids of the steps inside a step, at any depth. */
export function descendantsOf(steps, parentId) {
  const found = []
  const queue = [parentId]

  for (let i = 0; i < queue.length; i++) {
    for (const step of steps) {
      if (step.parentId !== queue[i]) continue

      found.push(step.tempId)
      queue.push(step.tempId)
    }
  }

  return found
}

/** Steps that can be turned off for a while. Conditions, switches and merges choose or join paths, so they stay on. */
export const canBeDisabled = (step) => ![NODE_TYPE.condition, NODE_TYPE.switch, NODE_TYPE.merge].includes(step?.nodeType)

/** Steps that run another workflow. */
/**
 * Whether nobody could ever answer an approval: it names no approver role, and answers through links are not allowed
 * or have no channel to be sent on (links go out per channel only). The server refuses to save it.
 */
export const approvalNobody = (config) =>
  !(Array.isArray(config?.approverRoles) && config.approverRoles.length > 0)
  && (config?.allowLinkDecision !== true || !(Array.isArray(config?.channels) && config.channels.length > 0))

export const runsWorkflow = (step) => step?.nodeType === NODE_TYPE.subWorkflow || (step?.nodeType === NODE_TYPE.forEach && step?.config?.body == null)

/** How many runs of items a ForEach starts at once, as the API allows. */
export const MAX_CONCURRENCY = 50

/* ── Ports ───────────────────────────────────────────────────────────────── */

export const switchCases = (step) => Array.isArray(step?.config?.cases) ? step.config.cases : []

/** The output ports a step has, in the order they are drawn. */
export function portsOf(step) {
  switch (step?.nodeType) {
    case NODE_TYPE.condition: return ['true', 'false']
    case NODE_TYPE.switch: return [...switchCases(step).map(c => c?.port).filter(p => typeof p === 'string' && p), 'default']
    case NODE_TYPE.merge:
    case NODE_TYPE.delay: return ['out']
    case NODE_TYPE.waitForEvent: return ['received', 'timeout']
    case NODE_TYPE.approval: return ['approved', 'rejected', 'timeout']
    case NODE_TYPE.forEach: return ['done', 'error']
    case NODE_TYPE.agent: return ['success', 'error']
    default: return ['success', 'error']
  }
}

/** Branching nodes: an edge without a port follows any of their outcomes. */
export const isBranching = (step) => [NODE_TYPE.condition, NODE_TYPE.switch, NODE_TYPE.waitForEvent, NODE_TYPE.approval].includes(step?.nodeType)

const ANY = 'any'

/** The port an edge is drawn at. A missing port means the usual outcome of the node, or any. */
export const drawnPort = (step, port) => port || (isBranching(step) ? ANY : portsOf(step)[0])

/** The port to store for an edge drawn at a handle. The usual outcome is stored as no port. */
export function storedPort(step, handle) {
  if (!handle) return isBranching(step) ? portsOf(step)[0] : null
  if (handle === ANY || (!isBranching(step) && handle === portsOf(step)[0])) return null

  return handle
}

/** The output ports to draw: those of the step, and those only edges still name. */
export function drawnPorts(step, usedPorts) {
  const ports = portsOf(step).map(id => ({ id, valid: true }))

  for (const port of usedPorts.map(p => drawnPort(step, p)))
    if (!ports.some(p => p.id === port)) ports.push({ id: port, valid: port === ANY })

  return ports
}

/** About how tall a step's card is: its ports are rows, and everything else is the same for all. */
export function cardHeight(step) {
  const rows = isBranching(step) ? portsOf(step).length : portsOf(step).length - 1

  return 90 + Math.max(0, rows - 1) * 23 + (rows > 0 ? 25 : 0)
}

/** The input an edge is drawn at. Only a merge has more than one; other names are kept but not drawn. */
export const drawnTarget = (step, port) =>
  step?.nodeType === NODE_TYPE.merge && (port === 'input-1' || port === 'input-2') ? port : null

/* ── Keys ────────────────────────────────────────────────────────────────── */

const KEY = /^[a-z][a-z0-9_]{0,49}$/

export const isValidKey = (key) => KEY.test(key ?? '')

/** A key made from a step name, the way the API makes one, that is not in `taken`. */
export function makeKey(stepName, taken) {
  const slug = (stepName ?? '')
    .replace(/ı/g, 'i')
    .normalize('NFD')
    .toLowerCase()
    .replace(/\p{Mn}/gu, '')
    .replace(/[^a-z0-9]+/g, '_')
    .replace(/^_+|_+$/g, '')

  const base = (/^[a-z]/.test(slug) ? slug : `step_${slug}`).slice(0, 50).replace(/_+$/, '')

  let key = base

  for (let n = 2; taken.has(key); n++) key = `${base.slice(0, 50 - `_${n}`.length)}_${n}`

  return key
}

const otherKeys = (steps, tempId) => new Set(steps.filter(s => s.tempId !== tempId).map(s => s.key))

/** The document with a step called by another key, in its expressions too. */
export function withKey(doc, tempId, key) {
  const from = doc.steps.find(s => s.tempId === tempId)?.key

  if (from === undefined || from === key) return doc

  return {
    ...doc,
    steps: doc.steps.map(s => ({
      ...s,
      key: s.tempId === tempId ? key : s.key,
      config: renameStepInValue(s.config, from, key),
      inputText: renameStepInJson(s.inputText, from, key),
    })),
  }
}

/* ── Reading and writing ─────────────────────────────────────────────────── */

/** What a new node of a type starts with. */
export function defaultConfig(nodeType) {
  switch (nodeType) {
    case NODE_TYPE.condition: return { expression: '' }
    case NODE_TYPE.switch: return { cases: [{ port: 'case_1', expression: '' }] }
    case NODE_TYPE.merge: return { mode: 'all' }
    case NODE_TYPE.delay: return { seconds: 60 }
    case NODE_TYPE.waitForEvent: return { eventName: '' }
    case NODE_TYPE.approval: return { title: '', approverRoles: [] }
    case NODE_TYPE.subWorkflow: return { workflowId: '' }
    case NODE_TYPE.forEach: return { workflowId: '', items: '', concurrency: 5 }
    // Without approveTools every tool call waits for a decision, the safe start.
    case NODE_TYPE.agent: return { connection: '', instructions: '', tools: [], maxTurns: 10, maxTokens: 100000 }
    case NODE_TYPE.transform: return defaultTransformConfig()
    case NODE_TYPE.kvStore: return defaultKvConfig()
    case NODE_TYPE.fileData: return defaultFileDataConfig()
    case NODE_TYPE.knowledge: return defaultKnowledgeConfig()
    case NODE_TYPE.tryCatch: return { body: {} }
    default: return null
  }
}

/** Where the first step inside a box is drawn, from the box's corner: under the box's own card. */
export const BODY_ORIGIN = { x: 24, y: 150 }

const bodyOf = (s) => (s.nodeType === NODE_TYPE.tryCatch || s.nodeType === NODE_TYPE.forEach) && s.config?.body && typeof s.config.body === 'object' && !Array.isArray(s.config.body)
  ? s.config.body
  : null

/**
 * Steps of an API workflow in the shape the editor works on. The steps a ForEach or TryCatch holds come out as steps
 * of their own, with `parentId` and a position inside their box.
 */
export function stepsFromApi(workflow) {
  return graphFromApi(workflow).steps
}

/** Edges of an API workflow, those between the steps inside a box too. Edges have no id on the server, so one is made from their place. */
export function edgesFromApi(workflow) {
  return graphFromApi(workflow).edges
}

const edgeFromApi = (e, index, prefix = '') => ({
  id: `e-${e.sourceStepId}-${e.targetStepId}-${prefix}${index}`,
  source: e.sourceStepId.toString(),
  target: e.targetStepId.toString(),
  sourceHandle: e.sourcePort || null,
  targetHandle: e.targetPort || null,
  label: e.label || '',
  order: e.order ?? 0,
  edgeConfigJson: e.edgeConfigJson || null,
})

function graphFromApi(workflow) {
  const steps = []
  const edges = []

  const add = (list, listEdges, parentId) => {
    // A workflow created over the API or MCP has no saved positions.
    const needsLayout = list.some(s => s.positionX == null || s.positionY == null)
    const layout = needsLayout ? autoLayout(list.map(s => ({ ...s, height: cardHeight(s) })), listEdges) : null
    const origin = parentId ? BODY_ORIGIN : { x: 0, y: 0 }

    for (const s of list) {
      const body = bodyOf(s)
      const id = s.id.toString()

      steps.push({
        tempId: id,
        key: s.key ?? '',
        nodeType: s.nodeType ?? NODE_TYPE.task,
        jobId: s.jobId || '',
        stepName: s.stepName || '',
        order: s.order ?? 0,
        // The body's steps live on the canvas; the configuration only says that there is one.
        config: body ? { ...s.config, body: {} } : s.config ?? null,
        // Kept as text so that what is being typed does not have to be valid at every moment.
        inputText: s.input == null ? '' : JSON.stringify(s.input, null, 2),
        policy: s.policy ?? null,
        rateLimits: s.rateLimits?.length ? s.rateLimits : null,
        delaySeconds: s.delaySeconds || 0,
        disabled: !!s.disabled,
        positionX: s.positionX ?? (layout ? origin.x + (layout.get(s.id)?.x ?? 0) : 0),
        positionY: s.positionY ?? (layout ? origin.y + (layout.get(s.id)?.y ?? 0) : 0),
        ...(parentId ? { parentId } : {}),
      })

      if (body) {
        const inner = Array.isArray(body.steps) ? body.steps.filter(b => b && b.id) : []
        const innerEdges = Array.isArray(body.edges) ? body.edges.filter(e => e?.sourceStepId && e?.targetStepId) : []

        add(inner, innerEdges, id)
        edges.push(...innerEdges.map((e, index) => edgeFromApi(e, index, `${id}-`)))
      }
    }
  }

  add(workflow.steps ?? [], workflow.edges ?? [], null)
  edges.unshift(...(workflow.edges ?? []).map((e, index) => edgeFromApi(e, index)))

  return { steps, edges }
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
    timeZoneId: workflow.timeZoneId || 'UTC',
    overlapPolicy: workflow.overlapPolicy ?? 0,
    maxConcurrentRuns: workflow.maxConcurrentRuns ?? '',
    concurrencyKey: workflow.concurrencyKey || '',
    concurrencyGroup: workflow.concurrencyGroup || '',
    deadlineSeconds: workflow.deadlineSeconds ?? '',
    scheduleInputText: workflow.scheduleInput == null ? '' : JSON.stringify(workflow.scheduleInput, null, 2),
    exposeAsTool: workflow.exposeAsTool === true,
  }
}

/** The input of scheduled runs as `{ value }`, null for none, or `{ error }`. Any JSON is allowed; the schema decides. */
export function parseScheduleInput(text) {
  if (!text?.trim()) return { value: null }

  try {
    return { value: JSON.parse(text) }
  } catch (err) {
    return { error: err.message }
  }
}

const wholeOrNull = (value) => value === '' || value == null ? null : Number(value)

/** The order of something added at the end. */
export const nextOrder = (items) => items.reduce((max, item) => Math.max(max, item.order ?? 0), 0) + 1

/** The input of a step as `{ value }`, or `{ error }` when its text cannot be one. */
export function parseInput(text) {
  if (!text?.trim()) return { value: null }

  try {
    const value = JSON.parse(text)

    return value !== null && typeof value === 'object' && !Array.isArray(value)
      ? { value }
      : { value, error: t('builder:validation.jsonObject') }
  } catch (err) {
    return { error: err.message }
  }
}

/**
 * An API workflow as the document the editor works on. A draft, when there is one, is what is
 * edited: its steps, edges, schema and notes stand in for the published ones.
 */
export function docFromApi(workflow) {
  const source = workflow.draft ? { ...workflow, ...workflow.draft } : workflow
  const { steps, edges } = graphFromApi(source)

  return {
    form: formFromApi(workflow),
    steps,
    edges,
    // Kept as text, like the input of a step.
    schemaText: source.inputSchema == null ? '' : JSON.stringify(withPropertyOrder(source.inputSchema), null, 2),
    notes: notesFromApi(source.notes),
  }
}

/** The body of a create or update request. */
export function toPayload({ form, steps, edges, schemaText, notes }) {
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
    timeZoneId: form.timeZoneId || 'UTC',
    overlapPolicy: Number(form.overlapPolicy) || 0,
    maxConcurrentRuns: wholeOrNull(form.maxConcurrentRuns),
    concurrencyKey: form.concurrencyKey?.trim() || null,
    concurrencyGroup: form.concurrencyGroup?.trim() || null,
    deadlineSeconds: wholeOrNull(form.deadlineSeconds),
    scheduleInput: parseScheduleInput(form.scheduleInputText).value ?? null,
    exposeAsTool: form.exposeAsTool === true,
    steps: steps.filter(s => !s.parentId).map(s => ({
      tempId: s.tempId,
      ...stepPayload(s, steps, edges),
    })),
    // The edges inside a box go with its body.
    edges: edges.filter(e => isTopLevel(steps, e.source) && isTopLevel(steps, e.target)).map(e => ({
      tempId: e.id,
      sourceTempId: e.source,
      targetTempId: e.target,
      sourcePort: e.sourceHandle || null,
      targetPort: e.targetHandle || null,
      label: e.label || null,
      order: e.order,
      edgeConfigJson: e.edgeConfigJson || null,
    })),
    inputSchema: parseSchema(schemaText).value ?? null,
    notes: notesToApi(notes),
  }
}

const isTopLevel = (steps, id) => !steps.find(s => s.tempId === id)?.parentId

/** A step as the API takes it, with the steps of its body folded into `config.body`. */
function stepPayload(s, steps, edges) {
  const isTask = s.nodeType === NODE_TYPE.task

  return {
    key: s.key,
    nodeType: s.nodeType,
    jobId: isTask ? s.jobId || null : null,
    stepName: s.stepName,
    order: s.order,
    config: holdsSteps(s) ? { ...s.config, body: bodyPayload(s.tempId, steps, edges) } : s.config ?? null,
    input: takesInput(s) ? parseInput(s.inputText).value ?? null : null,
    policy: isTask ? s.policy ?? null : null,
    rateLimits: isTask ? rateLimitsPayload(s.rateLimits) : null,
    delaySeconds: Number(s.delaySeconds) || 0,
    disabled: canBeDisabled(s) && !!s.disabled,
    positionX: s.positionX,
    positionY: s.positionY,
  }
}

/** The rate limits of a step as the API takes them: named ones only, names as stored; null when there are none. */
export function rateLimitsPayload(uses) {
  const list = (uses ?? []).filter(u => u?.name?.trim())
    .map(u => ({ name: u.name.trim().toLowerCase(), key: u.key?.trim() || null, units: Math.max(1, Number(u.units) || 1) }))

  return list.length > 0 ? list : null
}

/** The body of a box as it is stored: its steps (with their ids) and the edges between them. */
export function bodyPayload(parentId, steps, edges) {
  const inner = steps.filter(s => s.parentId === parentId)
  const ids = new Set(inner.map(s => s.tempId))

  return {
    steps: inner.map(s => ({ id: s.tempId, ...stepPayload(s, steps, edges) })),
    edges: edges.filter(e => ids.has(e.source) && ids.has(e.target)).map(e => ({
      sourceStepId: e.source,
      targetStepId: e.target,
      sourcePort: e.sourceHandle || null,
      ...(e.label ? { label: e.label } : {}),
      ...(e.edgeConfigJson ? { edgeConfigJson: e.edgeConfigJson } : {}),
    })),
  }
}

/* ── Graph ───────────────────────────────────────────────────────────────── */

/** A cycle in the graph as the ids of its steps in order, or null. */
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

/**
 * The steps before a step, the closest first: every one expressions can read as steps.<key>, a file, a transform or a
 * condition as well as a Task, as the engine gives them all.
 */
export function upstreamSteps(steps, edges, stepId) {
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

  return order.map(id => byId.get(id)).filter(Boolean)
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
 * Why a connection cannot be made, or null when it can. The port of `connection` is the stored
 * one, like that of the edges.
 *
 * @param {object[]} edges Existing edges.
 * @param {{source: string, target: string, sourceHandle: string|null}} connection
 * @param {string|null} ignoreEdgeId The edge being moved, which must not count against itself.
 */
export function connectionProblem(edges, connection, ignoreEdgeId = null, steps = null) {
  if (connection.source === connection.target) return t('builder:problems.selfConnection')

  // A body runs as a run of its own: its steps connect to each other only, and the box connects outside it.
  if (steps) {
    const parentOf = (id) => steps.find(s => s.tempId === id)?.parentId ?? null

    if (parentOf(connection.source) !== parentOf(connection.target)) return t('builder:problems.crossesBox')
  }

  const others = edges.filter(e => e.id !== ignoreEdgeId)
  const port = connection.sourceHandle || null

  if (others.some(e => e.source === connection.source && e.target === connection.target && (e.sourceHandle || null) === port))
    return t('builder:problems.alreadyConnected')

  if (reaches(others, connection.target, connection.source))
    return t('builder:problems.loop')

  return null
}

/* ── Edits ───────────────────────────────────────────────────────────────── */

const TEMP_ID = /^step-\d+$/

/** Has the server not given this step its id yet? */
export const isTempId = (id) => TEMP_ID.test(id)

/**
 * Replaces step ids everywhere they occur. Used after a save, when the server has given the new
 * steps their ids: saving again under the temporary ids would create those steps a second time.
 */
export function remapStepIds(doc, ids) {
  const map = (id) => ids.get(id) ?? id

  return {
    ...doc,
    // A saved step keeps its key when it is renamed; expressions elsewhere may name it.
    // The steps inside a box that got its id follow it.
    steps: doc.steps.map(s => {
      const moved = s.parentId && ids.has(s.parentId) ? { ...s, parentId: map(s.parentId) } : s

      return ids.has(s.tempId) ? { ...moved, tempId: map(s.tempId), keyAuto: undefined } : moved
    }),
    edges: doc.edges.map(e => ({ ...e, source: map(e.source), target: map(e.target) })),
  }
}

/**
 * The document after one step changed. A new step's key follows its name until it is given one,
 * a renamed switch port takes its edges along, and another node type starts from its own
 * configuration and ports.
 */
export function withStep(doc, updated) {
  const current = doc.steps.find(s => s.tempId === updated.tempId)

  if (!current) return doc

  let step = updated
  let edges = doc.edges

  if (current.nodeType !== updated.nodeType) {
    step = { ...updated, config: defaultConfig(updated.nodeType) }
    edges = edges.map(edge => {
      if (edge.source === step.tempId) return { ...edge, sourceHandle: storedPort(step, null) }
      if (edge.target === step.tempId) return { ...edge, targetHandle: null }

      return edge
    })
  } else if (step.nodeType === NODE_TYPE.switch) {
    const before = switchCases(current).map(c => c?.port)
    const after = switchCases(step).map(c => c?.port)

    if (before.length === after.length) {
      // A name that is still there moved; only one that is gone was renamed.
      const renamed = new Map(before.map((port, i) => [port, after[i]]).filter(([from]) => !after.includes(from)))

      edges = edges.map(edge => edge.source === step.tempId && renamed.has(edge.sourceHandle)
        ? { ...edge, sourceHandle: renamed.get(edge.sourceHandle) }
        : edge)
    } else {
      // A removed case takes its connections with it.
      const removed = new Set(before.filter(port => !after.includes(port)))

      edges = edges.filter(edge => edge.source !== step.tempId || !removed.has(edge.sourceHandle))
    }
  }

  let next = { ...doc, edges, steps: doc.steps.map(s => s.tempId === step.tempId ? step : s) }

  // A box that no longer holds steps (another type, or a ForEach that now runs a workflow) loses the steps inside it.
  if (holdsSteps(current) && !holdsSteps(step)) {
    const inner = new Set(descendantsOf(next.steps, step.tempId))

    next = {
      ...next,
      steps: next.steps.filter(s => !inner.has(s.tempId)),
      edges: next.edges.filter(e => !inner.has(e.source) && !inner.has(e.target)),
    }
  }

  return step.keyAuto && current.stepName !== step.stepName
    ? withKey(next, step.tempId, makeKey(step.stepName, otherKeys(next.steps, step.tempId)))
    : next
}

/** The document without the given steps, notes and edges, and without edges left hanging. */
export function without(doc, nodeIds, edgeIds) {
  // A box goes with the steps inside it.
  const steps = new Set([...nodeIds, ...nodeIds.flatMap(id => descendantsOf(doc.steps, id))])
  const edges = new Set(edgeIds)
  const keptSteps = doc.steps.filter(s => !steps.has(s.tempId))
  const keptEdges = doc.edges.filter(e => !edges.has(e.id) && !steps.has(e.source) && !steps.has(e.target))

  const keptNotes = doc.notes.filter(n => !steps.has(n.id))

  // Nothing removed is not an edit.
  return keptSteps.length === doc.steps.length && keptEdges.length === doc.edges.length && keptNotes.length === doc.notes.length
    ? doc
    : { ...doc, steps: keptSteps, edges: keptEdges, notes: keptNotes }
}

/* ── Checks ──────────────────────────────────────────────────────────────── */

const MAX_WAIT_SECONDS = 7 * 24 * 60 * 60

/** Longest timeout of a WaitForEvent node, as the API allows: a year. */
export const MAX_EVENT_WAIT_SECONDS = 366 * 24 * 3600

const isWhole = (value, min, max) => Number.isInteger(value) && value >= min && value <= max

/** What is wrong with the settings of a step, as a sentence that names it, or null. `incomingSteps` counts the steps inside a box. */
function configError(step, incoming, incomingSteps = () => 1) {
  const config = step.config ?? {}
  const name = step.stepName
  const problem = (key, values) => t(`builder:problems.${key}`, { name, ...values })

  switch (step.nodeType) {
    case NODE_TYPE.condition:
      return isSingleExpression(config.expression) ? null : problem('condition', { example: "{{ steps.load.status == 'Completed' }}" })

    case NODE_TYPE.switch: {
      const cases = switchCases(step)
      const ports = new Set(['default'])

      if (cases.length === 0) return problem('switchNoCases')

      for (const [i, item] of cases.entries()) {
        const { port, expression } = item ?? {}

        if (!isValidKey(port)) return problem('switchPort', { n: i + 1 })
        if (ports.has(port)) return problem('switchDuplicate', { port })
        if (!isSingleExpression(expression)) return problem('switchExpression', { port })

        ports.add(port)
      }

      return null
    }

    case NODE_TYPE.merge:
      return config.mode === 'count' && !isWhole(config.count, 1, incoming)
        ? problem('mergeCount', { incoming })
        : null

    case NODE_TYPE.delay: {
      if ((config.seconds == null) === (config.until == null)) return problem('delayEither')
      if (config.until != null) return String(config.until).trim() ? null : problem('delayDate')
      if (typeof config.seconds === 'string') return isSingleExpression(config.seconds) ? null : problem('delaySeconds')

      return Number.isFinite(config.seconds) && config.seconds >= 0 ? null : problem('delayNegative')
    }

    case NODE_TYPE.waitForEvent: {
      const eventName = typeof config.eventName === 'string' ? config.eventName.trim() : ''

      if (!eventName) return problem('eventName')
      if (eventName.length > 100) return problem('eventNameLength', { max: 100 })
      if (eventName.includes('{{')) return problem('eventNameExpression')
      if (config.correlation != null && typeof config.correlation !== 'string') return problem('correlationType')
      if (typeof config.correlation === 'string' && config.correlation.length > 200) return problem('correlationLength', { max: 200 })
      if (config.timeoutSeconds != null && !isWhole(config.timeoutSeconds, 1, MAX_EVENT_WAIT_SECONDS)) return problem('timeout', { max: MAX_EVENT_WAIT_SECONDS })

      return null
    }

    case NODE_TYPE.tryCatch:
      return incomingSteps(step) === 0 ? problem('emptyBox') : config.body == null ? problem('emptyBox') : null

    case NODE_TYPE.subWorkflow:
    case NODE_TYPE.forEach: {
      if (step.nodeType === NODE_TYPE.forEach && config.body != null) {
        if (incomingSteps(step) === 0) return problem('emptyBox')
        if (!isSingleExpression(config.items)) return problem('items', { example: '{{ steps.load.result.orders }}' })
        if (config.concurrency != null && !isWhole(config.concurrency, 1, MAX_CONCURRENCY)) return problem('concurrency', { max: MAX_CONCURRENCY })

        return null
      }

      const id = typeof config.workflowId === 'string' ? config.workflowId : ''

      if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id) || /^[0-]+$/.test(id)) return problem('workflow')
      if (config.version != null && !isWhole(config.version, 1, Number.MAX_SAFE_INTEGER)) return problem('version')
      if (config.timeoutSeconds != null) return problem('subWorkflowTimeout')

      if (step.nodeType === NODE_TYPE.forEach) {
        if (!isSingleExpression(config.items)) return problem('items', { example: '{{ steps.load.result.orders }}' })
        if (config.concurrency != null && !isWhole(config.concurrency, 1, MAX_CONCURRENCY)) return problem('concurrency', { max: MAX_CONCURRENCY })
      }

      return null
    }

    case NODE_TYPE.agent: {
      const problems = agentConfigProblems(config)

      // The checks of an agent are shared with other screens and say what the step needs.
      return problems.length > 0 ? problem('agent', { problem: problems[0] }) : null
    }

    case NODE_TYPE.transform: {
      const found = transformProblem(config)

      return found ? t(`transform:problems.${found.key}`, { name, ...found.values }) : null
    }

    case NODE_TYPE.kvStore: {
      const found = kvProblem(config)

      return found ? t(`kv:node.problems.${found.key}`, { name, ...found.values }) : null
    }

    case NODE_TYPE.fileData: {
      const found = fileDataProblem(config)

      return found ? t(`fileData:problems.${found.key}`, { name, ...found.values }) : null
    }

    case NODE_TYPE.knowledge: {
      const found = knowledgeProblem(config)

      return found ? t(`knowledge:node.problems.${found.key}`, { name, ...found.values }) : null
    }

    case NODE_TYPE.approval: {
      const isNames = (list) => list == null || (Array.isArray(list) && list.every(n => typeof n === 'string' && n.trim() && n.trim().length <= 100))

      if (typeof config.title !== 'string' || !config.title.trim()) return problem('approvalTitle')
      if (config.message != null && typeof config.message !== 'string') return problem('approvalMessage')
      if (config.form != null && (typeof config.form !== 'object' || Array.isArray(config.form))) return problem('approvalForm')
      if (!isNames(config.approverRoles)) return problem('approvalRoles')
      if (!isNames(config.channels)) return problem('approvalChannels')
      if (approvalNobody(config)) return problem('approvalNobody')
      if (config.timeoutSeconds != null && !isWhole(config.timeoutSeconds, 1, MAX_EVENT_WAIT_SECONDS)) return problem('timeout', { max: MAX_EVENT_WAIT_SECONDS })

      return null
    }

    default:
      return null
  }
}

/** What is wrong with the retry policy of a step, as a sentence that names it, or null. */
function policyError(policy, name) {
  if (!policy) return null
  if (!isWhole(policy.maxAttempts, 1, 100)) return t('builder:problems.policyAttempts', { name, max: 100 })
  if (!isWhole(policy.backoffSeconds ?? 0, 0, MAX_WAIT_SECONDS)) return t('builder:problems.policyWait', { name, max: MAX_WAIT_SECONDS })
  if (policy.maxBackoffSeconds != null && !isWhole(policy.maxBackoffSeconds, 1, MAX_WAIT_SECONDS)) return t('builder:problems.policyLongestWait', { name, max: MAX_WAIT_SECONDS })
  if (policy.timeoutSeconds != null && !isWhole(policy.timeoutSeconds, 1, Number.MAX_SAFE_INTEGER)) return t('builder:problems.policyTimeLimit', { name })

  return null
}

/**
 * Everything that stops the workflow from being saved (or published, without `draft`), in the order
 * they are met, as `{ message, stepId?, inSettings? }`. `stepId` is the step to show, when the problem
 * is in one, and `inSettings` says it is in the settings. One problem per step: the first. The API
 * makes the same checks, and more: it parses the expressions and checks which steps they read.
 */
export function findSaveErrors({ form, steps, edges, schemaText }, { draft = false } = {}) {
  const found = []

  if (!form.name.trim()) found.push({ message: t('builder:problems.nameRequired'), field: 'name' })

  if (parseScheduleInput(form.scheduleInputText).error)
    found.push({ message: t('builder:problems.scheduleInput', { error: parseScheduleInput(form.scheduleInputText).error }), inSettings: true })

  for (const field of ['maxConcurrentRuns', 'deadlineSeconds'])
    if (form[field] !== '' && form[field] != null && !(Number.isInteger(Number(form[field])) && Number(form[field]) > 0))
      found.push({ message: t(`builder:problems.${field}`), inSettings: true })

  const schema = parseSchema(schemaText)

  if (schema.error) found.push({ message: t('builder:problems.inputSchema', { error: schema.error }), inSettings: true })
  if (steps.length === 0 && !draft) found.push({ message: t('builder:problems.noSteps') })

  const keys = new Set()

  const stepProblem = (step, index) => {
    const name = step.stepName

    if (!name.trim()) return t('builder:problems.stepName', { n: index + 1 })
    if (!isValidKey(step.key)) return t('builder:problems.stepKey', { name })
    if (keys.has(step.key)) return t('builder:problems.duplicateKey', { key: step.key })

    keys.add(step.key)

    // Text that is no JSON would be lost, not saved.
    if (takesInput(step) && parseInput(step.inputText).error)
      return t('builder:problems.stepInput', { name, error: parseInput(step.inputText).error })

    // The server makes the jobs of inline steps only around the boxes, not inside them, and refuses them even in a draft.
    if (step.parentId && step.nodeType === NODE_TYPE.task && isInlineTask(step)) return t('builder:problems.inlineInBox', { name })

    // A box without steps cannot be saved, not even as a draft: there would be nothing to run.
    if (holdsSteps(step) && !steps.some(s => s.parentId === step.tempId)) return t('builder:problems.emptyBox', { name })

    // A draft may be unfinished; publishing checks the rest.
    if (draft) return null

    if (step.nodeType === NODE_TYPE.task) {
      // An inline step gets its job when it is saved.
      if (!step.jobId && !isInlineTask(step)) return t('builder:problems.noJob', { name })

      const inline = inlineTaskProblem(step)

      if (inline) return t(`inlineTasks:problems.${inline}`, { name })

      // An app step without a connection would only fail when it runs.
      if (connectorCallOf(step)?.connection.trim() === '') return t('builder:problems.appConnection', { name })

      const policy = policyError(step.policy, name)

      if (policy) return policy
    }

    const config = configError(step, edges.filter(e => e.target === step.tempId).length, box => steps.filter(s => s.parentId === box.tempId).length)

    if (config) return config

    const ports = portsOf(step)
    const strayPort = edges.find(e => e.source === step.tempId && e.sourceHandle && !ports.includes(e.sourceHandle))?.sourceHandle

    return strayPort ? t('builder:problems.strayPort', { name, port: strayPort }) : null
  }

  for (const [index, step] of steps.entries()) {
    const message = stepProblem(step, index)

    if (message) found.push({ message, stepId: step.tempId })
  }

  const cycle = findCycle(edges)

  if (cycle) {
    const names = [...cycle, cycle[0]].map(id => steps.find(s => s.tempId === id)?.stepName || t('builder:step.unnamed'))

    found.push({ message: t('builder:problems.cycle', { steps: names.join(' → ') }) })
  }

  return found
}

/** The first thing that stops the workflow from being saved (see findSaveErrors), or null. */
export function findSaveError(doc, options) {
  return findSaveErrors(doc, options)[0] ?? null
}

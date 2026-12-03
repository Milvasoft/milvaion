/**
 * Pure helpers for the workflow being edited (definition version 2): reading it from the API,
 * writing it back and reasoning about its graph. No React in here.
 */

import { autoLayout } from './autoLayout'
import { isSingleExpression, renameStepInJson, renameStepInValue } from './expressions'
import { notesFromApi, notesToApi } from './notes'
import { parseSchema } from './inputSchema'
import { agentConfigProblems } from '../agents'

export const NODE_TYPE = { task: 0, condition: 1, merge: 2, switch: 3, delay: 4, waitForEvent: 5, approval: 6, forEach: 7, subWorkflow: 8, agent: 9 }

/** Steps whose input is sent on: a Task's to its job, a SubWorkflow's to the run it starts, a ForEach's to the run of each item. */
export const takesInput = (step) => [NODE_TYPE.task, NODE_TYPE.subWorkflow, NODE_TYPE.forEach, NODE_TYPE.agent].includes(step?.nodeType)

/** Steps that run another workflow. */
export const runsWorkflow = (step) => step?.nodeType === NODE_TYPE.subWorkflow || step?.nodeType === NODE_TYPE.forEach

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
    default: return null
  }
}

/** Steps of an API workflow in the shape the editor works on. */
export function stepsFromApi(workflow) {
  const steps = workflow.steps ?? []

  // A workflow created over the API or MCP has no saved positions.
  const needsLayout = steps.some(s => s.positionX == null || s.positionY == null)
  const layout = needsLayout ? autoLayout(steps.map(s => ({ ...s, height: cardHeight(s) })), workflow.edges) : null

  return steps.map(s => ({
    tempId: s.id.toString(),
    key: s.key ?? '',
    nodeType: s.nodeType ?? NODE_TYPE.task,
    jobId: s.jobId || '',
    stepName: s.stepName || '',
    order: s.order ?? 0,
    config: s.config ?? null,
    // Kept as text so that what is being typed does not have to be valid at every moment.
    inputText: s.input == null ? '' : JSON.stringify(s.input, null, 2),
    policy: s.policy ?? null,
    delaySeconds: s.delaySeconds || 0,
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
    order: e.order ?? 0,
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
    timeZoneId: workflow.timeZoneId || 'UTC',
    overlapPolicy: workflow.overlapPolicy ?? 0,
    maxConcurrentRuns: workflow.maxConcurrentRuns ?? '',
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
      : { value, error: 'It must be a JSON object.' }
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

  return {
    form: formFromApi(workflow),
    steps: stepsFromApi(source),
    edges: edgesFromApi(source),
    // Kept as text, like the input of a step.
    schemaText: source.inputSchema == null ? '' : JSON.stringify(source.inputSchema, null, 2),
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
    deadlineSeconds: wholeOrNull(form.deadlineSeconds),
    scheduleInput: parseScheduleInput(form.scheduleInputText).value ?? null,
    exposeAsTool: form.exposeAsTool === true,
    steps: steps.map(s => {
      const isTask = s.nodeType === NODE_TYPE.task

      return {
        tempId: s.tempId,
        key: s.key,
        nodeType: s.nodeType,
        jobId: isTask ? s.jobId || null : null,
        stepName: s.stepName,
        order: s.order,
        config: s.config ?? null,
        input: takesInput(s) ? parseInput(s.inputText).value ?? null : null,
        policy: isTask ? s.policy ?? null : null,
        delaySeconds: Number(s.delaySeconds) || 0,
        positionX: s.positionX,
        positionY: s.positionY,
      }
    }),
    edges: edges.map(e => ({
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
 * Why a connection cannot be made, or null when it can. The port of `connection` is the stored
 * one, like that of the edges.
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
    steps: doc.steps.map(s => ids.has(s.tempId) ? { ...s, tempId: map(s.tempId), keyAuto: undefined } : s),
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

  const next = { ...doc, edges, steps: doc.steps.map(s => s.tempId === step.tempId ? step : s) }

  return step.keyAuto && current.stepName !== step.stepName
    ? withKey(next, step.tempId, makeKey(step.stepName, otherKeys(next.steps, step.tempId)))
    : next
}

/** The document without the given steps, notes and edges, and without edges left hanging. */
export function without(doc, nodeIds, edgeIds) {
  const steps = new Set(nodeIds)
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

function configError(step, incoming) {
  const config = step.config ?? {}

  switch (step.nodeType) {
    case NODE_TYPE.condition:
      return isSingleExpression(config.expression) ? null : 'needs one expression, such as {{ steps.load.status == \'Completed\' }}.'

    case NODE_TYPE.switch: {
      const cases = switchCases(step)
      const ports = new Set(['default'])

      if (cases.length === 0) return 'needs at least one case.'

      for (const [i, item] of cases.entries()) {
        const { port, expression } = item ?? {}

        if (!isValidKey(port)) return `has no valid port name in case ${i + 1}. Use lowercase letters, digits and underscores.`
        if (ports.has(port)) return `uses the port "${port}" twice.`
        if (!isSingleExpression(expression)) return `needs one expression in the case "${port}".`

        ports.add(port)
      }

      return null
    }

    case NODE_TYPE.merge:
      return config.mode === 'count' && !isWhole(config.count, 1, incoming)
        ? `needs a count from 1 to its number of incoming connections (${incoming}).`
        : null

    case NODE_TYPE.delay: {
      if ((config.seconds == null) === (config.until == null)) return 'needs either seconds or a date to wait until.'
      if (config.until != null) return String(config.until).trim() ? null : 'needs a date to wait until.'
      if (typeof config.seconds === 'string') return isSingleExpression(config.seconds) ? null : 'needs a number of seconds or one expression.'

      return Number.isFinite(config.seconds) && config.seconds >= 0 ? null : 'needs a number of seconds that is not negative.'
    }

    case NODE_TYPE.waitForEvent: {
      const name = typeof config.eventName === 'string' ? config.eventName.trim() : ''

      if (!name) return 'needs the name of the event it waits for.'
      if (name.length > 100) return 'needs an event name of at most 100 characters.'
      if (name.includes('{{')) return 'needs an event name without expressions.'
      if (config.correlation != null && typeof config.correlation !== 'string') return 'needs a correlation that is a text or an expression.'
      if (typeof config.correlation === 'string' && config.correlation.length > 200) return 'needs a correlation of at most 200 characters.'
      if (config.timeoutSeconds != null && !isWhole(config.timeoutSeconds, 1, MAX_EVENT_WAIT_SECONDS)) return `needs a timeout of 1 to ${MAX_EVENT_WAIT_SECONDS} seconds.`

      return null
    }

    case NODE_TYPE.subWorkflow:
    case NODE_TYPE.forEach: {
      const id = typeof config.workflowId === 'string' ? config.workflowId : ''

      if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id) || /^[0-]+$/.test(id)) return 'needs the workflow it runs.'
      if (config.version != null && !isWhole(config.version, 1, Number.MAX_SAFE_INTEGER)) return 'needs a version number, or the published version.'
      if (config.timeoutSeconds != null) return 'cannot have a timeout: the workflow it runs has its own.'

      if (step.nodeType === NODE_TYPE.forEach) {
        if (!isSingleExpression(config.items)) return 'needs its list as one expression, such as {{ steps.load.result.orders }}.'
        if (config.concurrency != null && !isWhole(config.concurrency, 1, MAX_CONCURRENCY)) return `needs a concurrency of 1 to ${MAX_CONCURRENCY}.`
      }

      return null
    }

    case NODE_TYPE.agent: {
      const problems = agentConfigProblems(config)

      return problems.length > 0 ? problems[0] : null
    }

    case NODE_TYPE.approval: {
      const isNames = (list) => list == null || (Array.isArray(list) && list.every(n => typeof n === 'string' && n.trim() && n.trim().length <= 100))

      if (typeof config.title !== 'string' || !config.title.trim()) return 'needs a title for the approvers.'
      if (config.message != null && typeof config.message !== 'string') return 'needs a message that is a text.'
      if (config.form != null && (typeof config.form !== 'object' || Array.isArray(config.form))) return 'needs a form that is a JSON Schema object.'
      if (!isNames(config.approverRoles)) return 'needs approver roles that are names.'
      if (!isNames(config.channels)) return 'needs channels that are names.'
      if (!(config.approverRoles?.length > 0) && config.allowLinkDecision !== true) return 'needs approver roles, or answers through links.'
      if (config.timeoutSeconds != null && !isWhole(config.timeoutSeconds, 1, MAX_EVENT_WAIT_SECONDS)) return `needs a timeout of 1 to ${MAX_EVENT_WAIT_SECONDS} seconds.`

      return null
    }

    default:
      return null
  }
}

function policyError(policy) {
  if (!policy) return null
  if (!isWhole(policy.maxAttempts, 1, 100)) return 'needs 1 to 100 attempts in its retry policy.'
  if (!isWhole(policy.backoffSeconds ?? 0, 0, MAX_WAIT_SECONDS)) return `needs a wait of 0 to ${MAX_WAIT_SECONDS} seconds in its retry policy.`
  if (policy.maxBackoffSeconds != null && !isWhole(policy.maxBackoffSeconds, 1, MAX_WAIT_SECONDS)) return `needs a longest wait of 1 to ${MAX_WAIT_SECONDS} seconds in its retry policy.`
  if (policy.timeoutSeconds != null && !isWhole(policy.timeoutSeconds, 1, Number.MAX_SAFE_INTEGER)) return 'needs a positive time limit in its retry policy.'

  return null
}

/**
 * The first thing that stops the workflow from being saved, as `{ message, stepId }`, or null.
 * `stepId` is the step to show, when the problem is in one, and `inSettings` says it is in the
 * settings. The API makes the same checks, and
 * more: it parses the expressions and checks which steps they read.
 */
export function findSaveError({ form, steps, edges, schemaText }, { draft = false } = {}) {
  if (!form.name.trim()) return { message: 'Workflow name is required.' }

  if (parseScheduleInput(form.scheduleInputText).error)
    return { message: `The input of scheduled runs is not JSON: ${parseScheduleInput(form.scheduleInputText).error}`, inSettings: true }

  for (const [field, label] of [['maxConcurrentRuns', 'Max concurrent runs'], ['deadlineSeconds', 'Deadline']])
    if (form[field] !== '' && form[field] != null && !(Number.isInteger(Number(form[field])) && Number(form[field]) > 0))
      return { message: `${label} must be a whole number above zero, or empty.`, inSettings: true }

  const schema = parseSchema(schemaText)

  if (schema.error) return { message: `The input schema cannot be used: ${schema.error}`, inSettings: true }
  if (steps.length === 0 && !draft) return { message: 'At least one step is required.' }

  const keys = new Set()

  for (const [index, step] of steps.entries()) {
    const problem = (message) => ({ message, stepId: step.tempId })

    if (!step.stepName.trim()) return problem(`Step #${index + 1} needs a name.`)
    if (!isValidKey(step.key)) return problem(`"${step.stepName}" needs a key of 1 to 50 lowercase letters, digits and underscores, starting with a letter.`)
    if (keys.has(step.key)) return problem(`The key "${step.key}" is used by more than one step.`)

    keys.add(step.key)

    // Text that is no JSON would be lost, not saved.
    if (takesInput(step) && parseInput(step.inputText).error)
      return problem(`The input of "${step.stepName}" cannot be used: ${parseInput(step.inputText).error}`)

    // A draft may be unfinished; publishing checks the rest.
    if (draft) continue

    if (step.nodeType === NODE_TYPE.task) {
      if (!step.jobId) return problem(`Task step "${step.stepName}" has no job selected.`)

      const policy = policyError(step.policy)

      if (policy) return problem(`"${step.stepName}" ${policy}`)
    }

    const config = configError(step, edges.filter(e => e.target === step.tempId).length)

    if (config) return problem(`"${step.stepName}" ${config}`)

    const ports = portsOf(step)
    const strayPort = edges.find(e => e.source === step.tempId && e.sourceHandle && !ports.includes(e.sourceHandle))?.sourceHandle

    if (strayPort) return problem(`"${step.stepName}" has a connection at the port "${strayPort}", which it does not have.`)
  }

  const cycle = findCycle(edges)

  if (cycle) {
    const names = [...cycle, cycle[0]].map(id => steps.find(s => s.tempId === id)?.stepName || 'Unnamed step')

    return { message: `The workflow has a loop: ${names.join(' → ')}. Remove one of these connections.` }
  }

  return null
}

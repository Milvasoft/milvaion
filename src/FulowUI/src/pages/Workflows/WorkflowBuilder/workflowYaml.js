/**
 * The workflow being edited as YAML, in the `fulow/v1` format of the fulow CLI (`kind: Workflow`), and back. Steps
 * are matched by their keys and jobs by their names, as the CLI does, so a file exported with `fulow export` reads
 * the same here. The steps inside a ForEach or TryCatch are under the step's `body` (`steps` and `edges`, like the
 * spec's own). No React in here.
 */

import { dump, load } from 'js-yaml'
import { BODY_ORIGIN, NODE_TYPE, holdsSteps, isTempId, isValidKey, nextOrder, parseInput, parseScheduleInput, takesInput } from './workflowDoc'
import { BOX_PADDING, newBodyId } from './bodies'
import { H_GAP, NODE_WIDTH } from './autoLayout'

export const API_VERSION = 'fulow/v1'

/** The names of the node types, as the API and the CLI write them. */
export const TYPE_NAMES = {
  [NODE_TYPE.task]: 'Task',
  [NODE_TYPE.condition]: 'Condition',
  [NODE_TYPE.merge]: 'Merge',
  [NODE_TYPE.switch]: 'Switch',
  [NODE_TYPE.delay]: 'Delay',
  [NODE_TYPE.waitForEvent]: 'WaitForEvent',
  [NODE_TYPE.approval]: 'Approval',
  [NODE_TYPE.forEach]: 'ForEach',
  [NODE_TYPE.subWorkflow]: 'SubWorkflow',
  [NODE_TYPE.agent]: 'Agent',
  [NODE_TYPE.transform]: 'Transform',
  [NODE_TYPE.kvStore]: 'KvStore',
  [NODE_TYPE.fileData]: 'FileData',
  [NODE_TYPE.knowledge]: 'Knowledge',
  [NODE_TYPE.tryCatch]: 'TryCatch',
}

const FAILURE_STRATEGIES = ['StopOnFirstFailure', 'ContinueOnFailure']
const OVERLAP_POLICIES = ['Allow', 'Skip', 'Queue']

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value)
const same = (a, b) => JSON.stringify(a ?? null) === JSON.stringify(b ?? null)

/* ── Writing ─────────────────────────────────────────────────────────────── */

/**
 * The document as YAML.
 *
 * @param {object} doc The workflow being edited.
 * @param {(jobId: string) => string|undefined} jobName The display name of a job.
 */
export function docToYaml(doc, jobName = () => undefined) {
  const { form, steps, edges, schemaText } = doc
  const spec = {}

  if (form.description?.trim()) spec.description = form.description.trim()
  if (form.tags?.length) spec.tags = [...form.tags]
  if (form.isActive === false) spec.active = false
  if (Number(form.failureStrategy)) spec.failureStrategy = FAILURE_STRATEGIES[Number(form.failureStrategy)] ?? Number(form.failureStrategy)
  if (Number(form.maxStepRetries)) spec.maxStepRetries = Number(form.maxStepRetries)
  if (form.maxRetryAfter !== '' && form.maxRetryAfter != null && Number(form.maxRetryAfter) !== 10) spec.maxRetryAfter = Number(form.maxRetryAfter)
  if (form.timeoutSeconds) spec.timeoutSeconds = Number(form.timeoutSeconds)

  const schedule = {}

  if (form.cronExpression?.trim()) schedule.cron = form.cronExpression.trim()
  if (form.timeZoneId && form.timeZoneId !== 'UTC') schedule.timeZone = form.timeZoneId
  if (Number(form.overlapPolicy)) schedule.overlapPolicy = OVERLAP_POLICIES[Number(form.overlapPolicy)] ?? Number(form.overlapPolicy)
  if (form.maxConcurrentRuns !== '' && form.maxConcurrentRuns != null) schedule.maxConcurrentRuns = Number(form.maxConcurrentRuns)
  if (form.deadlineSeconds !== '' && form.deadlineSeconds != null) schedule.deadlineSeconds = Number(form.deadlineSeconds)

  const scheduleInput = parseScheduleInput(form.scheduleInputText)

  if (scheduleInput.value != null) schedule.input = scheduleInput.value
  else if (scheduleInput.error) schedule.input = form.scheduleInputText
  if (Object.keys(schedule).length > 0) spec.schedule = schedule

  if (schemaText?.trim()) {
    try {
      spec.inputSchema = JSON.parse(schemaText)
    } catch {
      spec.inputSchema = schemaText
    }
  }

  const graph = graphSpec(steps, edges, null, jobName)

  spec.steps = graph.steps
  if (graph.edges.length > 0) spec.edges = graph.edges

  return dump({ apiVersion: API_VERSION, kind: 'Workflow', metadata: { name: form.name ?? '' }, spec }, { lineWidth: 120, noRefs: true, sortKeys: false })
}

function graphSpec(steps, edges, parentId, jobName) {
  const inner = steps.filter(s => (s.parentId ?? null) === parentId)
  const ids = new Set(inner.map(s => s.tempId))
  const keyOf = new Map(inner.map(s => [s.tempId, s.key]))

  return {
    steps: inner.map(s => stepSpec(s, steps, edges, jobName)),
    edges: edges.filter(e => ids.has(e.source) && ids.has(e.target)).map(e => {
      const edge = { from: keyOf.get(e.source), to: keyOf.get(e.target) }

      if (e.sourceHandle) edge.fromPort = e.sourceHandle
      if (e.targetHandle) edge.toPort = e.targetHandle
      if (e.label) edge.label = e.label

      if (e.edgeConfigJson) {
        try {
          edge.config = JSON.parse(e.edgeConfigJson)
        } catch {
          edge.config = e.edgeConfigJson
        }
      }

      return edge
    }),
  }
}

function stepSpec(step, steps, edges, jobName) {
  const spec = { key: step.key }

  if (step.stepName && step.stepName !== step.key) spec.name = step.stepName
  if (step.nodeType !== NODE_TYPE.task) spec.type = TYPE_NAMES[step.nodeType] ?? step.nodeType
  if (step.nodeType === NODE_TYPE.task && step.jobId) spec.job = jobName(step.jobId) ?? `(job ${step.jobId})`

  const config = isObject(step.config) ? { ...step.config } : {}

  delete config.body

  if (Object.keys(config).length > 0) spec.config = holdsSteps(step) ? config : step.config

  if (takesInput(step) && step.inputText?.trim()) {
    const input = parseInput(step.inputText)

    spec.input = input.error && input.value === undefined ? step.inputText : input.value
  }

  if (step.nodeType === NODE_TYPE.task && step.policy) spec.policy = step.policy
  if (Number(step.delaySeconds) > 0) spec.delaySeconds = Number(step.delaySeconds)
  if (step.disabled) spec.disabled = true

  spec.position = { x: Math.round(step.positionX ?? 0), y: Math.round(step.positionY ?? 0) }

  if (holdsSteps(step)) {
    const body = graphSpec(steps, edges, step.tempId, jobName)

    spec.body = { steps: body.steps, ...(body.edges.length > 0 ? { edges: body.edges } : {}) }
  }

  return spec
}

/* ── Reading ─────────────────────────────────────────────────────────────── */

/** The job names a YAML text gives its steps, at any depth. */
export function jobNamesIn(text) {
  const names = new Set()
  const walk = (steps) => {
    for (const step of Array.isArray(steps) ? steps : []) {
      if (typeof step?.job === 'string' && step.job) names.add(step.job)
      walk(step?.body?.steps)
    }
  }

  try {
    walk(load(text)?.spec?.steps)
  } catch {
    // Read again when it parses.
  }

  return names
}

/** The line (from 1) of the first line of the text that matches. */
function lineOf(text, pattern) {
  const lines = text.split('\n')
  const index = lines.findIndex(line => pattern.test(line))

  return index < 0 ? null : index + 1
}

const escape = (value) => String(value).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
const keyLine = (text, key) => lineOf(text, new RegExp(`^\\s*(-\\s*)?key:\\s*["']?${escape(key)}["']?\\s*(#.*)?$`))
const fieldLine = (text, field) => lineOf(text, new RegExp(`^\\s*(-\\s*)?${escape(field)}:`))

/**
 * The document the YAML describes, built on the one being edited: steps keep their ids (and their run history) by
 * their keys, jobs are found by their names, and what the YAML does not hold (notes, the "expose as a tool" switch)
 * stays. When the YAML is wrong nothing changes and the problems come back with their lines.
 *
 * @param {string} text The YAML.
 * @param {object} doc The workflow being edited.
 * @param {{ jobIdByName: (name: string) => string|null|undefined, newTempId: () => string }} options
 * @returns {{ doc: object } | { errors: { line: number|null, message: string }[] }}
 */
export function yamlToDoc(text, doc, { jobIdByName = () => undefined, newTempId }) {
  let value

  try {
    value = load(text)
  } catch (err) {
    return { errors: [{ line: err.mark ? err.mark.line + 1 : null, message: err.reason || err.message }] }
  }

  const errors = []
  const fail = (line, message) => errors.push({ line, message })

  if (!isObject(value)) return { errors: [{ line: 1, message: 'The document must be a mapping with apiVersion, kind, metadata and spec.' }] }
  if (value.apiVersion !== API_VERSION) fail(fieldLine(text, 'apiVersion') ?? 1, `apiVersion must be ${API_VERSION}.`)
  if (value.kind !== 'Workflow') fail(fieldLine(text, 'kind') ?? 1, 'kind must be Workflow.')

  const name = isObject(value.metadata) && typeof value.metadata.name === 'string' ? value.metadata.name : null

  if (name === null) fail(fieldLine(text, 'metadata') ?? 1, 'metadata.name is required.')

  const spec = value.spec

  if (!isObject(spec)) {
    fail(fieldLine(text, 'spec') ?? 1, 'spec is required.')

    return { errors }
  }

  const form = readForm(spec, doc.form, text, fail)

  if (name !== null) form.name = name
  const existing = new Map(doc.steps.map(s => [s.key, s]))
  const keys = new Set()
  // Steps with a problem of their own: their edges are not reported again.
  const broken = new Set()
  const steps = []
  const edges = []
  const usedEdgeIds = new Set()

  const readGraph = (specSteps, specEdges, parentId, where) => {
    if (!Array.isArray(specSteps)) {
      fail(fieldLine(text, 'steps'), `${where}steps must be a list.`)

      return
    }

    const local = new Map()

    specSteps.forEach((item, index) => {
      const step = readStep(item, index, parentId, where)

      if (step) local.set(step.key, step)
    })

    if (specEdges == null) return

    if (!Array.isArray(specEdges)) {
      fail(fieldLine(text, 'edges'), `${where}edges must be a list.`)

      return
    }

    specEdges.forEach((item, index) => {
      if (!isObject(item)) {
        fail(fieldLine(text, 'edges'), `${where}edges[${index}] must be a mapping with from and to.`)

        return
      }

      const from = local.get(String(item.from ?? ''))
      const to = local.get(String(item.to ?? ''))

      if (!from || !to) {
        if (broken.has(String(item.from ?? '')) || broken.has(String(item.to ?? ''))) return

        const missing = from ? item.to : item.from

        fail(lineOf(text, new RegExp(`(from|to):\\s*["']?${escape(missing)}["']?`)) ?? fieldLine(text, 'edges'),
          `${where}edges[${index}]: there is no step '${missing}'${parentId ? ' in this body' : ''}.`)

        return
      }

      const sourceHandle = item.fromPort ? String(item.fromPort) : null
      const known = doc.edges.find(e => e.source === from.tempId && e.target === to.tempId && (e.sourceHandle || null) === sourceHandle && !usedEdgeIds.has(e.id))
      const config = item.config == null ? null : typeof item.config === 'string' ? item.config : JSON.stringify(item.config)

      const edge = {
        id: known?.id ?? `e-${from.tempId}-${to.tempId}-yaml${index}-${edges.length}`,
        source: from.tempId,
        target: to.tempId,
        sourceHandle,
        targetHandle: item.toPort ? String(item.toPort) : null,
        label: item.label ? String(item.label) : '',
        order: known?.order ?? nextOrder([...doc.edges, ...edges]),
        edgeConfigJson: known && same(tryJson(known.edgeConfigJson), tryJson(config)) ? known.edgeConfigJson : config,
      }

      usedEdgeIds.add(edge.id)
      edges.push(edge)
    })
  }

  const readStep = (item, index, parentId, where) => {
    if (!isObject(item)) {
      fail(fieldLine(text, 'steps'), `${where}steps[${index}] must be a mapping.`)

      return null
    }

    const key = typeof item.key === 'string' ? item.key : ''
    const line = keyLine(text, key) ?? fieldLine(text, 'steps')

    if (!isValidKey(key)) {
      fail(line, `${where}steps[${index}]: key '${key}' must be 1 to 50 lowercase letters, digits and underscores, starting with a letter.`)

      return null
    }

    if (keys.has(key)) {
      fail(line, `Step key '${key}' is used twice.`)

      return null
    }

    keys.add(key)

    const typeName = item.type == null ? 'Task' : String(item.type)
    const nodeType = Number(Object.entries(TYPE_NAMES).find(([, n]) => n.toLowerCase() === typeName.toLowerCase())?.[0] ?? NaN)

    if (!Number.isFinite(nodeType)) {
      broken.add(key)
      fail(line, `Step '${key}': there is no type '${typeName}'. Use ${Object.values(TYPE_NAMES).join(', ')}.`)

      return null
    }

    const before = existing.get(key)
    // Inside a box a step has an id the server keeps; at the top a new step has a temporary one until saved.
    const keepsId = before && (parentId ? !isTempId(before.tempId) : !before.parentId || isTempId(before.tempId))
    const tempId = keepsId ? before.tempId : parentId ? newBodyId() : newTempId()

    let jobId = ''

    if (nodeType === NODE_TYPE.task && item.job != null && item.job !== '') {
      const jobName = String(item.job)
      const found = jobIdByName(jobName)

      if (found) jobId = found
      else if (before?.jobId && before.nodeType === NODE_TYPE.task && /^\(job .+\)$/.test(jobName) && jobName === `(job ${before.jobId})`) jobId = before.jobId
      else {
        broken.add(key)
        fail(line, `Step '${key}': there is no job named '${jobName}'. Pick it on the canvas once, or check the name.`)

        return null
      }
    } else if (nodeType !== NODE_TYPE.task && item.job != null) {
      fail(line, `Step '${key}': only a Task runs a job.`)
    }

    if (item.config != null && !isObject(item.config)) fail(line, `Step '${key}': config must be a mapping.`)
    if (item.policy != null && !isObject(item.policy)) fail(line, `Step '${key}': policy must be a mapping.`)

    const hasBody = item.body != null && (nodeType === NODE_TYPE.forEach || nodeType === NODE_TYPE.tryCatch)

    if (item.body != null && !hasBody) fail(line, `Step '${key}': only a ForEach or a TryCatch holds steps (body).`)
    if (nodeType === NODE_TYPE.tryCatch && item.body == null) fail(line, `Step '${key}': a TryCatch needs a body with its steps.`)

    let config = isObject(item.config) ? { ...item.config } : null

    if (hasBody) config = { ...(config ?? {}), body: {} }
    if (before && same(before.config, config)) config = before.config

    // The input stays as it was typed when it means the same.
    let inputText = ''

    if (item.input != null) {
      inputText = typeof item.input === 'string' ? item.input : JSON.stringify(item.input, null, 2)

      if (before && same(parseInput(before.inputText).value, typeof item.input === 'string' ? parseInput(item.input).value : item.input)) inputText = before.inputText
    }

    const position = isObject(item.position) && Number.isFinite(Number(item.position.x)) && Number.isFinite(Number(item.position.y))
      ? insideBox({ positionX: Number(item.position.x), positionY: Number(item.position.y) }, parentId)
      : before && (before.parentId ?? null) === parentId
        ? { positionX: before.positionX, positionY: before.positionY }
        : nextPosition(steps, parentId)

    const step = {
      ...(before ?? {}),
      tempId,
      key,
      nodeType,
      jobId,
      stepName: item.name != null ? String(item.name) : key,
      order: before?.order ?? nextOrder([...doc.steps, ...steps]),
      config,
      inputText,
      policy: isObject(item.policy) ? (before && same(before.policy, item.policy) ? before.policy : item.policy) : null,
      delaySeconds: Number(item.delaySeconds) || 0,
      disabled: item.disabled === true,
      ...position,
    }

    if (parentId) step.parentId = parentId
    else delete step.parentId

    if (!before || before.key !== key) delete step.keyAuto

    steps.push(step)

    if (hasBody) {
      if (!isObject(item.body)) fail(line, `Step '${key}': body must be a mapping with steps and edges.`)
      else readGraph(item.body.steps ?? [], item.body.edges, tempId, `Step '${key}', body: `)
    }

    return step
  }

  readGraph(spec.steps ?? [], spec.edges, null, '')

  if (errors.length > 0) return { errors: errors.sort((a, b) => (a.line ?? 0) - (b.line ?? 0)) }

  // What did not change keeps its place in the lists, so the same YAML makes the same document.
  const rank = (list, keyOf) => new Map(list.map((item, index) => [keyOf(item), index]))
  const stepRank = rank(doc.steps, s => s.tempId)
  const edgeRank = rank(doc.edges, e => e.id)
  const byRank = (ranks, keyOf) => (a, b) => (ranks.get(keyOf(a)) ?? Infinity) - (ranks.get(keyOf(b)) ?? Infinity)

  steps.sort(byRank(stepRank, s => s.tempId))
  edges.sort(byRank(edgeRank, e => e.id))

  const next = {
    ...doc,
    form: same(form, doc.form) ? doc.form : form,
    steps: steps.map(s => {
      const before = doc.steps.find(b => b.tempId === s.tempId)

      return before && same(before, s) ? before : s
    }),
    edges: edges.map(e => {
      const before = doc.edges.find(b => b.id === e.id)

      return before && same(before, e) ? before : e
    }),
    schemaText: readSchemaText(spec.inputSchema, doc.schemaText),
  }

  return { doc: next }
}

const tryJson = (text) => {
  if (text == null) return null

  try {
    return JSON.parse(text)
  } catch {
    return text
  }
}

function readSchemaText(schema, current) {
  if (schema == null) return ''
  if (typeof schema === 'string') return schema

  try {
    if (same(JSON.parse(current), schema)) return current
  } catch {
    // Written anew.
  }

  return JSON.stringify(schema, null, 2)
}

// A step in a body is placed relative to its box, whose top holds the box's own card: a position written above or left
// of where the body starts (an AI draft often writes { x: 0, y: 0 }) would draw the step over that card.
function insideBox(position, parentId) {
  if (!parentId) return position

  return { positionX: Math.max(position.positionX, BOX_PADDING), positionY: Math.max(position.positionY, BODY_ORIGIN.y) }
}

function nextPosition(steps, parentId) {
  const siblings = steps.filter(s => (s.parentId ?? null) === parentId)

  if (siblings.length === 0) return parentId ? { positionX: BOX_PADDING, positionY: BODY_ORIGIN.y } : { positionX: 0, positionY: 0 }

  const last = siblings[siblings.length - 1]

  return { positionX: last.positionX + NODE_WIDTH + H_GAP, positionY: last.positionY }
}

function readForm(spec, current, text, fail) {
  const form = { ...current }
  const number = (value, field) => {
    if (value == null) return null
    if (!Number.isInteger(Number(value)) || Number(value) < 0) fail(fieldLine(text, field), `${field} must be a whole number.`)

    return Number(value)
  }

  form.description = spec.description == null ? '' : String(spec.description)
  form.tags = Array.isArray(spec.tags) ? spec.tags.map(String) : spec.tags == null ? [] : (fail(fieldLine(text, 'tags'), 'tags must be a list.'), current.tags)
  form.isActive = spec.active !== false
  form.failureStrategy = enumValue(spec.failureStrategy, FAILURE_STRATEGIES, 0, 'failureStrategy', text, fail)
  form.maxStepRetries = number(spec.maxStepRetries, 'maxStepRetries') ?? 0
  form.maxRetryAfter = number(spec.maxRetryAfter, 'maxRetryAfter') ?? 10
  form.timeoutSeconds = spec.timeoutSeconds == null ? '' : number(spec.timeoutSeconds, 'timeoutSeconds')

  const schedule = spec.schedule ?? {}

  if (!isObject(schedule)) fail(fieldLine(text, 'schedule'), 'schedule must be a mapping.')

  form.cronExpression = schedule.cron == null ? '' : String(schedule.cron)
  form.timeZoneId = schedule.timeZone == null ? 'UTC' : String(schedule.timeZone)
  form.overlapPolicy = enumValue(schedule.overlapPolicy, OVERLAP_POLICIES, 0, 'overlapPolicy', text, fail)
  form.maxConcurrentRuns = schedule.maxConcurrentRuns == null ? '' : number(schedule.maxConcurrentRuns, 'maxConcurrentRuns')
  form.deadlineSeconds = schedule.deadlineSeconds == null ? '' : number(schedule.deadlineSeconds, 'deadlineSeconds')

  if (schedule.input == null) form.scheduleInputText = ''
  else if (typeof schedule.input === 'string') form.scheduleInputText = schedule.input
  else {
    const before = parseScheduleInput(current.scheduleInputText)

    form.scheduleInputText = before.value != null && same(before.value, schedule.input) ? current.scheduleInputText : JSON.stringify(schedule.input, null, 2)
  }

  return form
}

function enumValue(value, names, fallback, field, text, fail) {
  if (value == null) return fallback
  if (typeof value === 'number' && names[value] !== undefined) return value

  const index = names.findIndex(n => n.toLowerCase() === String(value).toLowerCase())

  if (index < 0) fail(fieldLine(text, field), `${field} must be one of ${names.join(', ')}.`)

  return index < 0 ? fallback : index
}

/** The name of the workflow in the YAML, or null. Read apart, since the name is also the file's identity. */
export function yamlName(text) {
  try {
    const value = load(text)

    return isObject(value?.metadata) && typeof value.metadata.name === 'string' ? value.metadata.name : null
  } catch {
    return null
  }
}

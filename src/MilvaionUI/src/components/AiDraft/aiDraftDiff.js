/**
 * What an AI draft changes, compared with what is being edited: steps of a workflow by their keys, fields of a form by
 * their names, components of an app page by their ids. Nothing here applies a draft; the user sees these changes and
 * decides. No React in here.
 */

const json = (value) => JSON.stringify(value ?? null)

/** A value without its empty parts, so that a setting left out and one set to null compare the same. */
function clean(value) {
  if (Array.isArray(value)) return value.map(clean)
  if (!value || typeof value !== 'object') return value

  return Object.fromEntries(Object.entries(value).filter(([, v]) => v !== null && v !== undefined && v !== '').map(([k, v]) => [k, clean(v)]))
}

/* ── Workflows ───────────────────────────────────────────────────────────── */

/** What of a step counts as a change: not where it is drawn. */
function stepShape(step, keyOf) {
  return json({
    name: step.stepName ?? '',
    type: step.nodeType,
    job: step.jobId || null,
    config: step.config ?? null,
    input: (step.inputText ?? '').trim(),
    policy: step.policy ?? null,
    delay: Number(step.delaySeconds) || 0,
    disabled: !!step.disabled,
    parent: step.parentId ? keyOf.get(step.parentId) ?? null : null,
  })
}

const edgeKey = (edge, keyOf) => `${keyOf.get(edge.source)}:${edge.sourceHandle || ''}>${keyOf.get(edge.target)}:${edge.targetHandle || ''}`

/**
 * The changes of a workflow draft: steps added, changed and removed (by key), connections added and removed, and the
 * settings that differ.
 *
 * @param {object} before The workflow being edited (the editor's document).
 * @param {object} after The draft, read into the same shape.
 */
export function workflowDraftDiff(before, after) {
  const beforeKeys = new Map(before.steps.map(s => [s.tempId, s.key]))
  const afterKeys = new Map(after.steps.map(s => [s.tempId, s.key]))
  const beforeByKey = new Map(before.steps.map(s => [s.key, s]))
  const afterByKey = new Map(after.steps.map(s => [s.key, s]))
  const steps = []

  for (const step of after.steps) {
    const old = beforeByKey.get(step.key)

    if (!old) steps.push({ key: step.key, name: step.stepName, change: 'added' })
    else if (stepShape(old, beforeKeys) !== stepShape(step, afterKeys)) steps.push({ key: step.key, name: step.stepName, change: 'changed' })
  }

  for (const step of before.steps)
    if (!afterByKey.has(step.key)) steps.push({ key: step.key, name: step.stepName, change: 'removed' })

  const beforeEdges = new Set(before.edges.map(e => edgeKey(e, beforeKeys)))
  const afterEdges = new Set(after.edges.map(e => edgeKey(e, afterKeys)))
  const edges = {
    added: after.edges.filter(e => !beforeEdges.has(edgeKey(e, afterKeys))).map(e => e.id),
    removed: before.edges.filter(e => !afterEdges.has(edgeKey(e, beforeKeys))).map(e => e.id),
  }

  const settings = Object.keys({ ...before.form, ...after.form })
    .filter(field => json(before.form?.[field]) !== json(after.form?.[field]))

  if ((before.schemaText ?? '').trim() !== (after.schemaText ?? '').trim()) settings.push('inputSchema')

  return { steps, edges, settings }
}

/** Whether a workflow draft changes nothing. */
export const isEmptyWorkflowDiff = (diff) => diff.steps.length === 0 && diff.edges.added.length === 0 && diff.edges.removed.length === 0 && diff.settings.length === 0

/** Prefix of the ids of removed steps and connections drawn on the canvas next to the draft. */
export const REMOVED_PREFIX = 'ai-removed:'

/**
 * What the canvas draws while a draft is shown: the draft, and the removed steps and connections where they were, each
 * with its change (`added`, `changed` or `removed`) for its colour. A removed step inside a box that the draft no
 * longer has is left out: its box is drawn as removed.
 */
export function draftCanvas(before, after, diff) {
  const byKey = new Map(diff.steps.map(s => [s.key, s.change]))
  const afterIdByKey = new Map(after.steps.map(s => [s.key, s.tempId]))
  const beforeKeyById = new Map(before.steps.map(s => [s.tempId, s.key]))
  const stepMarks = new Map()
  const ghostIds = new Map()

  for (const step of after.steps) {
    const change = byKey.get(step.key)

    if (change) stepMarks.set(step.tempId, change)
  }

  const ghosts = []

  // Boxes first: a removed step inside a removed box is drawn in that box.
  const ordered = [...before.steps].sort((a, b) => (a.parentId ? 1 : 0) - (b.parentId ? 1 : 0))

  for (const step of ordered) {
    if (byKey.get(step.key) !== 'removed') continue

    let parentId = null

    if (step.parentId) {
      const parentKey = beforeKeyById.get(step.parentId)

      parentId = afterIdByKey.get(parentKey) ?? ghostIds.get(step.parentId) ?? null

      if (!parentId) continue
    }

    const id = `${REMOVED_PREFIX}${step.tempId}`

    ghostIds.set(step.tempId, id)
    stepMarks.set(id, 'removed')
    ghosts.push({ ...step, tempId: id, parentId })
  }

  const edgeMarks = new Map(diff.edges.added.map(id => [id, 'added']))
  const removedEdges = new Set(diff.edges.removed)
  const afterIds = new Set(after.steps.map(s => s.tempId))
  const endOf = (stepId) => ghostIds.get(stepId) ?? afterIdByKey.get(beforeKeyById.get(stepId)) ?? null
  const ghostEdges = []

  for (const edge of before.edges) {
    if (!removedEdges.has(edge.id)) continue

    const source = endOf(edge.source)
    const target = endOf(edge.target)

    if (!source || !target || (!afterIds.has(source) && !ghostIds.has(edge.source)) || (!afterIds.has(target) && !ghostIds.has(edge.target))) continue

    const id = `${REMOVED_PREFIX}${edge.id}`

    edgeMarks.set(id, 'removed')
    ghostEdges.push({ ...edge, id, source, target })
  }

  return { steps: [...after.steps, ...ghosts], edges: [...after.edges, ...ghostEdges], stepMarks, edgeMarks }
}

/* ── Forms ───────────────────────────────────────────────────────────────── */

const propertiesOf = (schema) => (schema && typeof schema === 'object' && schema.properties && typeof schema.properties === 'object' ? schema.properties : {})

/**
 * The changes of a form draft: fields of the input schema added, changed and removed, and the size of the new layout.
 *
 * @param {object|null} schema The workflow's input schema now.
 * @param {object} draft The draft: `{ inputSchema, layout }`.
 */
export function formDraftDiff(schema, draft) {
  const before = propertiesOf(schema)
  const after = propertiesOf(draft?.inputSchema)
  const required = (s) => new Set(Array.isArray(s?.required) ? s.required : [])
  const requiredBefore = required(schema)
  const requiredAfter = required(draft?.inputSchema)
  const fields = []

  for (const [name, definition] of Object.entries(after)) {
    if (!(name in before)) fields.push({ name, change: 'added' })
    else if (json(before[name]) !== json(definition) || requiredBefore.has(name) !== requiredAfter.has(name)) fields.push({ name, change: 'changed' })
  }

  for (const name of Object.keys(before))
    if (!(name in after)) fields.push({ name, change: 'removed' })

  const steps = draft?.layout?.steps ?? []
  const sections = steps.flatMap(s => s.sections ?? [])

  return {
    fields,
    schemaChanged: json(schema ?? null) !== json(draft?.inputSchema ?? null),
    layout: { steps: steps.length, sections: sections.length, fields: sections.reduce((n, s) => n + (s.fields?.length ?? 0), 0) },
  }
}

/* ── Apps ────────────────────────────────────────────────────────────────── */

/**
 * The changes of an app page draft: components added, changed and removed, by id.
 *
 * @param {object[]} before The components now.
 * @param {object[]} after The components of the draft.
 */
export function appDraftDiff(before, after) {
  const old = new Map((before ?? []).map(c => [c.id, c]))
  const ids = new Set((after ?? []).map(c => c.id))
  const components = []

  for (const component of after ?? []) {
    const was = old.get(component.id)

    if (!was) components.push({ id: component.id, type: component.type, change: 'added' })
    else if (json(clean(was)) !== json(clean(component))) components.push({ id: component.id, type: component.type, change: 'changed' })
  }

  for (const component of before ?? [])
    if (!ids.has(component.id)) components.push({ id: component.id, type: component.type, change: 'removed' })

  return { components }
}

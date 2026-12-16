/**
 * Boxes on the canvas: a ForEach that runs the steps inside it for every item, and a TryCatch that runs the steps inside
 * it and takes its error port (the catch branch) when one fails. In the document the steps inside a box are ordinary
 * steps with `parentId`, drawn at a position relative to the box. Also the clipboard of several steps.
 * No React in here.
 */

import { BODY_ORIGIN, NODE_TYPE, descendantsOf, holdsSteps, isTempId, makeKey, nextOrder } from './workflowDoc'
import { NODE_HEIGHT, NODE_WIDTH, autoLayout } from './autoLayout'

/** Space around the steps inside a box. */
export const BOX_PADDING = 24

/** Smallest box: its own card and room for one step under it. */
export const BOX_MIN = { width: NODE_WIDTH + 2 * BOX_PADDING + 40, height: BODY_ORIGIN.y + NODE_HEIGHT + BOX_PADDING }

/** A new id for a step inside a box. The server keeps it, so the runs of the step stay with it. */
export const newBodyId = () => (globalThis.crypto?.randomUUID?.() ?? 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => {
  const r = Math.random() * 16 | 0

  return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16)
}))

/**
 * The size of a box: around the steps inside it, at least {@link BOX_MIN}. `heightOf` gives a step's measured height.
 * Boxes inside a box are as large as their own steps make them.
 */
export function boxSize(steps, boxId, heightOf = () => NODE_HEIGHT) {
  let width = BOX_MIN.width
  let height = BOX_MIN.height

  for (const step of steps) {
    if (step.parentId !== boxId) continue

    const own = holdsSteps(step) ? boxSize(steps, step.tempId, heightOf) : { width: NODE_WIDTH, height: heightOf(step.tempId) ?? NODE_HEIGHT }

    width = Math.max(width, step.positionX + own.width + BOX_PADDING)
    height = Math.max(height, step.positionY + own.height + BOX_PADDING)
  }

  return { width: Math.round(width), height: Math.round(height) }
}

/** Where a step is on the canvas: its own position plus those of the boxes it is in. */
export function absolutePosition(steps, id) {
  let x = 0
  let y = 0
  let current = steps.find(s => s.tempId === id)
  const seen = new Set()

  while (current && !seen.has(current.tempId)) {
    seen.add(current.tempId)
    x += current.positionX
    y += current.positionY
    current = current.parentId ? steps.find(s => s.tempId === current.parentId) : null
  }

  return { x, y }
}

/** Steps sorted so that every box comes before the steps inside it, as React Flow wants. */
export function parentsFirst(steps) {
  const depth = new Map()
  const depthOf = (step) => {
    if (!step?.parentId) return 0
    if (depth.has(step.tempId)) return depth.get(step.tempId)

    depth.set(step.tempId, 0)

    const value = 1 + depthOf(steps.find(s => s.tempId === step.parentId))

    depth.set(step.tempId, value)

    return value
  }

  return [...steps].sort((a, b) => depthOf(a) - depthOf(b))
}

/**
 * The innermost box under a point of the canvas that can take the steps: not one of them, and not inside one of them.
 * Null when there is none.
 */
export function boxAt(steps, point, movingIds, heightOf) {
  const excluded = new Set(movingIds.flatMap(id => [id, ...descendantsOf(steps, id)]))
  let found = null
  let foundArea = Infinity

  for (const box of steps.filter(s => holdsSteps(s) && !excluded.has(s.tempId))) {
    const at = absolutePosition(steps, box.tempId)
    const size = boxSize(steps, box.tempId, heightOf)

    if (point.x < at.x || point.y < at.y || point.x > at.x + size.width || point.y > at.y + size.height) continue

    // The smallest box under the point is the innermost.
    if (size.width * size.height < foundArea) {
      found = box.tempId
      foundArea = size.width * size.height
    }
  }

  return found
}

/** A step at the top, outside every box. */
function withoutParent(step) {
  const copy = { ...step }

  delete copy.parentId

  return copy
}

/** The document with steps called by other ids, in the edges and the boxes too. */
export function renameSteps(doc, ids) {
  if (ids.size === 0) return doc

  const map = (id) => ids.get(id) ?? id

  return {
    ...doc,
    steps: doc.steps.map(s => ({ ...s, tempId: map(s.tempId), ...(s.parentId ? { parentId: map(s.parentId) } : {}) })),
    edges: doc.edges.map(e => ({ ...e, source: map(e.source), target: map(e.target) })),
  }
}

/**
 * Moves steps into a box, or out of every box when `boxId` is null, keeping them where they are on the canvas. Their
 * connections to steps that end up on the other side of the box's border are dropped: a body only connects inside.
 * Steps inside a box get ids the server keeps; steps that come out get temporary ones from `newTempId`, so the server
 * makes them anew around the box.
 *
 * @returns {{ doc: object, dropped: number, ids: Map<string, string> }} `ids` maps the old ids of renamed steps.
 */
export function moveToBox(doc, stepIds, boxId, newTempId) {
  const moving = new Set(stepIds.filter(id => id !== boxId && !(boxId && descendantsOf(doc.steps, id).includes(boxId))))
  // A step whose box moves too stays in it.
  const roots = [...moving].filter(id => !moving.has(doc.steps.find(s => s.tempId === id)?.parentId))

  if (roots.length === 0) return { doc, dropped: 0, ids: new Map() }

  const origin = boxId ? absolutePosition(doc.steps, boxId) : { x: 0, y: 0 }
  const place = new Map(roots.map(id => {
    const at = absolutePosition(doc.steps, id)

    return [id, {
      positionX: Math.max(boxId ? BOX_PADDING : -Infinity, Math.round(at.x - origin.x)),
      positionY: Math.max(boxId ? BODY_ORIGIN.y : -Infinity, Math.round(at.y - origin.y)),
    }]
  }))

  let steps = doc.steps.map(s => place.has(s.tempId)
    ? (boxId ? { ...s, parentId: boxId, ...place.get(s.tempId) } : withoutParent({ ...s, ...place.get(s.tempId) }))
    : s)

  // Every step that moved, with what is inside it.
  const moved = new Set(roots.flatMap(id => [id, ...descendantsOf(steps, id)]))
  const scope = (id) => steps.find(s => s.tempId === id)?.parentId ?? null
  const edges = doc.edges.filter(e => !(moved.has(e.source) || moved.has(e.target)) || scope(e.source) === scope(e.target))
  const dropped = doc.edges.length - edges.length

  // Inside a box ids are the server's to keep; outside, a step new to the top level is made anew when saved.
  const ids = new Map()

  for (const id of moved) {
    const step = steps.find(s => s.tempId === id)

    if (step.parentId && isTempId(id)) ids.set(id, newBodyId())
    else if (!step.parentId && !isTempId(id)) ids.set(id, newTempId())
  }

  steps = steps.map(s => moved.has(s.tempId) ? { ...s, keyAuto: undefined } : s)

  return { doc: renameSteps({ ...doc, steps, edges }, ids), dropped, ids }
}

/**
 * Puts steps in a new TryCatch box, in their place. Connections from outside into them now go into the box, and those
 * from them to the outside leave from the box's success port; connections between them stay inside.
 *
 * @param {object} box The new TryCatch step, without a position: it is put around the steps.
 */
export function wrapInTryCatch(doc, stepIds, box, newTempId) {
  const chosen = doc.steps.filter(s => stepIds.includes(s.tempId))
  const parentId = chosen[0]?.parentId ?? null

  // Only steps side by side, in the same place: the box goes where they are.
  const members = chosen.filter(s => (s.parentId ?? null) === parentId).map(s => s.tempId)

  if (members.length === 0) return { doc, ids: new Map() }

  const set = new Set(members)
  const left = Math.min(...chosen.filter(s => set.has(s.tempId)).map(s => s.positionX))
  const top = Math.min(...chosen.filter(s => set.has(s.tempId)).map(s => s.positionY))
  const boxStep = {
    ...box,
    nodeType: NODE_TYPE.tryCatch,
    config: { body: {} },
    positionX: Math.round(left - BOX_PADDING),
    positionY: Math.round(top - BODY_ORIGIN.y),
    ...(parentId ? { parentId } : {}),
  }

  // Edges across the border of the new box: they now start or end at the box. The first one of each pair stays.
  const seen = new Set()
  const edges = []

  for (const edge of doc.edges) {
    const fromInside = set.has(edge.source)
    const toInside = set.has(edge.target)
    let next = edge

    if (fromInside && !toInside) next = { ...edge, source: boxStep.tempId, sourceHandle: null }
    else if (!fromInside && toInside) next = { ...edge, target: boxStep.tempId, targetHandle: null }

    const pair = `${next.source}>${next.target}>${next.sourceHandle ?? ''}`

    if (next !== edge && seen.has(pair)) continue

    seen.add(pair)
    edges.push(next)
  }

  const withBox = { ...doc, steps: [...doc.steps, boxStep], edges }

  return moveToBox(withBox, members, boxStep.tempId, newTempId)
}

/* ── Clipboard ───────────────────────────────────────────────────────────── */

/** What is copied: the chosen steps, the steps inside the boxes among them, and the edges between all of them. */
export function copySteps(doc, stepIds) {
  const roots = stepIds.filter(id => doc.steps.some(s => s.tempId === id))
  const ids = new Set(roots.flatMap(id => [id, ...descendantsOf(doc.steps, id)]))

  if (ids.size === 0) return null

  return {
    roots,
    steps: doc.steps.filter(s => ids.has(s.tempId)).map(s => ({ ...s, ...(roots.includes(s.tempId) ? absolutePosition(doc.steps, s.tempId) : { x: s.positionX, y: s.positionY }) })),
    edges: doc.edges.filter(e => ids.has(e.source) && ids.has(e.target)),
  }
}

/**
 * Pastes what was copied: new ids and keys for every step, its edges between them, at `at` (the top left of what was
 * copied) or next to where it was, and inside `boxId` when given.
 *
 * @returns {{ doc: object, pasted: string[] }} The ids of the pasted steps at the top (not those inside boxes).
 */
export function pasteSteps(doc, clip, { at = null, boxId = null, newTempId, copyName = (name) => name } = {}) {
  if (!clip?.steps?.length) return { doc, pasted: [] }

  const roots = new Set(clip.roots)
  const rootSteps = clip.steps.filter(s => roots.has(s.tempId))
  const left = Math.min(...rootSteps.map(s => s.x))
  const top = Math.min(...rootSteps.map(s => s.y))
  const origin = boxId ? absolutePosition(doc.steps, boxId) : { x: 0, y: 0 }
  const shift = at ? { x: at.x - left, y: at.y - top } : { x: 60, y: 60 }

  const ids = new Map()
  const taken = new Set(doc.steps.map(s => s.key))
  let order = nextOrder(doc.steps)

  // A step inside a box keeps a server id of its own; one at the top is new until saved.
  for (const step of clip.steps) {
    const inBox = roots.has(step.tempId) ? !!boxId : true

    ids.set(step.tempId, inBox ? newBodyId() : newTempId())
  }

  const pasted = clip.steps.map(step => {
    const key = makeKey(step.key || step.stepName, taken)
    const isRoot = roots.has(step.tempId)
    const { x, y, ...rest } = step

    taken.add(key)

    const position = isRoot
      ? {
        positionX: Math.round(x + shift.x - origin.x),
        positionY: Math.round(y + shift.y - origin.y),
      }
      : { positionX: x, positionY: y }

    if (isRoot && boxId) {
      position.positionX = Math.max(BOX_PADDING, position.positionX)
      position.positionY = Math.max(BODY_ORIGIN.y, position.positionY)
    }

    const parentId = isRoot ? boxId : ids.get(step.parentId)

    return {
      ...withoutParent(rest),
      tempId: ids.get(step.tempId),
      key,
      keyAuto: undefined,
      order: order++,
      stepName: isRoot ? copyName(step.stepName) : step.stepName,
      ...position,
      ...(parentId ? { parentId } : {}),
    }
  })

  let edgeSeq = 0
  const edges = clip.edges.map(edge => ({
    ...edge,
    id: `e-${ids.get(edge.source)}-${ids.get(edge.target)}-paste${Date.now()}${edgeSeq++}`,
    source: ids.get(edge.source),
    target: ids.get(edge.target),
  }))

  return {
    doc: { ...doc, steps: [...doc.steps, ...pasted], edges: [...doc.edges, ...edges] },
    pasted: clip.roots.map(id => ids.get(id)),
  }
}

/**
 * Steps laid out left to right in the order they run: those inside each box within it, under its card, and the boxes as
 * large as their steps make them. Returns the new position of every step, relative to its box.
 */
export function arrangeSteps(steps, edges, heightOf = () => NODE_HEIGHT) {
  const positions = new Map()
  let placed = steps

  // The innermost boxes first: a box's size depends on where its steps are.
  const depth = (step) => {
    let n = 0

    for (let p = step.parentId; p; p = steps.find(s => s.tempId === p)?.parentId) n++

    return n
  }

  const groups = [null, ...steps.filter(holdsSteps).map(s => s.tempId)]
    .sort((a, b) => (b ? depth(steps.find(s => s.tempId === b)) + 1 : 0) - (a ? depth(steps.find(s => s.tempId === a)) + 1 : 0))

  for (const parentId of groups) {
    const inner = placed.filter(s => (s.parentId ?? null) === parentId)

    if (inner.length === 0) continue

    const layout = autoLayout(
      inner.map(s => {
        const size = holdsSteps(s) ? boxSize(placed, s.tempId, heightOf) : { width: NODE_WIDTH, height: heightOf(s.tempId) ?? NODE_HEIGHT }

        return { id: s.tempId, order: s.order, width: size.width, height: size.height }
      }),
      edges.map(e => ({ sourceStepId: e.source, targetStepId: e.target })))

    // autoLayout starts 40 from the corner; inside a box the steps start under its card.
    const shift = parentId ? { x: BOX_PADDING - 40, y: BODY_ORIGIN.y - 40 } : { x: 0, y: 0 }

    for (const step of inner) {
      const at = layout.get(step.tempId)

      positions.set(step.tempId, { x: at.x + shift.x, y: at.y + shift.y })
    }

    placed = placed.map(s => positions.has(s.tempId) ? { ...s, positionX: positions.get(s.tempId).x, positionY: positions.get(s.tempId).y } : s)
  }

  return positions
}

import { describe, expect, it } from 'vitest'
import { t } from '../../../i18n'
import { BODY_ORIGIN, NODE_TYPE, connectionProblem, docFromApi, findSaveError, formFromApi, remapStepIds, toPayload, withStep, without } from './workflowDoc'
import { BOX_MIN, BOX_PADDING, absolutePosition, arrangeSteps, boxAt, boxSize, copySteps, moveToBox, parentsFirst, pasteSteps, wrapInTryCatch } from './bodies'

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/

const step = (tempId, more = {}) => ({
  tempId, key: tempId.replace(/-/g, '_'), nodeType: NODE_TYPE.task, jobId: 'job', stepName: tempId, order: 1, config: null, inputText: '',
  policy: null, delaySeconds: 0, positionX: 0, positionY: 0, ...more,
})

const edge = (source, target, sourceHandle = null) => ({
  id: `${source}>${target}:${sourceHandle}`, source, target, sourceHandle, targetHandle: null, label: '', order: 1, edgeConfigJson: null,
})

const box = (tempId, more = {}) => step(tempId, { nodeType: NODE_TYPE.tryCatch, jobId: '', config: { body: {} }, ...more })
const doc = (steps, edges = []) => ({ form: formFromApi({ name: 'W', isActive: true }), steps, edges, schemaText: '', notes: [] })

let seq = 100
const newTempId = () => `step-${seq++}`

const API = {
  name: 'W',
  isActive: true,
  steps: [
    { id: 'a', key: 'load', stepName: 'Load', nodeType: 0, jobId: 'j1', order: 1, positionX: 0, positionY: 0 },
    {
      id: 'b',
      key: 'each',
      stepName: 'Each',
      nodeType: 7,
      order: 2,
      positionX: 300,
      positionY: 0,
      config: {
        items: '{{ steps.load.output }}',
        body: {
          steps: [
            { id: '11111111-1111-4111-8111-111111111111', key: 'fetch', stepName: 'Fetch', nodeType: 0, jobId: 'j2', order: 1, positionX: 24, positionY: 150, input: { id: '{{ input.id }}' } },
            { id: '22222222-2222-4222-8222-222222222222', key: 'save', stepName: 'Save', nodeType: 0, jobId: 'j3', order: 2, positionX: 330, positionY: 150 },
          ],
          edges: [{ sourceStepId: '11111111-1111-4111-8111-111111111111', targetStepId: '22222222-2222-4222-8222-222222222222' }],
        },
      },
    },
  ],
  edges: [{ sourceStepId: 'a', targetStepId: 'b' }],
}

describe('bodies in the document', () => {
  it('draws the steps of a body inside its box and folds them back when saving', () => {
    const d = docFromApi(API)

    expect(d.steps.map(s => [s.key, s.parentId ?? null])).toEqual([['load', null], ['each', null], ['fetch', 'b'], ['save', 'b']])
    expect(d.steps.find(s => s.key === 'each').config).toEqual({ items: '{{ steps.load.output }}', body: {} })
    expect(d.edges).toHaveLength(2)

    const payload = toPayload(d)

    expect(payload.steps.map(s => s.key)).toEqual(['load', 'each'])
    expect(payload.edges).toHaveLength(1)

    const body = payload.steps[1].config.body

    expect(body.steps.map(s => [s.id, s.key])).toEqual([['11111111-1111-4111-8111-111111111111', 'fetch'], ['22222222-2222-4222-8222-222222222222', 'save']])
    expect(body.steps[0].input).toEqual({ id: '{{ input.id }}' })
    expect(body.edges).toEqual([{ sourceStepId: '11111111-1111-4111-8111-111111111111', targetStepId: '22222222-2222-4222-8222-222222222222', sourcePort: null }])
  })

  it('lays out a body without positions under the card of its box', () => {
    const api = structuredClone(API)

    for (const s of api.steps[1].config.body.steps) {
      delete s.positionX
      delete s.positionY
    }

    const inner = docFromApi(api).steps.filter(s => s.parentId)

    expect(Math.min(...inner.map(s => s.positionX))).toBeGreaterThanOrEqual(BODY_ORIGIN.x)
    expect(Math.min(...inner.map(s => s.positionY))).toBeGreaterThanOrEqual(BODY_ORIGIN.y)
  })

  it('does not connect a step inside a box to one outside it', () => {
    const d = docFromApi(API)

    expect(connectionProblem(d.edges, { source: 'a', target: '11111111-1111-4111-8111-111111111111' }, null, d.steps)).toBe(t('builder:problems.crossesBox'))
    expect(connectionProblem([], { source: '22222222-2222-4222-8222-222222222222', target: '11111111-1111-4111-8111-111111111111' }, null, d.steps)).toBeNull()
  })

  it('moves the steps inside a box along when the box gets its server id', () => {
    const d = remapStepIds(doc([box('step-1'), step('11111111-1111-4111-8111-111111111111', { parentId: 'step-1' })]), new Map([['step-1', 'srv']]))

    expect(d.steps.map(s => [s.tempId, s.parentId ?? null])).toEqual([['srv', null], ['11111111-1111-4111-8111-111111111111', 'srv']])
  })

  it('removes a box with the steps inside it', () => {
    const d = without(docFromApi(API), ['b'], [])

    expect(d.steps.map(s => s.key)).toEqual(['load'])
    expect(d.edges).toEqual([])
  })

  it('drops the steps inside a ForEach that is switched to run a workflow', () => {
    const d = docFromApi(API)
    const each = d.steps.find(s => s.key === 'each')
    const next = withStep(d, { ...each, config: { items: each.config.items, workflowId: 'w' } })

    expect(next.steps.map(s => s.key)).toEqual(['load', 'each'])
    expect(next.edges).toHaveLength(1)
  })

  it('refuses an empty box and an inline step inside one, even in a draft', () => {
    expect(findSaveError(doc([box('step-1')]), { draft: true }).message).toBe(t('builder:problems.emptyBox'))
    expect(findSaveError(doc([box('step-1'), step('11111111-1111-4111-8111-111111111111', { key: 'inner', parentId: 'step-1', jobId: '', config: { inline: { jobType: 'X' } } })]), { draft: true }).message)
      .toBe(t('builder:problems.inlineInBox'))
  })
})

describe('box geometry', () => {
  const steps = [
    box('outer', { positionX: 100, positionY: 100 }),
    step('in', { parentId: 'outer', positionX: BOX_PADDING, positionY: BODY_ORIGIN.y }),
    box('inner', { parentId: 'outer', positionX: 400, positionY: BODY_ORIGIN.y }),
    step('deep', { parentId: 'inner', positionX: BOX_PADDING, positionY: BODY_ORIGIN.y }),
  ]

  it('grows a box around the steps and boxes inside it', () => {
    const inner = boxSize(steps, 'inner')
    const outer = boxSize(steps, 'outer')

    expect(inner).toEqual(BOX_MIN)
    expect(outer.width).toBe(400 + inner.width + BOX_PADDING)
    expect(boxSize([box('empty')], 'empty')).toEqual(BOX_MIN)
  })

  it('finds where a step is on the canvas and the innermost box under a point', () => {
    expect(absolutePosition(steps, 'deep')).toEqual({ x: 100 + 400 + BOX_PADDING, y: 100 + 2 * BODY_ORIGIN.y })
    expect(boxAt(steps, { x: 100 + 410, y: 100 + BODY_ORIGIN.y + 10 }, [])).toBe('inner')
    expect(boxAt(steps, { x: 110, y: 110 }, [])).toBe('outer')
    expect(boxAt(steps, { x: 110, y: 110 }, ['outer'])).toBeNull()
    expect(boxAt(steps, { x: 0, y: 0 }, [])).toBeNull()
  })

  it('puts every box before the steps inside it', () => {
    const sorted = parentsFirst([...steps].reverse()).map(s => s.tempId)

    expect(sorted.indexOf('outer')).toBeLessThan(sorted.indexOf('inner'))
    expect(sorted.indexOf('inner')).toBeLessThan(sorted.indexOf('deep'))
  })
})

describe('moving steps into and out of boxes', () => {
  it('moves a step into a box where it is, with a server id, and drops connections across the border', () => {
    const d = doc([step('step-1', { positionX: 0, positionY: 0 }), box('step-2', { positionX: 300, positionY: 0 }), step('step-3', { positionX: 350, positionY: 200 })],
      [edge('step-1', 'step-3'), edge('step-1', 'step-2')])
    const { doc: next, dropped, ids } = moveToBox(d, ['step-3'], 'step-2', newTempId)
    const moved = next.steps.find(s => s.key === 'step_3')

    expect(dropped).toBe(1)
    expect(moved.tempId).toMatch(GUID)
    expect(ids.get('step-3')).toBe(moved.tempId)
    expect(moved).toMatchObject({ parentId: 'step-2', positionX: 50, positionY: 200 })
    expect(next.edges).toEqual([edge('step-1', 'step-2')])
  })

  it('takes a step out of its box with a temporary id', () => {
    const d = doc([box('step-1', { positionX: 100, positionY: 100 }), step('11111111-1111-4111-8111-111111111111', { parentId: 'step-1', positionX: 30, positionY: 160 })])
    const { doc: next } = moveToBox(d, ['11111111-1111-4111-8111-111111111111'], null, newTempId)
    const moved = next.steps.find(s => s.key.startsWith('11111111'))

    expect(moved.parentId).toBeUndefined()
    expect(moved.tempId).toMatch(/^step-\d+$/)
    expect(moved).toMatchObject({ positionX: 130, positionY: 260 })
  })

  it('does not put a box inside itself or one of its own boxes', () => {
    const d = doc([box('step-1'), box('22222222-2222-4222-8222-222222222222', { parentId: 'step-1' })])

    expect(moveToBox(d, ['step-1'], '22222222-2222-4222-8222-222222222222', newTempId).doc).toBe(d)
    expect(moveToBox(d, ['step-1'], 'step-1', newTempId).doc).toBe(d)
  })

  it('wraps steps in a TryCatch: their connections to the outside go to the box', () => {
    const d = doc(
      [step('step-1'), step('step-2', { positionX: 300 }), step('step-3', { positionX: 600 }), step('step-4', { positionX: 900 })],
      [edge('step-1', 'step-2'), edge('step-2', 'step-3'), edge('step-3', 'step-4'), edge('step-3', 'step-4', 'error')],
    )
    const { doc: next } = wrapInTryCatch(d, ['step-2', 'step-3'], { tempId: 'step-9', key: 'try', stepName: 'Try', order: 9 }, newTempId)
    const tryStep = next.steps.find(s => s.tempId === 'step-9')
    const inner = next.steps.filter(s => s.parentId === 'step-9')

    expect(tryStep).toMatchObject({ nodeType: NODE_TYPE.tryCatch, positionX: 300 - BOX_PADDING, positionY: -BODY_ORIGIN.y })
    expect(inner.map(s => s.key)).toEqual(['step_2', 'step_3'])
    expect(inner.every(s => GUID.test(s.tempId))).toBe(true)

    const shape = next.edges.map(e => [next.steps.find(s => s.tempId === e.source).key, next.steps.find(s => s.tempId === e.target).key, e.sourceHandle])

    expect(shape).toEqual([['step_1', 'try', null], ['step_2', 'step_3', null], ['try', 'step_4', null]])
  })
})

describe('clipboard', () => {
  const d = doc([
    step('step-1', { positionX: 10, positionY: 20 }),
    box('step-2', { positionX: 300, positionY: 0 }),
    step('11111111-1111-4111-8111-111111111111', { key: 'inside', parentId: 'step-2', positionX: 24, positionY: 150 }),
  ], [edge('step-1', 'step-2')])

  it('copies the chosen steps with what is inside their boxes and the edges between them', () => {
    const clip = copySteps(d, ['step-1', 'step-2'])

    expect(clip.roots).toEqual(['step-1', 'step-2'])
    expect(clip.steps).toHaveLength(3)
    expect(clip.edges).toHaveLength(1)
  })

  it('pastes with new ids and keys, next to the copy or at a point', () => {
    const clip = copySteps(d, ['step-1', 'step-2'])
    const { doc: next, pasted } = pasteSteps(d, clip, { newTempId, copyName: n => `${n} (copy)` })
    const added = next.steps.slice(3)

    expect(added).toHaveLength(3)
    expect(new Set(next.steps.map(s => s.key)).size).toBe(6)
    expect(pasted.every(id => /^step-\d+$/.test(id))).toBe(true)

    const inside = added.find(s => s.parentId)

    expect(inside.tempId).toMatch(GUID)
    expect(inside.parentId).toBe(pasted[1])
    expect(added.find(s => s.tempId === pasted[0])).toMatchObject({ positionX: 70, positionY: 80, stepName: 'step-1 (copy)' })
    expect(next.edges.at(-1)).toMatchObject({ source: pasted[0], target: pasted[1] })

    const atPoint = pasteSteps(d, clip, { at: { x: 1000, y: 1000 }, newTempId })

    expect(atPoint.doc.steps.find(s => s.tempId === atPoint.pasted[0])).toMatchObject({ positionX: 1000, positionY: 1020 })
  })

  it('pastes into a box with server ids', () => {
    const { doc: next, pasted } = pasteSteps(d, copySteps(d, ['step-1']), { boxId: 'step-2', at: { x: 310, y: 160 }, newTempId })
    const added = next.steps.find(s => s.tempId === pasted[0])

    expect(added.tempId).toMatch(GUID)
    expect(added).toMatchObject({ parentId: 'step-2', positionX: BOX_PADDING, positionY: 160 })
  })

})

describe('arranging', () => {
  it('lays out the steps inside a box under its card and makes room for the box', () => {
    const steps = [
      step('step-1'),
      box('step-2'),
      step('11111111-1111-4111-8111-111111111111', { parentId: 'step-2' }),
      step('22222222-2222-4222-8222-222222222222', { parentId: 'step-2' }),
      step('step-3'),
    ]
    const edges = [edge('step-1', 'step-2'), edge('step-2', 'step-3'), edge('11111111-1111-4111-8111-111111111111', '22222222-2222-4222-8222-222222222222')]
    const at = arrangeSteps(steps, edges)

    expect(at.get('11111111-1111-4111-8111-111111111111')).toEqual({ x: BOX_PADDING, y: BODY_ORIGIN.y })
    expect(at.get('22222222-2222-4222-8222-222222222222').x).toBeGreaterThan(BOX_PADDING + 240)

    const placed = steps.map(s => ({ ...s, positionX: at.get(s.tempId).x, positionY: at.get(s.tempId).y }))
    const size = boxSize(placed, 'step-2')

    expect(at.get('step-3').x).toBeGreaterThan(at.get('step-2').x + size.width)
  })
})

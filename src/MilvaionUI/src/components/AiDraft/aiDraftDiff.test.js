import { describe, it, expect } from 'vitest'
import { REMOVED_PREFIX, appDraftDiff, draftCanvas, formDraftDiff, isEmptyWorkflowDiff, workflowDraftDiff } from './aiDraftDiff'

const step = (tempId, key, extra = {}) => ({ tempId, key, stepName: key, nodeType: 0, jobId: 'job-1', config: null, inputText: '', positionX: 0, positionY: 0, ...extra })
const edge = (id, source, target, sourceHandle = null) => ({ id, source, target, sourceHandle, targetHandle: null })
const doc = (steps, edges = [], form = { name: 'Orders' }) => ({ form, steps, edges, schemaText: '', notes: [] })

describe('workflowDraftDiff', () => {
  it('finds steps added, changed and removed by key, and ignores positions', () => {
    const before = doc([step('a', 'fetch'), step('b', 'mail'), step('c', 'old')], [edge('e1', 'a', 'b'), edge('e2', 'b', 'c')])
    const after = doc([
      step('a', 'fetch', { positionX: 500 }),
      step('b', 'mail', { inputText: '{"to":"ops"}' }),
      step('step-9', 'notify'),
    ], [edge('e1', 'a', 'b'), edge('e3', 'b', 'step-9')])

    const diff = workflowDraftDiff(before, after)

    expect(diff.steps).toEqual([
      { key: 'mail', name: 'mail', change: 'changed' },
      { key: 'notify', name: 'notify', change: 'added' },
      { key: 'old', name: 'old', change: 'removed' },
    ])
    expect(diff.edges).toEqual({ added: ['e3'], removed: ['e2'] })
    expect(diff.settings).toEqual([])
  })

  it('compares connections by the keys and ports they join, not by their ids', () => {
    const before = doc([step('a', 'check', { nodeType: 1 }), step('b', 'yes')], [edge('e1', 'a', 'b', 'true')])
    const after = doc([step('x', 'check', { nodeType: 1 }), step('y', 'yes')], [edge('other', 'x', 'y', 'true')])

    const diff = workflowDraftDiff(before, after)

    expect(isEmptyWorkflowDiff(diff)).toBe(true)
  })

  it('reports changed settings and input schema', () => {
    const before = doc([step('a', 'x')])
    const after = { ...doc([step('a', 'x')], [], { name: 'Orders v2' }), schemaText: '{"type":"object"}' }

    expect(workflowDraftDiff(before, after).settings).toEqual(['name', 'inputSchema'])
  })

  it('counts a step moved into a box as changed', () => {
    const before = doc([step('box', 'guard', { nodeType: 60 }), step('a', 'call')])
    const after = doc([step('box', 'guard', { nodeType: 60 }), step('a', 'call', { parentId: 'box' })])

    expect(workflowDraftDiff(before, after).steps).toEqual([{ key: 'call', name: 'call', change: 'changed' }])
  })
})

describe('draftCanvas', () => {
  it('draws removed steps and connections next to the draft, each with its change', () => {
    const before = doc([step('a', 'fetch'), step('b', 'old')], [edge('e1', 'a', 'b')])
    const after = doc([step('a', 'fetch'), step('step-2', 'fresh')], [edge('e2', 'a', 'step-2')])
    const diff = workflowDraftDiff(before, after)

    const canvas = draftCanvas(before, after, diff)

    expect(canvas.steps.map(s => s.tempId)).toEqual(['a', 'step-2', `${REMOVED_PREFIX}b`])
    expect(canvas.stepMarks.get('step-2')).toBe('added')
    expect(canvas.stepMarks.get(`${REMOVED_PREFIX}b`)).toBe('removed')
    expect(canvas.stepMarks.has('a')).toBe(false)
    expect(canvas.edges.find(e => e.id === `${REMOVED_PREFIX}e1`)).toMatchObject({ source: 'a', target: `${REMOVED_PREFIX}b` })
    expect(canvas.edgeMarks.get('e2')).toBe('added')
    expect(canvas.edgeMarks.get(`${REMOVED_PREFIX}e1`)).toBe('removed')
  })

  it('keeps a removed step inside its removed box, and leaves out one whose box is gone otherwise', () => {
    const before = doc([step('box', 'loop', { nodeType: 7 }), step('in', 'inner', { parentId: 'box' })])
    const after = doc([step('step-1', 'other')])
    const canvas = draftCanvas(before, after, workflowDraftDiff(before, after))

    expect(canvas.steps.find(s => s.key === 'inner').parentId).toBe(`${REMOVED_PREFIX}box`)
  })
})

describe('formDraftDiff', () => {
  it('finds fields added, changed and removed, and sizes the layout', () => {
    const schema = { type: 'object', required: ['name'], properties: { name: { type: 'string' }, phone: { type: 'string' } } }
    const draft = {
      inputSchema: { type: 'object', required: [], properties: { name: { type: 'string' }, email: { type: 'string', format: 'email' } } },
      layout: { steps: [{ sections: [{ columns: 2, fields: [{ name: 'name' }, { name: 'email' }] }] }] },
    }

    const diff = formDraftDiff(schema, draft)

    expect(diff.fields).toEqual([
      { name: 'name', change: 'changed' },
      { name: 'email', change: 'added' },
      { name: 'phone', change: 'removed' },
    ])
    expect(diff.schemaChanged).toBe(true)
    expect(diff.layout).toEqual({ steps: 1, sections: 1, fields: 2 })
  })

  it('sees no schema change when only the layout differs', () => {
    const schema = { type: 'object', properties: { a: { type: 'string' } } }

    expect(formDraftDiff(schema, { inputSchema: schema, layout: { steps: [] } }).schemaChanged).toBe(false)
  })
})

describe('appDraftDiff', () => {
  it('compares components by id and ignores empty settings', () => {
    const before = [{ id: 'title', type: 'text', text: 'Hi', variant: null }, { id: 'old', type: 'kv', key: 'x' }]
    const after = [{ id: 'title', type: 'text', text: 'Hi' }, { id: 'runs', type: 'runs', workflowId: 'w', limit: 5 }]

    expect(appDraftDiff(before, after).components).toEqual([
      { id: 'runs', type: 'runs', change: 'added' },
      { id: 'old', type: 'kv', change: 'removed' },
    ])
  })
})

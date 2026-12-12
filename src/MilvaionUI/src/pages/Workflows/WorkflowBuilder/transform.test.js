import { describe, expect, it } from 'vitest'
import { MAX_EXPRESSION_LENGTH, TRANSFORM_NODE_TYPE, defaultTransformConfig, isPath, modeOf, sampleDocument, switchMode, transformProblem, transformSummary } from './transform'
import { NODE_TYPE, defaultConfig, findSaveError, formFromApi, portsOf } from './workflowDoc'
import { nodeTypeOf } from './nodeCatalog'

const keyOf = (config) => transformProblem(config)?.key ?? null

describe('transform', () => {
  it('is a node type of the builder with success and error ports', () => {
    expect(NODE_TYPE.transform).toBe(TRANSFORM_NODE_TYPE)
    expect(defaultConfig(NODE_TYPE.transform)).toEqual(defaultTransformConfig())
    expect(nodeTypeOf(NODE_TYPE.transform).id).toBe('transform')
    expect(portsOf({ nodeType: NODE_TYPE.transform, config: defaultTransformConfig() })).toEqual(expect.arrayContaining(['success', 'error']))
  })

  it('reads the mode, JSONata when none', () => {
    expect(modeOf(null)).toBe('jsonata')
    expect(modeOf({ mode: 'map' })).toBe('map')
    expect(modeOf({ mode: 'nope' })).toBe('jsonata')
  })

  it('keeps the source when switching modes', () => {
    expect(switchMode({ mode: 'map', source: 'steps.a.result' }, 'filter')).toMatchObject({ mode: 'filter', source: 'steps.a.result', match: 'all' })
    expect(switchMode({ mode: 'filter', expression: 'x' }, 'jsonata')).toEqual({ mode: 'jsonata', expression: 'x' })
  })

  it('checks paths', () => {
    expect(isPath('steps.a.result.items')).toBe(true)
    expect(isPath('a..b')).toBe(false)
    expect(isPath('a.`b`')).toBe(false)
    expect(isPath('')).toBe(false)
  })

  it.each([
    [{ mode: 'jsonata', expression: '$sum(steps.a.result.items.price)' }, null],
    [{ mode: 'jsonata', expression: '  ' }, 'expression'],
    [{ mode: 'jsonata', expression: 'x'.repeat(MAX_EXPRESSION_LENGTH + 1) }, 'expressionLength'],
    [{ mode: 'weird' }, 'mode'],
    [{ mode: 'filter', source: 'steps.a.result', conditions: [{ field: 'status', operator: 'eq', value: 'ok' }] }, null],
    [{ mode: 'filter', source: 'steps.a.result', conditions: [] }, 'filterEmpty'],
    [{ mode: 'filter', source: 'a..b', conditions: [{ field: 'x' }] }, 'source'],
    [{ mode: 'filter', conditions: [{ field: '' }] }, 'conditionField'],
    [{ mode: 'filter', conditions: [{ field: 'x', operator: 'like' }] }, 'conditionOperator'],
    [{ mode: 'map', source: '$', fields: [{ name: 'id', path: 'customer.id' }] }, null],
    [{ mode: 'map', fields: [{ name: 'id', path: 'a' }, { name: 'id', path: 'b' }] }, 'nameTaken'],
    [{ mode: 'map', fields: [{ name: 'id', path: '' }] }, 'mapPath'],
    [{ mode: 'aggregate', groupBy: 'country', aggregations: [{ name: 'n', function: 'count' }, { name: 't', function: 'sum', field: 'amount' }] }, null],
    [{ mode: 'aggregate', aggregations: [{ name: 't', function: 'sum' }] }, 'aggregateField'],
    [{ mode: 'aggregate', aggregations: [{ name: 't', function: 'median', field: 'a' }] }, 'aggregateFunction'],
    [{ mode: 'aggregate', groupBy: 'a..b', aggregations: [{ name: 'n' }] }, 'groupBy'],
    [{ mode: 'aggregate', groupBy: 'city', aggregations: [{ name: 'city', function: 'first', field: 'city' }] }, 'groupByTaken'],
    [{ mode: 'aggregate', groupBy: 'address.city', aggregations: [{ name: ' city ', function: 'count' }] }, 'groupByTaken'],
    [{ mode: 'aggregate', groupBy: 'address.city', aggregations: [{ name: 'address', function: 'count' }] }, null],
    [{ mode: 'aggregate', aggregations: [{ name: 'city', function: 'count' }] }, null],
    [{ mode: 'map', fields: Array.from({ length: 51 }, (_, i) => ({ name: `f${i}`, path: 'a' })) }, 'tooMany'],
  ])('checks %j', (config, expected) => expect(keyOf(config)).toBe(expected))

  it('stops saving a Transform that is not set up, naming it', () => {
    const doc = (config) => ({
      form: formFromApi({ name: 'W', isActive: true }), edges: [], schemaText: '', notes: [],
      steps: [{ tempId: 't', key: 't', nodeType: NODE_TYPE.transform, jobId: '', stepName: 'Shape', order: 1, config, inputText: '', policy: null, delaySeconds: 0, positionX: 0, positionY: 0 }],
    })

    expect(findSaveError(doc({ mode: 'jsonata', expression: 'input' }))).toBeNull()
    expect(findSaveError(doc({ mode: 'jsonata', expression: '' }))?.message).toMatch(/"Shape" has no expression/)
  })

  it('makes the sample document from the preview context', () => {
    expect(sampleDocument(null)).toEqual({ input: {}, steps: {} })
    expect(sampleDocument({ input: { a: 1 }, steps: {}, missing: ['x'] })).toEqual({ input: { a: 1 }, steps: {} })
  })

  it('summarises a configuration for its card', () => {
    expect(transformSummary({ expression: 'a.b\nc' })).toBe('a.b')
    expect(transformSummary({ mode: 'map', source: 'steps.a.result', fields: [{}, {}] })).toBe('map · steps.a.result · 2')
  })
})

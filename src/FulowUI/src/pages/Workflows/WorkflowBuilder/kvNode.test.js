import { describe, expect, it } from 'vitest'
import { KV_NODE_TYPE, defaultKvConfig, kvExpression, kvProblem, kvSummary, operationOf, switchOperation } from './kvNode'
import { NODE_TYPE, defaultConfig, portsOf } from './workflowDoc'
import { nodeTypeOf } from './nodeCatalog'

describe('kvNode', () => {
  it('is a node type of the builder with success and error ports', () => {
    expect(NODE_TYPE.kvStore).toBe(KV_NODE_TYPE)
    expect(nodeTypeOf(KV_NODE_TYPE).id).toBe('kvStore')
    expect(defaultConfig(KV_NODE_TYPE)).toEqual(defaultKvConfig())
    expect(portsOf({ nodeType: KV_NODE_TYPE })).toEqual(['success', 'error'])
  })

  it('finds what a configuration lacks', () => {
    expect(kvProblem(defaultKvConfig())).toEqual({ key: 'key', values: {} })
    expect(kvProblem({ operation: 'get', key: 'orders/last-id' })).toBeNull()
    expect(kvProblem({ operation: 'get', key: 'last-{{ input.region }}' })).toBeNull()
    expect(kvProblem({ operation: 'get', key: 'bad key' })?.key).toBe('keyFormat')
    expect(kvProblem({ operation: 'get', key: 'k', namespace: 'Bad NS' })?.key).toBe('namespace')
    expect(kvProblem({ operation: 'nope', key: 'k' })?.key).toBe('operation')
    expect(kvProblem({ operation: 'set', key: 'k' })?.key).toBe('value')
    expect(kvProblem({ operation: 'set', key: 'k', value: 0 })).toBeNull()
    expect(kvProblem({ operation: 'set', key: 'k', value: 'x', ttlSeconds: -1 })?.key).toBe('ttl')
    expect(kvProblem({ operation: 'set', key: 'k', value: 'x', ttlSeconds: '{{ input.ttl }}' })).toBeNull()
    expect(kvProblem({ operation: 'increment', key: 'k', by: 'abc' })?.key).toBe('by')
    expect(kvProblem({ operation: 'delete', key: 'k', expectedVersion: -2 })?.key).toBe('version')
  })

  it('keeps key and namespace when the operation changes', () => {
    const set = switchOperation({ operation: 'get', key: 'k', namespace: 'ns', failIfMissing: true }, 'set')

    expect(set).toEqual({ operation: 'set', key: 'k', namespace: 'ns', value: '' })
    expect(switchOperation(set, 'increment')).toEqual({ operation: 'increment', key: 'k', namespace: 'ns', by: 1 })
    expect(operationOf({})).toBe('get')
  })

  it('calculates with an amount: decrement, multiply and divide, never by 0', () => {
    expect(switchOperation({ operation: 'get', key: 'k' }, 'decrement')).toEqual({ operation: 'decrement', key: 'k', namespace: '', by: 1 })
    expect(switchOperation({ operation: 'increment', key: 'k', by: 5, ttlSeconds: 60 }, 'multiply')).toEqual({ operation: 'multiply', key: 'k', namespace: '', by: 5, ttlSeconds: 60 })
    expect(switchOperation({ operation: 'get', key: 'k' }, 'divide').by).toBe(2)
    expect(kvProblem({ operation: 'divide', key: 'k', by: 0 })?.key).toBe('divideByZero')
    expect(kvProblem({ operation: 'divide', key: 'k', by: '{{ input.n }}' })).toBeNull()
    expect(kvProblem({ operation: 'multiply', key: 'k', by: 0 })).toBeNull()
    expect(kvProblem({ operation: 'decrement', key: 'k', by: 'x' })?.key).toBe('by')
  })

  it('summarizes and writes the kv() expression', () => {
    expect(kvSummary({ operation: 'increment', key: 'runs' })).toBe('increment runs')
    expect(kvSummary({ operation: 'get', key: 'k', namespace: 'billing' })).toBe('get billing/k')
    expect(kvSummary({})).toBeNull()
    expect(kvExpression('runs')).toBe("{{ kv('runs') }}")
    expect(kvExpression('runs', 'default')).toBe("{{ kv('runs') }}")
    expect(kvExpression("it's", 'billing')).toBe("{{ kv('it\\'s', 'billing') }}")
  })
})

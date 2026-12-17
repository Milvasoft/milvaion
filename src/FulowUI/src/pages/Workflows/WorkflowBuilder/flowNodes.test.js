import { describe, expect, it } from 'vitest'
import { keepNodeState, nodesWithoutHandles } from './flowNodes'

const bounds = (source = 1) => ({ source: Array.from({ length: source }, (_, i) => ({ id: `s${i}` })), target: [{ id: null }] })

describe('nodesWithoutHandles', () => {
  it('finds the steps whose handles were not measured, so that none of their edges is lost', () => {
    const nodes = [
      { id: 'measured', type: 'flow' },
      { id: 'lost', type: 'flow' },
      { id: 'empty', type: 'flow' },
      { id: 'note', type: 'note' },
      { id: 'hidden', type: 'flow', hidden: true },
    ]
    const measured = { measured: bounds(), lost: undefined, empty: { source: [], target: [] }, note: undefined, hidden: undefined }

    expect(nodesWithoutHandles(nodes, id => measured[id])).toEqual(['lost', 'empty'])
  })

  it('finds none when every step was measured', () => {
    expect(nodesWithoutHandles([{ id: 'a', type: 'flow' }, { id: 'b', type: 'flow' }], () => bounds(2))).toEqual([])
  })
})

describe('keepNodeState', () => {
  it('carries what React Flow measured over to rebuilt nodes', () => {
    const before = [{ id: 'a', type: 'flow', measured: { width: 240, height: 90 } }, { id: 'b', type: 'flow' }]
    const next = keepNodeState([{ id: 'a', type: 'flow', data: 1 }, { id: 'b', type: 'flow', data: 2 }, { id: 'c', type: 'flow' }], before)

    expect(next[0]).toEqual({ id: 'a', type: 'flow', data: 1, measured: { width: 240, height: 90 } })
    expect(next[1].measured).toBeUndefined()
    expect(next[2]).toEqual({ id: 'c', type: 'flow' })
  })
})

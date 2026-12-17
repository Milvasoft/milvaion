import { describe, expect, it } from 'vitest'
import { NODE_TYPE } from './workflowDoc'
import { canBePinned, pinsForTest, readPins, renamePin, withPin, writePins } from './pins'

const memory = () => {
  const items = new Map()

  return {
    getItem: key => items.get(key) ?? null,
    setItem: (key, value) => items.set(key, value),
    removeItem: key => items.delete(key),
    size: () => items.size,
  }
}

const steps = [
  { tempId: 'a', key: 'load', nodeType: NODE_TYPE.task },
  { tempId: 'b', key: 'check', nodeType: NODE_TYPE.condition },
  { tempId: 'c', key: 'wait', nodeType: NODE_TYPE.waitForEvent },
  { tempId: 'd', key: 'inside', nodeType: NODE_TYPE.task, parentId: 'x' },
]

describe('pinned outputs', () => {
  it('keeps the pins of a workflow in the browser', () => {
    const storage = memory()

    expect(readPins('w1', storage)).toEqual({})

    writePins('w1', { load: { rows: 3 } }, storage)

    expect(readPins('w1', storage)).toEqual({ load: { rows: 3 } })
    expect(readPins('w2', storage)).toEqual({})

    writePins('w1', {}, storage)

    expect(storage.size()).toBe(0)
  })

  it('pins, unpins and follows a renamed key', () => {
    const pins = withPin({}, 'load', [1, 2])

    expect(pins).toEqual({ load: [1, 2] })
    expect(withPin(pins, 'load', undefined)).toEqual({})
    expect(withPin(pins, 'load', null)).toEqual({ load: null })
    expect(renamePin(pins, 'load', 'fetch')).toEqual({ fetch: [1, 2] })
    expect(renamePin(pins, 'other', 'fetch')).toBe(pins)
  })

  it('sends only the pins of steps that are there and can be pinned, never the tested one', () => {
    const pins = { load: 1, check: true, wait: { ok: 1 }, inside: 2, gone: 3 }

    expect(pinsForTest(pins, steps)).toEqual({ load: 1, wait: { ok: 1 } })
    expect(pinsForTest(pins, steps, 'load')).toEqual({ wait: { ok: 1 } })
    expect(pinsForTest({}, steps)).toBeNull()
  })

  it('does not pin a branching step or a step inside a box', () => {
    expect(steps.map(canBePinned)).toEqual([true, false, true, false])
  })
})

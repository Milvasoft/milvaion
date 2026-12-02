import { describe, expect, it } from 'vitest'
import { initialState, reducer } from './useHistory'

const commit = (state, value, mergeKey = null, at = 0) => reducer(state, { type: 'commit', update: () => value, mergeKey, at })
const undo = (state) => reducer(state, { type: 'undo' })
const redo = (state) => reducer(state, { type: 'redo' })

describe('history', () => {
  it('undoes and redoes every commit', () => {
    let state = commit(commit(initialState('a'), 'b'), 'c')

    state = undo(state)
    expect(state.present).toBe('b')
    state = undo(state)
    expect(state.present).toBe('a')
    expect(undo(state)).toBe(state)

    state = redo(redo(state))
    expect(state.present).toBe('c')
    expect(redo(state)).toBe(state)
  })

  it('does not record a commit that changes nothing', () => {
    const state = initialState('a')

    expect(reducer(state, { type: 'commit', update: value => value, mergeKey: null, at: 0 })).toBe(state)
  })

  it('merges typing in the same field, and only while it goes on', () => {
    let state = commit(initialState(''), 'h', 'name', 1000)

    state = commit(state, 'he', 'name', 1500)
    state = commit(state, 'hey', 'name', 2400)
    expect(undo(state).present).toBe('')

    // After a pause, and in another field, a new step begins.
    expect(undo(commit(state, 'hey!', 'name', 4000)).present).toBe('hey')
    expect(undo(commit(state, 'x', 'other', 2500)).present).toBe('hey')
  })

  it('does not merge into a step that was undone', () => {
    const state = undo(commit(initialState(''), 'a', 'name', 1000))

    expect(undo(commit(state, 'b', 'name', 1100)).present).toBe('')
  })

  it('drops the undone future on a new commit', () => {
    const state = commit(undo(commit(initialState('a'), 'b')), 'c')

    expect(redo(state)).toBe(state)
    expect(undo(state).present).toBe('a')
  })

  it('maps every recorded state', () => {
    const state = undo(commit(commit(initialState(1), 2), 3))
    const mapped = reducer(state, { type: 'map', map: n => n * 10 })

    expect(mapped.present).toBe(20)
    expect(undo(mapped).present).toBe(10)
    expect(redo(mapped).present).toBe(30)
  })

  it('keeps a limited number of steps', () => {
    let state = initialState(0)

    for (let i = 1; i <= 500; i++) state = commit(state, i)

    expect(state.past).toHaveLength(200)
  })
})

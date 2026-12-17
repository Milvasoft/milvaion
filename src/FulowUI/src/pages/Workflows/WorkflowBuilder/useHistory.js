import { useCallback, useReducer } from 'react'

const LIMIT = 200

/** Changes with the same merge key closer together than this become one undo step. */
const MERGE_WINDOW_MS = 1000

export function reducer(state, action) {
  switch (action.type) {
    case 'commit': {
      const next = action.update(state.present)

      if (next === state.present) return state

      const merges = action.mergeKey !== null
        && action.mergeKey === state.mergeKey
        && action.at - state.changedAt < MERGE_WINDOW_MS

      return {
        past: merges ? state.past : [...state.past, state.present].slice(-LIMIT),
        present: next,
        future: [],
        mergeKey: action.mergeKey,
        changedAt: action.at,
      }
    }

    case 'undo':
      if (state.past.length === 0) return state

      return {
        past: state.past.slice(0, -1),
        present: state.past[state.past.length - 1],
        future: [state.present, ...state.future],
        mergeKey: null,
        changedAt: 0,
      }

    case 'redo':
      if (state.future.length === 0) return state

      return {
        past: [...state.past, state.present],
        present: state.future[0],
        future: state.future.slice(1),
        mergeKey: null,
        changedAt: 0,
      }

    case 'map':
      return {
        ...state,
        past: state.past.map(action.map),
        present: action.map(state.present),
        future: state.future.map(action.map),
      }

    case 'reset':
      return initialState(action.value)

    default:
      return state
  }
}

export const initialState = (value) => ({ past: [], present: value, future: [], mergeKey: null, changedAt: 0 })

/**
 * State with undo and redo. Every change goes through `commit`, so none of them can be missing
 * from the history. Typing passes a `mergeKey`, which keeps a word from becoming one undo step
 * per letter.
 */
export default function useHistory(initial) {
  const [state, dispatch] = useReducer(reducer, initial, initialState)

  const commit = useCallback((update, mergeKey = null) => dispatch({ type: 'commit', update, mergeKey, at: Date.now() }), [])
  const undo = useCallback(() => dispatch({ type: 'undo' }), [])
  const redo = useCallback(() => dispatch({ type: 'redo' }), [])
  const reset = useCallback((value) => dispatch({ type: 'reset', value }), [])

  /** Rewrites every recorded state, for changes that are not edits, such as ids given by the server. */
  const mapAll = useCallback((map) => dispatch({ type: 'map', map }), [])

  return {
    value: state.present,
    commit,
    undo,
    redo,
    reset,
    mapAll,
    canUndo: state.past.length > 0,
    canRedo: state.future.length > 0,
  }
}

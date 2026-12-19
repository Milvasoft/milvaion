import { createContext } from 'react'

/** What the full-window editor of a code field shows beside the code: a node, or null where code cannot be tried. */
export const CodeRunContext = createContext(null)

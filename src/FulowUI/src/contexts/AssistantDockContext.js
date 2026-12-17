import { createContext, useContext } from 'react'

/**
 * Lets the assistant's own page hand its conversation to the docked assistant, when the assistant opened another page.
 */
export const AssistantDockContext = createContext({ continueInDock: () => {} })

export const useAssistantDock = () => useContext(AssistantDockContext)

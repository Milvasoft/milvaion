import { createContext, useContext } from 'react'

/**
 * The docked assistant, for the pages beside it. The assistant's own page hands its conversation to the dock when the
 * assistant opened another page; an editor attaches itself so the assistant reads what it holds and proposes drafts to
 * it (see useAssistantEditor).
 */
export const AssistantDockContext = createContext({
  available: false,
  continueInDock: () => {},
  attachEditor: () => {},
  detachEditor: () => {},
  editorId: null,
})

export const useAssistantDock = () => useContext(AssistantDockContext)

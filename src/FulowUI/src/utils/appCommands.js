/*
 * Commands that a mounted component offers to the rest of the panel, so the command palette can run
 * them without reaching into the component: the assistant registers "open the assistant" once the
 * user may use it, the project switcher "switch project" while there is more than one project.
 * A command that nobody registered is not available, and the palette leaves it out.
 */

export const COMMANDS = {
  openAssistant: 'assistant.open',
  switchProject: 'projects.open',
  addWorkflowStep: 'builder.addStep',
}

const handlers = new Map()

/** Offers a command; returns the function that withdraws it (only this handler, if another replaced it). */
export function registerCommand(name, handler) {
  handlers.set(name, handler)

  return () => {
    if (handlers.get(name) === handler) handlers.delete(name)
  }
}

export function hasCommand(name) {
  return handlers.has(name)
}

/** Runs a command; false when it is not available or failed. */
export function runCommand(name, ...args) {
  const handler = handlers.get(name)
  if (!handler) return false

  try {
    handler(...args)
    return true
  } catch (error) {
    console.error(`Command ${name} failed`, error)
    return false
  }
}

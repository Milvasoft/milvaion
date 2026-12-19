/**
 * What the template gallery does with the templates of `GET /workflows/templates`. No React in here.
 */
import { NODE_TYPE } from './WorkflowBuilder/workflowDoc'

/** The order categories are listed in; one the panel does not know comes last. */
export const CATEGORIES = ['building-blocks', 'monitoring', 'data', 'forms', 'apps', 'ai', 'development']

const rank = (category) => {
  const index = CATEGORIES.indexOf(category)

  return index === -1 ? CATEGORIES.length : index
}

/** The templates whose texts match the search, grouped by category in the order of the page. */
export function groupTemplates(templates, search = '') {
  const words = search.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean)
  const groups = new Map()

  for (const template of templates ?? []) {
    const text = [template.name, template.description, ...(template.needs ?? [])].join(' ').toLocaleLowerCase()

    if (!words.every(word => text.includes(word))) continue

    groups.set(template.category, [...(groups.get(template.category) ?? []), template])
  }

  return [...groups].sort(([a], [b]) => rank(a) - rank(b)).map(([category, items]) => ({ category, items }))
}

const workerFor = (workers, jobType) =>
  (workers ?? []).find(w => !w?.metadata?.isExternal && (w?.jobNames ?? []).includes(jobType))?.workerId

/**
 * The create request of a template, filled with what the project has: the worker that runs each job, the connection of
 * each app, the AI connection. What is missing keeps the template's own value, for the user to pick in the builder.
 */
export function workflowOf(template, { name, description, workers, connections, aiConnections } = {}) {
  const workflow = structuredClone(template.workflow)

  for (const step of workflow.steps) {
    const inline = step.config?.inline

    if (inline) inline.workerId = workerFor(workers, inline.jobType) ?? inline.workerId

    const app = step.input?.connector

    if (app) app.connection = (connections ?? []).find(c => c.connectorKey === app.connection && c.isEnabled !== false)?.name ?? app.connection

    if (step.nodeType === NODE_TYPE.agent) {
      const ai = (aiConnections ?? []).find(c => c.isDefault && c.isEnabled !== false) ?? (aiConnections ?? []).find(c => c.isEnabled !== false)

      if (ai) step.config.connection = ai.name
    }
  }

  return { ...workflow, name: name || workflow.name, description: description || workflow.description, isActive: false }
}

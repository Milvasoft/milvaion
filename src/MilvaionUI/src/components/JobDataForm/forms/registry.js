import { lazy } from 'react'

/**
 * Dedicated forms for the Milvaion workers, by the name their job data class gives with [JobDataForm("...")]. A worker
 * whose schema names no form, or a form this dashboard does not have, gets the generic SchemaForm.
 *
 * Every form takes { schema, data, onChange, disabled, context }: schema is the parsed job data schema, data the job data
 * object, and onChange receives the next job data object.
 */
export const JOB_DATA_FORMS = {
  'http-request': lazy(() => import('./HttpRequestForm')),
  'sql-query': lazy(() => import('./SqlQueryForm')),
  command: lazy(() => import('./CommandForm')),
  email: lazy(() => import('./EmailForm')),
  'ai-prompt': lazy(() => import('./AiPromptForm')),
}

export const formFor = (name) => (name ? JOB_DATA_FORMS[String(name).toLowerCase()] ?? null : null)

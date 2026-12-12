/**
 * Inline Task steps: a step that picks a worker and a job type itself instead of a job made
 * beforehand. It is a Task step with `config.inline = { workerId, jobType }`, whose input is all
 * of the job data. The server makes a job the workflow owns behind it (the step's `jobId`) and
 * fills in `config.inline.routingPattern`. No React in here.
 */

const TASK = 0

/** Whether a step is an inline Task step. */
export const isInlineTask = (step) =>
  step?.nodeType === TASK && step?.config?.inline != null && typeof step.config.inline === 'object' && !Array.isArray(step.config.inline)

/** The worker and job type of an inline step, or null. */
export function inlineTaskOf(step) {
  if (!isInlineTask(step)) return null

  const { workerId, jobType } = step.config.inline

  return {
    workerId: typeof workerId === 'string' ? workerId : '',
    jobType: typeof jobType === 'string' ? jobType : '',
  }
}

/** The configuration of a new inline step. */
export const inlineConfig = (workerId = '', jobType = '') => ({ inline: { workerId, jobType } })

/**
 * The step with another worker or job type. A routing pattern the server filled in for the old
 * pair does not fit the new one, so it goes.
 */
export function withInlineTask(step, { workerId, jobType }) {
  const current = inlineTaskOf(step) ?? { workerId: '', jobType: '' }
  const next = { workerId: workerId ?? current.workerId, jobType: jobType ?? current.jobType }

  // A worker without the job type keeps none.
  if (workerId != null && workerId !== current.workerId && jobType == null) next.jobType = ''

  const same = next.workerId === current.workerId && next.jobType === current.jobType
  const inline = same ? { ...step.config?.inline, ...next } : next

  return { ...step, config: { ...(step.config ?? {}), inline } }
}

/** The step as an "existing job" step: no inline part, pointed at a job (or none yet). */
export function asExistingJob(step, jobId = '') {
  const config = { ...(step.config ?? {}) }

  delete config.inline

  return { ...step, config: Object.keys(config).length > 0 ? config : null, jobId }
}

/** Parses JSON text into an object; null when it is empty or not an object. */
function parseObject(text) {
  if (typeof text !== 'string' || !text.trim()) return null

  try {
    const value = JSON.parse(text)

    return value && typeof value === 'object' && !Array.isArray(value) ? value : null
  } catch {
    return null
  }
}

/** `over` merged over `under`, objects key by key; anything else from `over` wins. */
function merge(under, over) {
  if (over === undefined) return under
  if (!under || typeof under !== 'object' || Array.isArray(under) || !over || typeof over !== 'object' || Array.isArray(over)) return over

  const result = { ...under }

  for (const [key, value] of Object.entries(over)) result[key] = merge(under[key], value)

  return result
}

/**
 * An "existing job" step made inline from its job: the job's worker and job type, and its data
 * under the step input, which wins where both set a value. The job itself stays as it is.
 *
 * @param {object} step The step.
 * @param {{ workerId: string, jobType: string, jobData?: string }} job The job of the step.
 */
export function inlineFromJob(step, job) {
  const data = merge(parseObject(job?.jobData) ?? {}, parseObject(step.inputText) ?? {})

  return {
    ...step,
    jobId: '',
    config: { ...(step.config ?? {}), ...inlineConfig(job?.workerId ?? '', job?.jobType ?? '') },
    inputText: Object.keys(data).length > 0 ? JSON.stringify(data, null, 2) : '',
  }
}

/**
 * What is missing in an inline step, as the name of a problem (`inlineWorker`, `inlineJobType`),
 * or null.
 */
export function inlineTaskProblem(step) {
  const task = inlineTaskOf(step)

  if (!task) return null
  if (!task.workerId.trim()) return 'inlineWorker'
  if (!task.jobType.trim()) return 'inlineJobType'

  return null
}

/** The job type whose schemas describe a step: the inline one, else that of its job. */
export const jobTypeOfStep = (step, jobs) => inlineTaskOf(step)?.jobType || jobs?.find(j => j.id === step?.jobId)?.jobType || null

/** The SQL worker's job: a query on one of the connections in the worker's own settings. */
export const SQL_JOB_TYPE = 'SqlExecutionJob'

/** What a database step's card shows: its connection, and the query's first word (INSERT, SELECT, …). */
export function sqlStepOf(step) {
  let data = null

  try {
    data = JSON.parse(step?.inputText || '{}')
  } catch {
    data = null
  }

  // The worker reads keys in any case; the form writes the ones it adds in camelCase.
  const read = (name) => {
    const key = Object.keys(data && typeof data === 'object' ? data : {}).find(k => k.toLowerCase() === name.toLowerCase())
    const value = key ? data[key] : undefined

    return typeof value === 'string' ? value : ''
  }
  const query = read('Query').trim()
  const connectionString = read('ConnectionString')

  return {
    // A worker connection by its alias, or the secret that holds the connection string.
    connection: read('ConnectionName') || (connectionString ? (connectionString.match(/^\{\{\s*secret:([^}]+?)\s*\}\}$/)?.[1] ?? 'connection string') : ''),
    verb: (query.match(/^\w+/)?.[0] ?? '').toUpperCase() || read('QueryType'),
  }
}

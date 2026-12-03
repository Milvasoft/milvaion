/**
 * Which worker ids no worker of the current project serves, from GET /workers/coverage.
 * A job on such a worker is queued and never picked up.
 */

/** A map from lower-case worker id to the reason it is not served. */
export function unservedMap(coverage) {
  const map = new Map()

  for (const item of coverage?.unserved ?? []) {
    if (item?.workerId) map.set(item.workerId.toLowerCase(), item)
  }

  return map
}

/** The reason a worker id is not served in the current project, or null when it is (or unknown). */
export function unservedReason(map, workerId) {
  if (!map || !workerId) return null

  return map.get(workerId.toLowerCase()) ?? null
}

/** One line for a badge's tooltip or a banner. */
export function unservedMessage(item) {
  if (!item) return null

  if (item.reason === 'GatewayOfAnotherProject') {
    const where = item.projectName ? `project ${item.projectName}` : 'another project'

    return `No worker in this project serves ${item.workerId}. It connects through the worker gateway with an API key of ${where}, so it only receives that project's jobs. Jobs here stay queued until a worker serves them: create an API key with WorkerGateway.Connect in this project and run a worker with it under a new worker id.`
  }

  return `No worker in this project serves ${item.workerId}: no worker with this id is registered. Jobs on it stay queued until one connects.`
}

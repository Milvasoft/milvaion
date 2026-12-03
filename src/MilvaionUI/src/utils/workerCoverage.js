import { t } from '../i18n'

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

/** One line for a badge's tooltip or a banner, in the chosen language. */
export function unservedMessage(item) {
  if (!item) return null

  if (item.reason === 'GatewayOfAnotherProject') {
    const where = item.projectName ? t('workers:coverage.projectNamed', { name: item.projectName }) : t('workers:coverage.anotherProject')

    return t('workers:coverage.gatewayOfAnotherProject', { workerId: item.workerId, where })
  }

  return t('workers:coverage.notRegistered', { workerId: item.workerId })
}

import { t } from '../../i18n'

/**
 * How the Workers page talks about projects.
 */

/** True when the user may switch the Workers page to every project. */
export function canSeeAllWorkers(projects, can) {
  return !!projects?.enabled && (projects.projects?.length ?? 0) > 1 && can('WorkerAdministration.List')
}

/** Badge text for how a worker connects and which project it serves, in the chosen language. */
export function workerConnectionLabel(worker) {
  if (worker?.connectsThrough === 'Gateway') {
    const project = worker.projectName || worker.projectSlug || t('workers:connection.itsKey')

    return {
      label: t('workers:connection.gateway', { project }),
      title: t('workers:connection.gatewayTitle', { project }),
    }
  }

  return {
    label: t('workers:connection.broker'),
    title: t('workers:connection.brokerTitle'),
  }
}

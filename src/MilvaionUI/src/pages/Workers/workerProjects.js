/**
 * How the Workers page talks about projects.
 */

/** True when the user may switch the Workers page to every project. */
export function canSeeAllWorkers(projects, can) {
  return !!projects?.enabled && (projects.projects?.length ?? 0) > 1 && can('WorkerAdministration.List')
}

/** Badge text for how a worker connects and which project it serves. */
export function workerConnectionLabel(worker) {
  if (worker?.connectsThrough === 'Gateway') {
    const project = worker.projectName || worker.projectSlug || 'its key'

    return {
      label: `Gateway · ${project}`,
      title: `Connects through the worker gateway with an API key of ${project}, and receives that project's jobs only.`,
    }
  }

  return {
    label: 'Broker · every project',
    title: 'Takes its jobs from RabbitMQ or Kafka, so it serves every project.',
  }
}

import { describe, expect, it } from 'vitest'
import { unservedMap, unservedMessage, unservedReason } from './workerCoverage'
import { canSeeAllWorkers, workerConnectionLabel } from '../pages/Workers/workerProjects'

const coverage = {
  served: ['rabbit-worker'],
  unserved: [
    { workerId: 'http-worker-01', reason: 'GatewayOfAnotherProject', projectSlug: 'default', projectName: 'Default', jobs: 2 },
    { workerId: 'gone-worker', reason: 'NotRegistered', jobs: 1 },
  ],
}

describe('worker coverage', () => {
  it('finds unserved workers whatever their case', () => {
    const map = unservedMap(coverage)

    expect(unservedReason(map, 'HTTP-Worker-01')?.projectName).toBe('Default')
    expect(unservedReason(map, 'rabbit-worker')).toBeNull()
    expect(unservedReason(map, null)).toBeNull()
  })

  it('says why and what to do', () => {
    const map = unservedMap(coverage)

    expect(unservedMessage(unservedReason(map, 'http-worker-01'))).toMatch(/No worker in this project serves http-worker-01.*project Default.*WorkerGateway\.Connect.*new worker id/)
    expect(unservedMessage(unservedReason(map, 'gone-worker'))).toMatch(/no worker with this id is registered/)
  })

  it('labels how a worker connects', () => {
    expect(workerConnectionLabel({ connectsThrough: 'Gateway', projectName: 'Retail' }).label).toBe('Gateway · Retail')
    expect(workerConnectionLabel({ connectsThrough: 'Broker' }).label).toBe('Broker · every project')
  })

  it('offers every project only with projects on, several projects and the permission', () => {
    const projects = { enabled: true, projects: [{}, {}] }

    expect(canSeeAllWorkers(projects, () => true)).toBe(true)
    expect(canSeeAllWorkers(projects, () => false)).toBe(false)
    expect(canSeeAllWorkers({ ...projects, enabled: false }, () => true)).toBe(false)
    expect(canSeeAllWorkers({ enabled: true, projects: [{}] }, () => true)).toBe(false)
  })
})

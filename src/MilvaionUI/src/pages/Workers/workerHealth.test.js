import { describe, it, expect } from 'vitest'
import { instanceState, routingPatternList, silentAfterSeconds, statusKey, workerHealth } from './workerHealth'

const now = new Date('2026-12-10T12:00:00Z')
const ago = (seconds) => new Date(now.getTime() - seconds * 1000).toISOString()

describe('workerHealth', () => {
  it('reads status names and numbers', () => {
    expect(statusKey('Active')).toBe('active')
    expect(statusKey(1)).toBe('inactive')
    expect(statusKey('Zombie')).toBe('zombie')
    expect(statusKey('?')).toBe('unknown')
  })

  it('counts an instance as silent from two missed heartbeat intervals', () => {
    const metadata = { heartbeatInterval: 5 }
    expect(silentAfterSeconds(metadata)).toBe(10)
    expect(instanceState({ status: 'Active', lastHeartbeat: ago(4), currentJobs: 0 }, metadata, now)).toBe('ok')
    expect(instanceState({ status: 'Active', lastHeartbeat: ago(4), currentJobs: 2 }, metadata, now)).toBe('busy')
    expect(instanceState({ status: 'Active', lastHeartbeat: ago(12), currentJobs: 2 }, metadata, now)).toBe('silent')
    expect(instanceState({ status: 'Inactive', lastHeartbeat: ago(1) }, metadata, now)).toBe('off')
  })

  it('falls back to the API default timeout without an interval', () => {
    expect(silentAfterSeconds(null)).toBe(40)
  })

  it('works out the tone of a worker', () => {
    const base = { status: 'Active', metadata: { heartbeatInterval: 5 }, currentJobs: 1 }
    const healthy = workerHealth({ ...base, instances: [{ status: 'Active', lastHeartbeat: ago(1), currentJobs: 1 }] }, now)
    expect(healthy.tone).toBe('healthy')
    expect(healthy.capacity).toBeNull()

    const problem = workerHealth({ ...base, instances: [
      { status: 'Active', lastHeartbeat: ago(1) },
      { status: 'Active', lastHeartbeat: ago(30) },
    ] }, now)
    expect(problem.tone).toBe('problem')
    expect(problem.silent).toHaveLength(1)

    const offline = workerHealth({ ...base, status: 'Inactive', instances: [] }, now)
    expect(offline.tone).toBe('offline')

    const saturated = workerHealth({ ...base, maxParallelJobs: 1, instances: [{ status: 'Active', lastHeartbeat: ago(1), currentJobs: 1 }] }, now)
    expect(saturated.saturated).toBe(true)
    expect(saturated.tone).toBe('problem')
  })

  it('flattens routing patterns of both shapes', () => {
    expect(routingPatternList({ A: 'a.*', B: 'a.*', C: 'c.#' })).toEqual(['a.*', 'c.#'])
    expect(routingPatternList(['x'])).toEqual(['x'])
    expect(routingPatternList(null)).toEqual([])
  })
})

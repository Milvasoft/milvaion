import { describe, it, expect } from 'vitest'
import { instanceState, isDataStale, responseTime, routingPatternList, silentAfterSeconds, statusKey, workerHealth, REFRESH_SECONDS } from './workerHealth'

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

  it('judges heartbeats at the time of the fetch, not against the ticking clock', () => {
    const worker = { status: 'Active', metadata: { heartbeatInterval: 5 }, instances: [{ instanceId: 'a', status: 'Active', lastHeartbeat: ago(2) }] }

    // Fetched now, looked at 25 seconds later: still healthy, only the shown age moves on.
    const later = workerHealth(worker, now, 25)
    expect(later.tone).toBe('healthy')
    expect(later.instances[0].state).toBe('ok')
    expect(later.instances[0].heartbeatAge).toBe(27)

    // An instance that was already silent when fetched stays silent.
    const silent = workerHealth({ ...worker, instances: [{ instanceId: 'b', status: 'Active', lastHeartbeat: ago(15) }] }, now, 0)
    expect(silent.tone).toBe('offline')
    expect(silent.silent).toHaveLength(1)
  })

  it('calls data stale only after three missed refreshes', () => {
    const fetchedAt = new Date(now.getTime() - REFRESH_SECONDS * 1000)
    expect(isDataStale(fetchedAt, now)).toBe(false)
    expect(isDataStale(new Date(now.getTime() - REFRESH_SECONDS * 3000), now)).toBe(false)
    expect(isDataStale(new Date(now.getTime() - REFRESH_SECONDS * 3000 - 1000), now)).toBe(true)
    expect(isDataStale(null, now)).toBe(false)
  })

  it('takes the fetch time from the Date header when there is one', () => {
    const fallback = new Date('2026-12-10T12:00:05Z')
    expect(responseTime({ headers: { date: 'Thu, 10 Dec 2026 12:00:00 GMT' } }, fallback).toISOString()).toBe('2026-12-10T12:00:00.000Z')
    expect(responseTime({ headers: {} }, fallback)).toBe(fallback)
    expect(responseTime({ headers: { date: 'nonsense' } }, fallback)).toBe(fallback)
  })

  it('flattens routing patterns of both shapes', () => {
    expect(routingPatternList({ A: 'a.*', B: 'a.*', C: 'c.#' })).toEqual(['a.*', 'c.#'])
    expect(routingPatternList(['x'])).toEqual(['x'])
    expect(routingPatternList(null)).toEqual([])
  })
})

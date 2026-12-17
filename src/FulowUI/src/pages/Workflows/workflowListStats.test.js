import { describe, expect, it } from 'vitest'
import { RECENT_RUNS, describeRuns, listHasRuns, nextRun, nextRunFromList, summarizeRuns, summaryFromList } from './workflowListStats'

const later = new Date(Date.now() + 3600000).toISOString()
const run = (id, status, more) => ({ id, status, durationMs: null, scheduledAt: null, ...more })

describe('the recent runs of a workflow', () => {
  it('are the last ones, the newest at the end, without those that wait for their time', () => {
    const runs = Array.from({ length: 25 }, (_, i) => run(25 - i, 2))
    const summary = summarizeRuns([run('later', 0, { scheduledAt: later }), ...runs])

    expect(summary.runs).toHaveLength(RECENT_RUNS)
    expect(summary.runs.map(r => r.id)).toEqual(Array.from({ length: 20 }, (_, i) => 6 + i))
    expect(summary.scheduled.map(r => r.id)).toEqual(['later'])
  })

  it('are averaged over the completed ones', () => {
    const summary = summarizeRuns([run(1, 2, { durationMs: 1000 }), run(2, 5, { durationMs: 3000 }), run(3, 3, { durationMs: 90000 }), run(4, 1), run(5, 2)])

    expect(summary.averageMs).toBe(2000)
    expect(summary.averagedOver).toBe(2)
    expect(summarizeRuns([run(1, 3, { durationMs: 5 })]).averageMs).toBeNull()
  })

  it('are described in words', () => {
    expect(describeRuns([run(1, 2), run(2, 3), run(3, 2)])).toBe('2 completed, 1 failed')
  })
})

describe('a list that carries the runs', () => {
  const workflow = { id: 'w', isActive: true, cronExpression: '0 0 * * * *', nextRunAt: '2030-01-01T00:00:00Z', averageDurationMs: 1500, recentRuns: [run(2, 3, { durationMs: 10 }), run(1, 2, { durationMs: 2000 })] }

  it('is used as it is', () => {
    expect(listHasRuns([workflow])).toBe(true)
    expect(listHasRuns([workflow, { id: 'x' }])).toBe(false)
    expect(listHasRuns([])).toBe(false)
  })

  it('shows the oldest run first and the average of the server', () => {
    const summary = summaryFromList(workflow)

    expect(summary.runs.map(r => r.id)).toEqual([1, 2])
    expect(summary.averageMs).toBe(1500)
    expect(workflow.recentRuns.map(r => r.id)).toEqual([2, 1])
  })

  it('takes the next run from the server', () => {
    expect(nextRunFromList(workflow).at.toISOString()).toBe('2030-01-01T00:00:00.000Z')
    expect(nextRunFromList({ ...workflow, nextRunAt: null, cronExpression: null }).text).toBe('Manual')
    expect(nextRunFromList({ ...workflow, nextRunAt: null, isActive: false }).text).toBe('Paused')
  })
})

describe('the next run', () => {
  const cron = { id: 'w', isActive: true, cronExpression: '0 0 * * * *' }
  const upcoming = (item, complete = true) => ({ byId: new Map(item ? [['w', item]] : []), complete })

  it('is the earliest of the schedule and the runs triggered for later', () => {
    const at = new Date(Date.now() + 7200000).toISOString()

    expect(nextRun(cron, [], upcoming({ scheduledAt: at })).at.toISOString()).toBe(at)
    expect(nextRun(cron, [run(1, 0, { scheduledAt: later })], upcoming({ scheduledAt: at })).at.toISOString()).toBe(later)
    expect(nextRun({ ...cron, cronExpression: null }, [run(1, 0, { scheduledAt: later })], upcoming(null)).at.toISOString()).toBe(later)
  })

  it('says why there is none', () => {
    expect(nextRun({ ...cron, cronExpression: null }, [], upcoming(null)).text).toBe('Manual')
    expect(nextRun({ ...cron, isActive: false }, [], upcoming(null)).text).toBe('Paused')
    expect(nextRun(cron, [], upcoming({ scheduledAt: null })).text).toBe('Invalid schedule')
    expect(nextRun(cron, [], upcoming(null)).text).toBe('Not within 30 days')
  })

  it('is not guessed when it is not known', () => {
    expect(nextRun(cron, undefined, null).text).toBe('–')
    expect(nextRun(cron, [], upcoming(null, false)).text).toBe('–')
  })
})

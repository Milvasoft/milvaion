import { describe, expect, it } from 'vitest'
import { isRunsMode, lastStartedRun, logLevelRank, mergeStepLogs, pickDockTab, wantsClassic, workspacePaths } from './workspace'

describe('workspace routing', () => {
  it('is in runs mode on a run or with ?mode=runs', () => {
    expect(isRunsMode({ runId: 'r1', mode: null })).toBe(true)
    expect(isRunsMode({ runId: undefined, mode: 'runs' })).toBe(true)
    expect(isRunsMode({ runId: undefined, mode: null })).toBe(false)
  })

  it('opens the dock tab a classic link names, else the runs', () => {
    expect(pickDockTab('versions')).toBe('versions')
    expect(pickDockTab('triggers')).toBe('triggers')
    expect(pickDockTab('runs')).toBe('runs')
    expect(pickDockTab('steps')).toBe('lastRun')
    expect(pickDockTab(null)).toBe('lastRun')
  })

  it('keeps the classic addresses', () => {
    const paths = workspacePaths('w1')

    expect(paths.edit).toBe('/workflows/w1/builder')
    expect(paths.runs).toBe('/workflows/w1?mode=runs')
    expect(paths.run('r9')).toBe('/workflows/w1/runs/r9')
  })

  it('shows the classic page for that choice or for ?view=classic', () => {
    expect(wantsClassic('classic', null)).toBe(true)
    expect(wantsClassic('workspace', 'classic')).toBe(true)
    expect(wantsClassic('workspace', null)).toBe(false)
  })
})

describe('last started run', () => {
  it('skips runs that are only scheduled', () => {
    const runs = [{ id: 'later', startTime: null, scheduledAt: '2026-12-11' }, { id: 'done', startTime: '2026-12-10' }, { id: 'old', startTime: '2026-12-09' }]

    expect(lastStartedRun(runs).id).toBe('done')
  })

  it('is null without a started run', () => {
    expect(lastStartedRun(null)).toBeNull()
    expect(lastStartedRun([{ id: 'later', startTime: null }])).toBeNull()
  })
})

describe('step logs', () => {
  it('ranks levels so warnings and up can be picked', () => {
    expect(logLevelRank('Error')).toBeGreaterThan(logLevelRank('warning'))
    expect(logLevelRank('Warning')).toBeGreaterThan(logLevelRank('Information'))
    expect(logLevelRank('odd')).toBe(logLevelRank('information'))
  })

  it('merges the steps on one time line with their step', () => {
    const lines = mergeStepLogs([
      { stepId: 'a', stepName: 'Load', logs: [{ timestamp: '2026-12-10T10:00:02Z', message: 'a2' }, { timestamp: '2026-12-10T10:00:00Z', message: 'a0' }] },
      { stepId: 'b', stepName: 'Send', logs: [{ timestamp: '2026-12-10T10:00:01Z', message: 'b1' }] },
    ])

    expect(lines.map(l => l.message)).toEqual(['a0', 'b1', 'a2'])
    expect(lines[1].stepName).toBe('Send')
  })
})

describe('stepEventLines', () => {
  it('words what happened to each step, jobless steps included', async () => {
    const { stepEventLines } = await import('./workspace')
    const lines = stepEventLines([
      { workflowStepId: 'a', stepName: 'Read', status: 2, port: 'success', startTime: 't1', endTime: 't2' },
      { workflowStepId: 'b', stepName: 'If', status: 3, error: 'bad', startTime: 't2', endTime: 't3' },
      { workflowStepId: 'c', stepName: 'Chat', status: 4, error: 'skipped: bad', startTime: null, endTime: 't4' },
      { workflowStepId: 'd', stepName: 'Later', status: 0 },
    ], key => key)

    expect(lines.map(l => [l.stepId, l.level, l.message])).toEqual([
      ['a', 'Information', 'started'], ['a', 'Information', 'completed'],
      ['b', 'Information', 'started'], ['b', 'Error', 'bad'],
      ['c', 'Warning', 'skipped: bad'],
    ])
  })
})

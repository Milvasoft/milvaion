import { describe, it, expect } from 'vitest'
import { jobsOfSteps, newestRun, parseVersions, rateTone, slowestStep, stepProgress, successOf, workflowState } from './workflowView'

describe('successOf', () => {
  it('counts only runs that ended', () => {
    expect(successOf([{ status: 2 }, { status: 3 }, { status: 1 }, { status: 0 }, { status: 2 }])).toEqual({ rate: 2 / 3, completed: 2, finished: 3 })
  })

  it('has no rate without an ended run', () => {
    expect(successOf([{ status: 1 }]).rate).toBeNull()
    expect(successOf(undefined).rate).toBeNull()
  })
})

describe('rateTone', () => {
  it('maps rates to tones', () => {
    expect(rateTone(null)).toBe('idle')
    expect(rateTone(1)).toBe('good')
    expect(rateTone(0.9)).toBe('warn')
    expect(rateTone(0.5)).toBe('bad')
  })
})

describe('slowestStep', () => {
  it('names the longest step and its share of the run', () => {
    const run = { durationMs: 1000, stepRuns: [{ stepName: 'a', durationMs: 200 }, { stepName: 'b', durationMs: 700 }, { stepName: 'c', durationMs: null }] }

    expect(slowestStep(run)).toEqual({ stepName: 'b', durationMs: 700, share: 0.7 })
  })

  it('is null for a run without timed steps', () => {
    expect(slowestStep({ stepRuns: [{ durationMs: 0 }] })).toBeNull()
    expect(slowestStep(null)).toBeNull()
  })
})

describe('jobsOfSteps', () => {
  it('lists each job once with how many steps run it', () => {
    const jobs = jobsOfSteps([
      { jobId: 'j1', jobDisplayName: 'Mail' },
      { jobId: null },
      { jobId: 'j2', jobDisplayName: 'Pdf' },
      { jobId: 'j2', jobDisplayName: 'Pdf' },
    ])

    expect(jobs.map(j => [j.jobId, j.steps])).toEqual([['j2', 2], ['j1', 1]])
  })
})

describe('stepProgress', () => {
  it('counts ended steps', () => {
    expect(stepProgress([{ status: 2 }, { status: 4 }, { status: 1 }, { status: 0 }])).toEqual({ done: 2, total: 4 })
  })
})

describe('newestRun and workflowState', () => {
  it('reads the newest run from a summary ordered oldest first', () => {
    expect(newestRun({ runs: [{ id: 1 }, { id: 2 }] })).toEqual({ id: 2 })
    expect(newestRun({ runs: [] })).toBeNull()
  })

  it('tells inactive, failing and active workflows apart', () => {
    expect(workflowState({ isActive: false }, { status: 3 })).toBe('inactive')
    expect(workflowState({ isActive: true }, { status: 3 })).toBe('failing')
    expect(workflowState({ isActive: true }, { status: 2 })).toBe('active')
    expect(workflowState({ isActive: true }, null)).toBe('active')
  })
})

describe('parseVersions', () => {
  it('reads objects and JSON text, and marks text it cannot read', () => {
    const parsed = parseVersions([{ version: 1 }, '{"version":2}', '{'])

    expect(parsed.map(p => p.version?.version ?? null)).toEqual([1, 2, null])
  })
})

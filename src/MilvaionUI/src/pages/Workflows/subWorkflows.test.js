import { describe, expect, it } from 'vitest'
import { iterationProgress, itemsSummary, runPath, schemaOfVersion, subWorkflowLabel, versionsOf } from './subWorkflows'

const workflow = {
  id: 'w',
  version: 3,
  inputSchema: { type: 'object', properties: { now: { type: 'string' } } },
  workflowVersions: [
    { version: 2, inputSchema: { type: 'object', properties: { before: { type: 'string' } } } },
    { version: 1 },
  ],
}

describe('schemaOfVersion', () => {
  it('reads the published schema, or that of an earlier version', () => {
    expect(schemaOfVersion(workflow, null).properties.now).toBeTruthy()
    expect(schemaOfVersion(workflow, 3).properties.now).toBeTruthy()
    expect(schemaOfVersion(workflow, 2).properties.before).toBeTruthy()
    expect(schemaOfVersion(workflow, 1)).toBeNull()
    expect(schemaOfVersion(workflow, 9)).toBeNull()
    expect(schemaOfVersion(null, 1)).toBeNull()
  })
})

describe('versionsOf', () => {
  it('lists the published version and the earlier ones, newest first, once each', () => {
    expect(versionsOf({ ...workflow, workflowVersions: [...workflow.workflowVersions, { version: 2 }] })).toEqual([3, 2, 1])
    expect(versionsOf({ version: 1 })).toEqual([1])
    expect(versionsOf(undefined)).toEqual([])
  })
})

describe('runPath', () => {
  it('opens a run under its workflow, or through its id alone', () => {
    expect(runPath('w', 'r')).toBe('/workflows/w/runs/r')
    expect(runPath(null, 'r')).toBe('/workflow-runs/r')
  })
})

describe('subWorkflowLabel', () => {
  it('names the workflow and the version it runs', () => {
    expect(subWorkflowLabel({ workflowId: 'w' }, 'Billing')).toBe('Billing · published')
    expect(subWorkflowLabel({ workflowId: 'w', version: 2 }, 'Billing')).toBe('Billing · v2')
    expect(subWorkflowLabel({ workflowId: 'w' }, undefined)).toBe('a workflow · published')
    expect(subWorkflowLabel({}, 'Billing')).toBeNull()
  })
})

describe('itemsSummary', () => {
  it('counts the items of the last run and keeps the first', () => {
    const summary = itemsSummary('{{ steps.load.result }}', { state: 'value', value: [{ id: 1 }, { id: 2 }], type: 'array' })

    expect(summary.text).toBe('In the last run this gives 2 items. The first: {"id":1}')
    expect(summary.first).toEqual({ id: 1 })
    expect(summary.problem).toBe(false)
  })

  it('says what is wrong', () => {
    expect(itemsSummary('{{ x }}', { state: 'value', value: 'text', type: 'string' })).toMatchObject({ problem: true, first: undefined })
    expect(itemsSummary('{{ x }}', { state: 'value', value: Array(1001).fill(0) }).problem).toBe(true)
    expect(itemsSummary('{{ x }}', { state: 'error', message: 'Unknown step' })).toMatchObject({ text: 'Unknown step', problem: true })
  })

  it('says an empty list goes on at once, and what to write without one', () => {
    expect(itemsSummary('{{ x }}', { state: 'value', value: [] }).text).toMatch(/empty list/)
    expect(itemsSummary('', null).text).toMatch(/One expression/)
    expect(itemsSummary('{{ x }}', null).text).toMatch(/Evaluated when the step starts/)
  })
})

describe('iterationProgress', () => {
  it('counts ended, failed, running and waiting items', () => {
    const iterations = [{ status: 2 }, { status: 2 }, { status: 3 }, { status: 5 }, { status: 1 }, { status: 0 }]

    expect(iterationProgress(iterations)).toEqual({ total: 6, done: 4, succeeded: 2, failed: 2, running: 1, pending: 1 })
    expect(iterationProgress(undefined).total).toBe(0)
  })
})
